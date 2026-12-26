using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace McAssetExtractor.Core;

/// <summary>
/// 负责找到（或下载）ffmpeg.exe。
/// .NET 没有 Vorbis 解码器，音频转换必须借 ffmpeg；这里把查找顺序和下载都封起来，
/// 下载放进工具自己的目录，不污染系统 PATH。
/// </summary>
public static class FfmpegProvider
{
    /// <summary>工具自带的 ffmpeg 落地位置：%LOCALAPPDATA%\McAssetExtractor\ffmpeg\ffmpeg.exe</summary>
    public static string ManagedPath => Path.Combine(ToolDir, "ffmpeg.exe");

    public static string ToolDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "McAssetExtractor", "ffmpeg");

    /// <summary>下载包（@ffmpeg-installer/win32-x64 里直接带静态 ffmpeg.exe，约 21 MB）。</summary>
    private const string RegistryUrl = "https://registry.npmmirror.com/@ffmpeg-installer/win32-x64";

    /// <summary>按「工具目录 → PATH → 常见安装位置」找 ffmpeg，找不到返回 null。</summary>
    public static string? Locate()
    {
        if (File.Exists(ManagedPath))
            return ManagedPath;

        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
            catch
            {
                // PATH 里有非法片段，跳过
            }
        }

        foreach (var candidate in new[]
                 {
                     @"C:\ffmpeg\bin\ffmpeg.exe",
                     @"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
                     @"C:\Program Files (x86)\ffmpeg\bin\ffmpeg.exe",
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         @"Microsoft\WinGet\Links\ffmpeg.exe")
                 })
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// 下载并解出 ffmpeg.exe 到 <see cref="ManagedPath"/>，返回路径。
    /// 整包 21 MB，先整包读进内存再解压，避免半截文件落地。
    /// </summary>
    public static async Task<string> DownloadAsync(
        IProgress<ProgressReport>? progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("McAssetExtractor/1.0 (+WPF)");

        progress?.Report(ProgressReport.Info("正在解析 ffmpeg 下载地址…"));
        var metaJson = await http.GetStringAsync(RegistryUrl, ct);
        using var meta = JsonDocument.Parse(metaJson);

        var latest = meta.RootElement.GetProperty("dist-tags").GetProperty("latest").GetString()
                     ?? throw new InvalidOperationException("无法解析 ffmpeg 包版本。");
        var tarball = meta.RootElement.GetProperty("versions").GetProperty(latest)
            .GetProperty("dist").GetProperty("tarball").GetString()
            ?? throw new InvalidOperationException("无法解析 ffmpeg 下载地址。");

        progress?.Report(ProgressReport.Info($"开始下载 ffmpeg {latest}（约 21 MB）…"));
        var package = await http.GetByteArrayAsync(tarball, ct);

        Directory.CreateDirectory(ToolDir);
        var temp = ManagedPath + ".tmp";

        await using (var memory = new MemoryStream(package))
        await using (var gzip = new GZipStream(memory, CompressionMode.Decompress))
        using (var reader = new TarReader(gzip))
        {
            TarEntry? entry;
            while ((entry = await reader.GetNextEntryAsync(cancellationToken: ct)) is not null)
            {
                // 包内路径形如 package/ffmpeg.exe
                if (!entry.Name.EndsWith("/ffmpeg.exe", StringComparison.OrdinalIgnoreCase) &&
                    !entry.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                await using var target = new FileStream(
                    temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                if (entry.DataStream is not null)
                    await entry.DataStream.CopyToAsync(target, ct);
                break;
            }
        }

        if (!File.Exists(temp))
            throw new InvalidOperationException("下载包里没有找到 ffmpeg.exe。");

        File.Move(temp, ManagedPath, overwrite: true);
        progress?.Report(ProgressReport.Info($"ffmpeg 已就绪：{ManagedPath}"));
        return ManagedPath;
    }
}
