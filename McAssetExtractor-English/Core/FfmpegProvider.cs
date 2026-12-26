using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace McAssetExtractor.Core;

/// <summary>
/// Finds (or downloads) ffmpeg.exe.
/// .NET has no Vorbis decoder, so audio conversion needs ffmpeg; lookup order and download are
/// wrapped here, and the download lands inside the tool's own folder instead of touching PATH.
/// </summary>
public static class FfmpegProvider
{
    /// <summary>Where the tool keeps its own copy: %LOCALAPPDATA%\McAssetExtractor\ffmpeg\ffmpeg.exe</summary>
    public static string ManagedPath => Path.Combine(ToolDir, "ffmpeg.exe");

    public static string ToolDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "McAssetExtractor", "ffmpeg");

    /// <summary>Package source (@ffmpeg-installer/win32-x64 ships a static ffmpeg.exe, ~21 MB).</summary>
    private const string RegistryUrl = "https://registry.npmmirror.com/@ffmpeg-installer/win32-x64";

    /// <summary>Look for ffmpeg in «tool folder → PATH → common install locations»; null when absent.</summary>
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
                // a bad fragment in PATH, skip it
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
    /// Download and extract ffmpeg.exe to <see cref="ManagedPath"/>, returning the path.
    /// The package is ~21 MB: read it fully into memory first so nothing half-written hits disk.
    /// </summary>
    public static async Task<string> DownloadAsync(
        IProgress<ProgressReport>? progress, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("McAssetExtractor/1.0 (+WPF)");

        progress?.Report(ProgressReport.Info("Resolving the ffmpeg download link…"));
        var metaJson = await http.GetStringAsync(RegistryUrl, ct);
        using var meta = JsonDocument.Parse(metaJson);

        var latest = meta.RootElement.GetProperty("dist-tags").GetProperty("latest").GetString()
                     ?? throw new InvalidOperationException("Could not read the ffmpeg package version.");
        var tarball = meta.RootElement.GetProperty("versions").GetProperty(latest)
            .GetProperty("dist").GetProperty("tarball").GetString()
            ?? throw new InvalidOperationException("Could not read the ffmpeg download link.");

        progress?.Report(ProgressReport.Info($"Downloading ffmpeg {latest} (~21 MB)…"));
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
                // entries are named like package/ffmpeg.exe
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
            throw new InvalidOperationException("ffmpeg.exe was not found inside the downloaded package.");

        File.Move(temp, ManagedPath, overwrite: true);
        progress?.Report(ProgressReport.Info($"ffmpeg is ready: {ManagedPath}"));
        return ManagedPath;
    }
}
