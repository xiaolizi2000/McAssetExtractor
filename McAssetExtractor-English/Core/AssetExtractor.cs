using System.Buffers;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace McAssetExtractor.Core;

/// <summary>Everything one extraction run needs.</summary>
public sealed class ExtractOptions
{
    public required string ObjectsDir { get; init; }
    public required string OutputDir { get; init; }
    public required IReadOnlyList<AssetEntry> Entries { get; init; }

    /// <summary>true = file names only (flat); false = rebuild the sounds/music/menu/… tree.</summary>
    public bool FlatOutput { get; init; }

    /// <summary>Verify the downloaded bytes against the expected SHA-1.</summary>
    public bool VerifySha1 { get; init; } = true;

    /// <summary>Overwrite existing files. When false, structure mode skips them and flat mode renames.</summary>
    public bool Overwrite { get; init; }

    /// <summary>Worker threads (1–32). Copies hit the disk, downloads hit the network, so more threads help a lot.</summary>
    public int Parallelism { get; init; } = 1;
}

/// <summary>Counters shown when the run finishes.</summary>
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
/// Extraction core: copies objects that already exist locally, downloads the rest from the
/// official resource server, and restores each file under its original path and name.
/// Contains no UI code, so it can be tested on its own or reused by a console app.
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

        // The resource server occasionally rejects requests without a UA, so send one
        client.DefaultRequestHeaders.UserAgent.ParseAdd("McAssetExtractor/1.0 (+WPF)");
        return client;
    }

    /// <summary>Official URL: https://resources.download.minecraft.net/ab/abcdef…</summary>
    public static string BuildUrl(string hash) => $"{ResourceRoot}/{hash[..2]}/{hash}";

    /// <summary>Local cache path: objects/ab/abcdef…</summary>
    public static string BuildLocalPath(string objectsDir, string hash) =>
        Path.Combine(objectsDir, hash[..2], hash);

    /// <summary>
    /// Runs the whole batch. A single failure is logged and skipped; only cancellation throws
    /// OperationCanceledException.
    /// </summary>
    public async Task<ExtractStats> RunAsync(
        ExtractOptions options,
        IProgress<ProgressReport>? progress,
        CancellationToken ct)
    {
        var stats = new ExtractStats { Total = options.Entries.Count };

        Directory.CreateDirectory(options.OutputDir);

        // ---------- 1. Build the local hash index once (O(1) lookups afterwards) ----------
        progress?.Report(ProgressReport.Info("Scanning the local objects folder…"));
        var local = await Task.Run(() => LocalAssetIndex.Scan(options.ObjectsDir, ct), ct);
        progress?.Report(ProgressReport.Info($"Local hash index ready: {local.Count} objects."));

        if (stats.Total == 0)
        {
            progress?.Report(ProgressReport.Warn("Nothing matched, the run ends here."));
            return stats;
        }

        progress?.Report(new ProgressReport { Processed = 0, Total = stats.Total });

        // Downloads are network-bound and copies are disk-bound, so both scale with more workers
        var parallelism = Math.Clamp(options.Parallelism, 1, 32);
        progress?.Report(ProgressReport.Info(
            parallelism > 1
                ? $"Processing {stats.Total} entries with {parallelism} workers…"
                : $"Processing {stats.Total} entries (single thread)…"));

        // Counters must be atomic while running; collect them locally and publish into stats at the end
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
                    Message = $"[failed]  {entry.LogicalPath}: unusable logical path, skipped"
                });
                return;
            }

            var destPath = PathMapper.ToFullPath(options.OutputDir, relative);

            try
            {
                // ---------- 2. Existing target / reserving the target name ----------
                if (!options.Overwrite)
                {
                    if (options.FlatOutput)
                    {
                        // Flat mode can collide across folders — rename instead of losing data.
                        // While running in parallel the name must be claimed before writing, because
                        // another worker may reach the same name before the file exists on disk.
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
                            Message = $"[skipped] {relative}: already exists"
                        });
                        return;
                    }
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);

                if (local.Contains(entry.Hash))
                {
                    // ---------- 3a. Local hit: plain copy ----------
                    var source = BuildLocalPath(options.ObjectsDir, entry.Hash);
                    File.Copy(source, destPath, options.Overwrite);

                    Interlocked.Increment(ref copies);
                    progress?.Report(new ProgressReport
                    {
                        Processed = processed,
                        Total = stats.Total,
                        Level = LogLevel.Success,
                        Message = $"[copied]  {relative}"
                    });
                }
                else
                {
                    // ---------- 3b. Missing locally: download from the official server ----------
                    await DownloadAndSaveAsync(entry, destPath, options.VerifySha1, token);

                    Interlocked.Increment(ref downloads);
                    progress?.Report(new ProgressReport
                    {
                        Processed = processed,
                        Total = stats.Total,
                        Level = LogLevel.Success,
                        Message = $"[download] {relative}"
                    });
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw; // Parallel.ForEachAsync finishes the batch, the caller shows "cancelled"
            }
            catch (Exception ex)
            {
                // ---------- 4. One failure: log it and keep going ----------
                Interlocked.Increment(ref failed);
                progress?.Report(new ProgressReport
                {
                    Processed = processed,
                    Total = stats.Total,
                    Level = LogLevel.Error,
                    Message = $"[failed]  {relative}: {Describe(ex)}"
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
    /// Downloads one object: hashes while writing (no second pass over the file) and writes to a
    /// .part file first, renaming it only after verification so no half-written file is left behind.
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
                    $"HTTP {(int)response.StatusCode} {response.ReasonPhrase} ({url})");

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
                    sha1.AppendData(buffer, 0, read); // hash on the fly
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
                        $"SHA-1 mismatch (expected {entry.Hash}, got {actual})");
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
    /// In flat mode, appends (1)(2)… so a later entry never overwrites an earlier one.
    /// Parallel version: the reserved set also blocks names another worker is about to write.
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
            HttpRequestException => $"network error — {inner.Message}",
            TaskCanceledException => "the request timed out or was cancelled",
            UnauthorizedAccessException => $"access denied — {inner.Message}",
            IOException => $"file I/O error — {inner.Message}",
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
            // Failing to clean up a temp file must not break the run
        }
    }
}
