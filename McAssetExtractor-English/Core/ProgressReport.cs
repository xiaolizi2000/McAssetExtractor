namespace McAssetExtractor.Core;

public enum LogLevel
{
    Info,
    Success,
    Warn,
    Error
}

/// <summary>
/// A progress message passed from the background work back to the UI.
/// The UI receives it through Progress&lt;T&gt;, which marshals the callback onto the UI thread,
/// so no manual Dispatcher code is needed.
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
