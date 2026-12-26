using System.Diagnostics;
using System.IO;

namespace McAssetExtractor.Core;

/// <summary>Target audio format.</summary>
public enum AudioTargetFormat
{
    Mp3,
    Wav
}

/// <summary>Parameters for one audio-conversion job.</summary>
public sealed class AudioConvertOptions
{
    /// <summary>Full path to a working ffmpeg.exe.</summary>
    public string FfmpegPath { get; init; } = string.Empty;

    /// <summary>Folder to scan for .ogg files (usually one version's export folder).</summary>
    public string SourceDir { get; init; } = string.Empty;

    /// <summary>Where converted files go; the sub-folder layout of the source is preserved.</summary>
    public string OutputDir { get; init; } = string.Empty;

    public AudioTargetFormat Format { get; init; } = AudioTargetFormat.Mp3;

    /// <summary>Also scan sub-folders (true by default — Minecraft sounds live under sounds/).</summary>
    public bool Recursive { get; init; } = true;

    /// <summary>Re-convert when the target file already exists.</summary>
    public bool Overwrite { get; init; }

    /// <summary>How many ffmpeg processes run at the same time.</summary>
    public int Parallelism { get; init; } = 4;
}

/// <summary>Conversion counters.</summary>
public sealed class AudioConvertStats
{
    public int Total { get; set; }
    public int Converted { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public bool Cancelled { get; set; }
}

/// <summary>
/// OGG → MP3 / WAV. .NET ships no Vorbis decoder, so the real transcoding is delegated to an
/// ffmpeg child process; this class only finds files, builds arguments, schedules them in parallel
/// and reports progress and errors.
/// </summary>
public static class AudioConverter
{
    public const string Extension = ".ogg";

    /// <summary>List every .ogg under the source folder (sorted, so the log reads neatly).</summary>
    public static List<string> FindOggFiles(string sourceDir, bool recursive)
    {
        if (!Directory.Exists(sourceDir))
            return new List<string>();

        return Directory
            .EnumerateFiles(sourceDir, "*" + Extension,
                recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Output extension, used for renaming and skip checks.</summary>
    public static string TargetExtension(AudioTargetFormat format) =>
        format == AudioTargetFormat.Wav ? ".wav" : ".mp3";

    /// <summary>Source file → target file, keeping the sub-folder layout.</summary>
    public static string MapTarget(string sourceDir, string outputDir, string sourceFile, AudioTargetFormat format)
    {
        var relative = Path.GetRelativePath(sourceDir, sourceFile);
        var relDir = Path.GetDirectoryName(relative) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(relative) + TargetExtension(format);
        return Path.Combine(outputDir, relDir, name);
    }

    /// <summary>Run ffmpeg -version once to prove this exe actually works.</summary>
    public static async Task<string> ProbeAsync(string ffmpegPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
            throw new FileNotFoundException("ffmpeg.exe was not found. Pick one or download it first.", ffmpegPath);

        var info = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("-version");

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("ffmpeg could not be started.");
        var text = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        if (process.ExitCode != 0)
            throw new InvalidOperationException("ffmpeg did not run correctly (exit code " + process.ExitCode + ").");

        var firstLine = text.Split('\n').FirstOrDefault()?.Trim() ?? "ffmpeg";
        return firstLine;
    }

    /// <summary>Run the conversion; a single failure is logged and the job keeps going.</summary>
    public static async Task<AudioConvertStats> RunAsync(
        AudioConvertOptions options,
        IProgress<ProgressReport>? progress,
        CancellationToken ct)
    {
        var files = FindOggFiles(options.SourceDir, options.Recursive);
        var stats = new AudioConvertStats { Total = files.Count };

        if (files.Count == 0)
        {
            progress?.Report(ProgressReport.Warn("No .ogg files in the source folder."));
            return stats;
        }

        var extension = TargetExtension(options.Format);
        progress?.Report(ProgressReport.Info(
            $"Converting {files.Count} .ogg → {extension.ToUpperInvariant()}, writing to {options.OutputDir}…"));

        var done = 0;
        var converted = 0;
        var skipped = 0;
        var failed = 0;

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(options.Parallelism, 1, 16),
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(files, parallelOptions, async (file, token) =>
        {
            var processed = Interlocked.Increment(ref done);
            var target = MapTarget(options.SourceDir, options.OutputDir, file, options.Format);
            var relative = Path.GetRelativePath(options.SourceDir, file);

            try
            {
                if (File.Exists(target) && !options.Overwrite)
                {
                    Interlocked.Increment(ref skipped);
                    progress?.Report(new ProgressReport
                    {
                        Processed = processed,
                        Total = stats.Total,
                        Level = LogLevel.Warn,
                        Message = $"[skip] {relative}: target already exists"
                    });
                    return;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                var error = await RunFfmpegAsync(options.FfmpegPath, options.Format, file, target, token);
                if (error is not null)
                    throw new InvalidOperationException(error);

                Interlocked.Increment(ref converted);
                progress?.Report(new ProgressReport
                {
                    Processed = processed,
                    Total = stats.Total,
                    Level = LogLevel.Success,
                    Message = $"[convert] {relative} → {Path.GetFileName(target)}"
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref failed);
                progress?.Report(new ProgressReport
                {
                    Processed = processed,
                    Total = stats.Total,
                    Level = LogLevel.Error,
                    Message = $"[fail] {relative}: {ex.Message}"
                });
            }
        });

        stats.Converted = converted;
        stats.Skipped = skipped;
        stats.Failed = failed;
        return stats;
    }

    /// <summary>One transcode. Returns null on success, or a short ffmpeg error summary.</summary>
    private static async Task<string?> RunFfmpegAsync(
        string ffmpegPath, AudioTargetFormat format, string input, string output, CancellationToken ct)
    {
        var info = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        // ArgumentList quotes each value for us, so spaces or non-ASCII paths are safe
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", input, "-vn" })
            info.ArgumentList.Add(arg);

        if (format == AudioTargetFormat.Mp3)
        {
            // VBR q2 ≈ 190 kbps, a good size/quality trade-off
            info.ArgumentList.Add("-acodec");
            info.ArgumentList.Add("libmp3lame");
            info.ArgumentList.Add("-q:a");
            info.ArgumentList.Add("2");
        }
        else
        {
            // 16-bit PCM, keep the original sample rate
            info.ArgumentList.Add("-acodec");
            info.ArgumentList.Add("pcm_s16le");
        }

        info.ArgumentList.Add(output);

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("ffmpeg could not be started.");

        // Kill the child too on cancel, otherwise ffmpeg lingers
        await using var registration = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // the process may have exited on its own already
            }
        });

        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        _ = process.StandardOutput.ReadToEndAsync(ct); // not draining can block ffmpeg on the pipe

        await process.WaitForExitAsync(ct);
        var stderr = await stderrTask;

        if (process.ExitCode == 0 && File.Exists(output))
            return null;

        TryDelete(output); // never leave a half-written file behind
        var message = stderr.Trim();
        if (message.Length > 300)
            message = message[^300..];
        return string.IsNullOrEmpty(message) ? $"ffmpeg exit code {process.ExitCode}" : message;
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
            // cleanup failure must not break the job
        }
    }
}
