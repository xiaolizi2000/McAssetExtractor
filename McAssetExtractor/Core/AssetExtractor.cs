using System.Buffers;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace McAssetExtractor.Core;

/// <summary>一次提取任务的全部输入。</summary>
public sealed class ExtractOptions
{
    public required string ObjectsDir { get; init; }
    public required string OutputDir { get; init; }
    public required IReadOnlyList<AssetEntry> Entries { get; init; }

    /// <summary>true = 只输出文件名（扁平）；false = 还原 sounds/music/menu/… 目录结构。</summary>
    public bool FlatOutput { get; init; }

    /// <summary>下载完成后是否用 SHA-1 校验内容。</summary>
    public bool VerifySha1 { get; init; } = true;

    /// <summary>目标文件已存在时是否覆盖；false 时结构模式下跳过、扁平模式下改名。</summary>
    public bool Overwrite { get; init; }

    /// <summary>并发线程数（1–32）。下载走网络、复制走磁盘，多线程能显著提速。</summary>
    public int Parallelism { get; init; } = 1;
}

/// <summary>任务结束时的统计。</summary>
public sealed class ExtractStats
{
    public int Total { get; set; }
    public int LocalCopies { get; set; }
    public int Downloaded { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public bool Cancelled { get; set; }
}

/// <summary>
/// 提取核心：本地 objects 里有对应哈希就复制，没有就按 SHA-1 从官方服务器下载，
/// 并按索引里的逻辑路径还原原始文件名与目录结构。
/// 不含任何 UI 代码，可单独测试或被控制台程序复用。
/// </summary>
public sealed class AssetExtractor
{
    private const string ResourceRoot = "https://resources.download.minecraft.net";

    private readonly HttpClient _http;

    public AssetExtractor(HttpClient? httpClient = null)
    {
        _http = httpClient ?? CreateDefaultClient();
    }

    private static HttpClient CreateDefaultClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression =
                System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        };

        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(100) };

        // Mojang 资源服务器对没有 UA 的请求偶尔会拒绝，带个标识更稳
        client.DefaultRequestHeaders.UserAgent.ParseAdd("McAssetExtractor/1.0 (+WPF)");
        return client;
    }

    /// <summary>官方下载地址：https://resources.download.minecraft.net/ab/abcdef…</summary>
    public static string BuildUrl(string hash) => $"{ResourceRoot}/{hash[..2]}/{hash}";

    /// <summary>本地缓存路径：objects/ab/abcdef…</summary>
    public static string BuildLocalPath(string objectsDir, string hash) =>
        Path.Combine(objectsDir, hash[..2], hash);

    /// <summary>
    /// 执行整批提取。单条失败只记日志、不中断；只有取消才抛 OperationCanceledException。
    /// </summary>
    public async Task<ExtractStats> RunAsync(
        ExtractOptions options,
        IProgress<ProgressReport>? progress,
        CancellationToken ct)
    {
        var stats = new ExtractStats { Total = options.Entries.Count };

        Directory.CreateDirectory(options.OutputDir);

        // ---------- 1. 一次性建立本地哈希索引（之后 O(1) 查询） ----------
        progress?.Report(ProgressReport.Info("正在扫描本地 objects 目录…"));
        var local = await Task.Run(() => LocalAssetIndex.Scan(options.ObjectsDir, ct), ct);
        progress?.Report(ProgressReport.Info($"本地哈希索引建立完成：{local.Count} 个对象。"));

        if (stats.Total == 0)
        {
            progress?.Report(ProgressReport.Warn("没有匹配的条目，任务结束。"));
            return stats;
        }

        progress?.Report(new ProgressReport { Processed = 0, Total = stats.Total });

        // 并发数：复制走磁盘、下载走网络，两边都能靠多线程提速
        var parallelism = Math.Clamp(options.Parallelism, 1, 32);
        progress?.Report(ProgressReport.Info(
            parallelism > 1
                ? $"开始处理 {stats.Total} 个条目，并发 {parallelism} 线程…"
                : $"开始处理 {stats.Total} 个条目（单线程）…"));

        // 并行下统计必须用原子计数，先记在局部变量里，结束后再回填 stats
        var done = 0;
        var copies = 0;
        var downloads = 0;
        var skipped = 0;
        var failed = 0;
        var flatLock = new object();
        var reservedFlat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = parallelism,
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(options.Entries, parallelOptions, async (entry, token) =>
        {
            var processed = Interlocked.Increment(ref done);

            var relative = PathMapper.ToRelativePath(entry.LogicalPath, options.FlatOutput);
            if (relative is null)
            {
                Interlocked.Increment(ref failed);
                progress?.Report(new ProgressReport
                {
                    Processed = processed,
                    Total = stats.Total,
                    Level = LogLevel.Error,
                    Message = $"[失败] {entry.LogicalPath}：逻辑路径非法，已跳过"
                });
                return;
            }

            var destPath = PathMapper.ToFullPath(options.OutputDir, relative);

            try
            {
                // ---------- 2. 目标文件已存在 / 抢占目标名 ----------
                if (!options.Overwrite)
                {
                    if (options.FlatOutput)
                    {
                        // 扁平模式：不同目录可能同名，改名而不是覆盖。
                        // 并行时必须在写盘前就“预定”这个名字（文件还不存在也可能被别的线程抢到），
                        // 所以无论目标当前是否存在，都先进锁里取一个独占名字。
                        lock (flatLock)
                            destPath = ResolveFlatDestination(options.OutputDir, destPath, reservedFlat);
                    }
                    else if (File.Exists(destPath))
                    {
                        Interlocked.Increment(ref skipped);
                        progress?.Report(new ProgressReport
                        {
                            Processed = processed,
                            Total = stats.Total,
                            Level = LogLevel.Warn,
                            Message = $"[跳过] {relative}：目标已存在"
                        });
                        return;
                    }
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

                if (local.Contains(entry.Hash))
                {
                    // ---------- 3a. 本地命中：直接复制 ----------
                    var source = BuildLocalPath(options.ObjectsDir, entry.Hash);
                    File.Copy(source, destPath, options.Overwrite);

                    Interlocked.Increment(ref copies);
                    progress?.Report(new ProgressReport
                    {
                        Processed = processed,
                        Total = stats.Total,
                        Level = LogLevel.Success,
                        Message = $"[本地复制] {relative}"
                    });
                }
                else
                {
                    // ---------- 3b. 本地缺失：从官方服务器下载 ----------
                    await DownloadAndSaveAsync(entry, destPath, options.VerifySha1, token);

                    Interlocked.Increment(ref downloads);
                    progress?.Report(new ProgressReport
                    {
                        Processed = processed,
                        Total = stats.Total,
                        Level = LogLevel.Success,
                        Message = $"[网络下载] {relative}"
                    });
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw; // 取消由 Parallel.ForEachAsync 统一收尾，调用方提示「已取消」
            }
            catch (Exception ex)
            {
                // ---------- 4. 单条失败：记录后继续 ----------
                Interlocked.Increment(ref failed);
                progress?.Report(new ProgressReport
                {
                    Processed = processed,
                    Total = stats.Total,
                    Level = LogLevel.Error,
                    Message = $"[失败] {relative}：{Describe(ex)}"
                });
            }
        });

        stats.LocalCopies = copies;
        stats.Downloaded = downloads;
        stats.Skipped = skipped;
        stats.Failed = failed;

        return stats;
    }

    /// <summary>
    /// 下载单个对象：边写盘边算 SHA-1（不二次读文件），
    /// 先写 .part 临时文件，校验通过后再改名，失败不会留下半截文件。
    /// </summary>
    private async Task DownloadAndSaveAsync(
        AssetEntry entry, string destPath, bool verify, CancellationToken ct)
    {
        var url = BuildUrl(entry.Hash);
        var tempPath = destPath + ".part";

        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);

            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}（{url}）");

            using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            var buffer = ArrayPool<byte>.Shared.Rent(81920);

            try
            {
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var target = new FileStream(
                    tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(), ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    sha1.AppendData(buffer, 0, read); // 顺带累计哈希
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            if (verify)
            {
                var actual = Convert.ToHexString(sha1.GetHashAndReset()).ToLowerInvariant();
                if (!actual.Equals(entry.Hash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        $"SHA-1 校验失败（期望 {entry.Hash}，实际 {actual}）");
            }

            File.Move(tempPath, destPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    /// <summary>
    /// 扁平模式下遇到同名文件时追加 (1)(2)…，避免后一个条目覆盖前一个。
    /// 并行版本：同时用预留集合挡住其他线程即将写入的名字。
    /// </summary>
    private static string ResolveFlatDestination(
        string outputDir, string destPath, HashSet<string> reserved)
    {
        if (!File.Exists(destPath) && reserved.Add(destPath))
            return destPath;

        var baseName = Path.GetFileNameWithoutExtension(destPath);
        var extension = Path.GetExtension(destPath);

        var i = 1;
        while (true)
        {
            var candidate = Path.Combine(outputDir, $"{baseName} ({i++}){extension}");
            if (!File.Exists(candidate) && reserved.Add(candidate))
                return candidate;
        }
    }

    private static string Describe(Exception ex)
    {
        var inner = ex is AggregateException agg ? agg.GetBaseException() : ex;

        return inner switch
        {
            HttpRequestException => $"网络请求失败 — {inner.Message}",
            TaskCanceledException => "请求超时或被取消",
            UnauthorizedAccessException => $"无访问权限 — {inner.Message}",
            IOException => $"文件读写失败 — {inner.Message}",
            _ => inner.Message
        };
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // 清理临时文件失败不影响主流程
        }
    }
}
