namespace McAssetExtractor.Core;

public enum LogLevel
{
    Info,
    Success,
    Warn,
    Error
}

/// <summary>
/// 后台任务 → UI 线程的进度汇报包。
/// UI 侧用 Progress&lt;T&gt; 接收，回调会自动切回 UI 线程，不必手写 Dispatcher。
/// </summary>
public sealed class ProgressReport
{
    public int Processed { get; init; }
    public int Total { get; init; }
    public string? Message { get; init; }
    public LogLevel Level { get; init; } = LogLevel.Info;

    public static ProgressReport Info(string message) => new() { Message = message, Level = LogLevel.Info };
    public static ProgressReport Warn(string message) => new() { Message = message, Level = LogLevel.Warn };
}
