using System.Diagnostics;
using System.IO;

namespace McAssetExtractor.Core;

/// <summary>转换目标格式。</summary>
public enum AudioTargetFormat
{
    Mp3,
    Wav
}

/// <summary>一次音频转换任务的参数。</summary>
public sealed class AudioConvertOptions
{
    /// <summary>ffmpeg.exe 的完整路径（必须是可执行的文件）。</summary>
    public string FfmpegPath { get; init; } = string.Empty;

    /// <summary>要扫描 .ogg 的源目录（一般就是某个版本的导出目录）。</summary>
    public string SourceDir { get; init; } = string.Empty;

    /// <summary>转换结果写到哪里，子目录结构按源目录相对路径保留。</summary>
    public string OutputDir { get; init; } = string.Empty;

    public AudioTargetFormat Format { get; init; } = AudioTargetFormat.Mp3;

    /// <summary>是否连子目录一起扫（默认 true，Minecraft 音效都在 sounds/ 下面）。</summary>
    public bool Recursive { get; init; } = true;

    /// <summary>目标文件已存在时是否重转。</summary>
    public bool Overwrite { get; init; }

    /// <summary>同时跑几个 ffmpeg 进程。</summary>
    public int Parallelism { get; init; } = 4;
}

/// <summary>转换统计。</summary>
public sealed class AudioConvertStats
{
    public int Total { get; set; }
    public int Converted { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public bool Cancelled { get; set; }
}

/// <summary>
/// OGG → MP3 / WAV。.NET 本身没有 Vorbis 解码器，所以这里调用 ffmpeg 子进程完成真正的转码；
/// 程序只负责找文件、拼参数、并发调度、统计与错误汇报。
/// </summary>
public static class AudioConverter
{
    public const string Extension = ".ogg";

    /// <summary>列出源目录下所有 .ogg（按相对路径排序，日志看起来更整齐）。</summary>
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

    /// <summary>输出扩展名，用于改名与去重判断。</summary>
    public static string TargetExtension(AudioTargetFormat format) =>
        format == AudioTargetFormat.Wav ? ".wav" : ".mp3";

    /// <summary>源文件 → 目标文件（保留子目录结构）。</summary>
    public static string MapTarget(string sourceDir, string outputDir, string sourceFile, AudioTargetFormat format)
    {
        var relative = Path.GetRelativePath(sourceDir, sourceFile);
        var relDir = Path.GetDirectoryName(relative) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(relative) + TargetExtension(format);
        return Path.Combine(outputDir, relDir, name);
    }

    /// <summary>先跑一次 ffmpeg -version，确认这个 exe 真能用。</summary>
    public static async Task<string> ProbeAsync(string ffmpegPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
            throw new FileNotFoundException("找不到 ffmpeg.exe，请先选择或下载。", ffmpegPath);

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
            ?? throw new InvalidOperationException("无法启动 ffmpeg。");
        var text = await process.StandardOutput.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        if (process.ExitCode != 0)
            throw new InvalidOperationException("ffmpeg 无法正常运行（退出码 " + process.ExitCode + "）。");

        var firstLine = text.Split('\n').FirstOrDefault()?.Trim() ?? "ffmpeg";
        return firstLine;
    }

    /// <summary>执行转换，单条失败只记日志不中断。</summary>
    public static async Task<AudioConvertStats> RunAsync(
        AudioConvertOptions options,
        IProgress<ProgressReport>? progress,
        CancellationToken ct)
    {
        var files = FindOggFiles(options.SourceDir, options.Recursive);
        var stats = new AudioConvertStats { Total = files.Count };

        if (files.Count == 0)
        {
            progress?.Report(ProgressReport.Warn("源目录里没有 .ogg 文件。"));
            return stats;
        }

        var extension = TargetExtension(options.Format);
        progress?.Report(ProgressReport.Info(
            $"开始转换 {files.Count} 个 .ogg → {extension.ToUpperInvariant()}，输出到 {options.OutputDir}…"));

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
                        Message = $"[跳过] {relative}：目标已存在"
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
                    Message = $"[转换] {relative} → {Path.GetFileName(target)}"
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
                    Message = $"[失败] {relative}：{ex.Message}"
                });
            }
        });

        stats.Converted = converted;
        stats.Skipped = skipped;
        stats.Failed = failed;
        return stats;
    }

    /// <summary>跑一次转码；成功返回 null，失败返回 ffmpeg 的错误摘要。</summary>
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

        // 用 ArgumentList 逐个传参，路径里有空格/中文也不用手工加引号
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", input, "-vn" })
            info.ArgumentList.Add(arg);

        if (format == AudioTargetFormat.Mp3)
        {
            // VBR q2 ≈ 190 kbps，听感/体积平衡点
            info.ArgumentList.Add("-acodec");
            info.ArgumentList.Add("libmp3lame");
            info.ArgumentList.Add("-q:a");
            info.ArgumentList.Add("2");
        }
        else
        {
            // 16 位 PCM，采样率保持原样
            info.ArgumentList.Add("-acodec");
            info.ArgumentList.Add("pcm_s16le");
        }

        info.ArgumentList.Add(output);

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("无法启动 ffmpeg。");

        // 取消时连同子进程一起杀掉，避免留下僵尸 ffmpeg
        await using var registration = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程可能刚好自己退出了
            }
        });

        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        _ = process.StandardOutput.ReadToEndAsync(ct); // 不吃掉的话 ffmpeg 可能卡在管道上

        await process.WaitForExitAsync(ct);
        var stderr = await stderrTask;

        if (process.ExitCode == 0 && File.Exists(output))
            return null;

        TryDelete(output); // 半截文件不要留着
        var message = stderr.Trim();
        if (message.Length > 300)
            message = message[^300..];
        return string.IsNullOrEmpty(message) ? $"ffmpeg 退出码 {process.ExitCode}" : message;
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
            // 清理失败不影响主流程
        }
    }
}
