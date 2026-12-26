using System.IO;
using System.Windows;
using McAssetExtractor.Core;

namespace McAssetExtractor;

/// <summary>
/// Audio conversion window: batch-converts the .ogg files in an export folder to MP3 / WAV.
/// The decoding itself is done by ffmpeg; this window handles the UI, the confirmation,
/// progress and cancellation.
/// </summary>
public partial class ConvertWindow : Window
{
    private CancellationTokenSource? _cts;
    private int _logLines;
    private string _lastSource = string.Empty;
    private bool _initialized;

    /// <summary>Default source folder passed in by the main window (usually the version's export folder).</summary>
    public string InitialSourceDir { get; set; } = string.Empty;

    /// <summary>Default target format; the post-export prompt uses MP3.</summary>
    public AudioTargetFormat InitialFormat { get; set; } = AudioTargetFormat.Mp3;

    public ConvertWindow()
    {
        InitializeComponent();

        // Rounded corners for the borderless window (DWM on Win11, a window region on Win10)
        RoundedWindow.Apply(this);

        FfmpegBox.Text = FfmpegProvider.Locate() ?? string.Empty;
        WorkerText.Text = "4 processes";
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);

        // ContentRendered can fire again when the window is restored from minimized state
        if (_initialized)
            return;
        _initialized = true;

        if (!string.IsNullOrWhiteSpace(InitialSourceDir))
        {
            SourceBox.Text = InitialSourceDir;
            OutputBox.Text = DefaultOutputFor(InitialSourceDir, SelectedFormat);
            AutoScan();
        }
        else if (string.IsNullOrWhiteSpace(SourceBox.Text))
        {
            AppendLog("Pick a source folder first (usually a version's export folder, e.g. …\\MinecraftAssets\\26.4).");
        }

        if (InitialFormat == AudioTargetFormat.Wav)
            FormatCombo.SelectedIndex = 1;

        if (string.IsNullOrWhiteSpace(FfmpegBox.Text))
            AppendLog("No ffmpeg found on this system: use “Download ffmpeg” to fetch it into the tool's own folder (~21 MB), or browse to an existing ffmpeg.exe.");
    }

    // ==================================================================
    // Custom title bar
    // ==================================================================
    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // the mouse button was already released
            }
        }
    }

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (MaxButton is null)
            return;

        // Restore glyph (Segoe MDL2 E923) while maximized, otherwise the maximize glyph (E922)
        MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        MaxButton.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";

        // WindowChrome extends a maximized window by a few pixels; pad the shell back in
        if (Content is System.Windows.Controls.Border shell)
            shell.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    // ==================================================================
    // Basic interaction
    // ==================================================================
    private AudioTargetFormat SelectedFormat =>
        FormatCombo.SelectedIndex == 1 ? AudioTargetFormat.Wav : AudioTargetFormat.Mp3;

    private int WorkerCount => Math.Clamp((int)Math.Round(WorkerSlider.Value), 1, 8);

    private void WorkerSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WorkerText is not null)
            WorkerText.Text = WorkerCount + " processes";
    }

    private void SourceBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // Follow the source folder with the default output name, unless the user typed their own
        if (OutputBox is null)
            return;

        var source = SourceBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(source))
            return;

        if (string.IsNullOrWhiteSpace(OutputBox.Text) ||
            OutputBox.Text == DefaultOutputFor(_lastSource, SelectedFormat))
        {
            OutputBox.Text = DefaultOutputFor(source, SelectedFormat);
        }

        _lastSource = source;
    }

    /// <summary>Default output: next to the source, named after the format, so .ogg and .mp3 never mix.</summary>
    private static string DefaultOutputFor(string sourceDir, AudioTargetFormat format)
    {
        if (string.IsNullOrWhiteSpace(sourceDir))
            return string.Empty;

        var trimmed = sourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed + (format == AudioTargetFormat.Wav ? "-wav" : "-mp3");
    }

    private void BrowseSource_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose the folder that holds the .ogg files",
            Multiselect = false
        };

        if (Directory.Exists(SourceBox.Text.Trim()))
            dialog.InitialDirectory = SourceBox.Text.Trim();

        if (dialog.ShowDialog(this) == true)
            SourceBox.Text = dialog.FolderName;
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose where converted files should go",
            Multiselect = false
        };

        if (Directory.Exists(OutputBox.Text.Trim()))
            dialog.InitialDirectory = OutputBox.Text.Trim();
        else if (Directory.Exists(SourceBox.Text.Trim()))
            dialog.InitialDirectory = SourceBox.Text.Trim();

        if (dialog.ShowDialog(this) == true)
            OutputBox.Text = dialog.FolderName;
    }

    private void BrowseFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose ffmpeg.exe",
            Filter = "ffmpeg (ffmpeg.exe)|ffmpeg.exe|Executables (*.exe)|*.exe"
        };

        if (dialog.ShowDialog(this) == true)
            FfmpegBox.Text = dialog.FileName;
    }

    // ==================================================================
    // Download ffmpeg
    // ==================================================================
    private async void GetFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(this,
            "This downloads an ffmpeg static build from a public mirror (~21 MB) and unpacks it into the tool's own folder:\n" +
            FfmpegProvider.ToolDir + "\n\nIt does not change PATH and does not install into Program Files. Continue?",
            "Download ffmpeg", MessageBoxButton.OKCancel, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.OK)
            return;

        GetFfmpegButton.IsEnabled = false;
        StatusText.Text = "Downloading ffmpeg…";

        var progress = new Progress<ProgressReport>(report =>
        {
            if (!string.IsNullOrEmpty(report.Message))
                AppendLog(report.Message);
        });

        try
        {
            using var cts = new CancellationTokenSource();
            var path = await FfmpegProvider.DownloadAsync(progress, cts.Token);
            FfmpegBox.Text = path;
            StatusText.Text = "ffmpeg is ready";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Download failed";
            AppendLog("Could not download ffmpeg: " + ex.Message, LogLevel.Error);
            MessageBox.Show(this, "Could not download ffmpeg:\n" + ex.Message, "Notice",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            GetFfmpegButton.IsEnabled = true;
        }
    }

    // ==================================================================
    // Scan / convert
    // ==================================================================
    private void Scan_Click(object sender, RoutedEventArgs e) => AutoScan();

    private void AutoScan()
    {
        var source = SourceBox.Text.Trim();
        if (!Directory.Exists(source))
        {
            ScanText.Text = "Source folder does not exist";
            return;
        }

        var files = AudioConverter.FindOggFiles(source, RecursiveCheck.IsChecked == true);
        var size = files.Sum(f => new FileInfo(f).Length) / 1024.0 / 1024.0;

        ScanText.Text = files.Count == 0
            ? "No .ogg files in this folder"
            : $"Found {files.Count} .ogg files ({size:0.#} MB), target format {AudioConverter.TargetExtension(SelectedFormat).ToUpperInvariant()}";

        StatusText.Text = "Scanned";
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
            return;

        var source = SourceBox.Text.Trim();
        var output = OutputBox.Text.Trim();
        var ffmpeg = FfmpegBox.Text.Trim();

        if (!Directory.Exists(source))
        {
            MessageBox.Show(this, "The source folder does not exist.", "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            MessageBox.Show(this, "Pick an output folder first.", "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!File.Exists(ffmpeg))
        {
            // look again: the user may have just installed ffmpeg into PATH
            ffmpeg = FfmpegProvider.Locate() ?? string.Empty;
            FfmpegBox.Text = ffmpeg;
        }

        if (!File.Exists(ffmpeg))
        {
            MessageBox.Show(this,
                "ffmpeg.exe was not found.\nUse “Download ffmpeg (~21 MB)” to fetch it into the tool folder, or browse to an existing ffmpeg.exe.",
                "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var files = AudioConverter.FindOggFiles(source, RecursiveCheck.IsChecked == true);
        if (files.Count == 0)
        {
            MessageBox.Show(this, "The source folder has no .ogg files.", "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // ---------- Confirmation: state count, format and destination before starting ----------
        var format = SelectedFormat;
        var ext = AudioConverter.TargetExtension(format).ToUpperInvariant();
        var confirm = MessageBox.Show(this,
            $"Convert {files.Count} .ogg files to {ext}.\n\n" +
            $"Source: {source}\nOutput: {output}\nIn parallel: {WorkerCount}\n" +
            (OverwriteCheck.IsChecked == true ? "Existing files with the same name will be overwritten." : "Existing files with the same name will be skipped.") +
            "\n\nStart now?",
            "Confirm conversion", MessageBoxButton.OKCancel, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.OK)
            return;

        // ---------- Run ----------
        LogBox.Clear();
        _logLines = 0;
        _cts = new CancellationTokenSource();
        SetRunningState(true);
        StatusText.Text = "Converting…";

        var progress = new Progress<ProgressReport>(report =>
        {
            if (!string.IsNullOrEmpty(report.Message))
                AppendLog(report.Message, report.Level);

            // Progress<T> delivers asynchronously, so a stale report can arrive after the run
            // finished; never let the bar move backwards
            if (report.Total > 0 && report.Processed > Progress.Value)
            {
                Progress.Maximum = report.Total;
                Progress.Value = report.Processed;
                ProgressText.Text = $"{report.Processed} / {report.Total}";
            }
        });

        try
        {
            var stats = await AudioConverter.RunAsync(new AudioConvertOptions
            {
                FfmpegPath = ffmpeg,
                SourceDir = source,
                OutputDir = output,
                Format = format,
                Recursive = RecursiveCheck.IsChecked == true,
                Overwrite = OverwriteCheck.IsChecked == true,
                Parallelism = WorkerCount
            }, progress, _cts.Token);

            var summary = $"converted {stats.Converted} / skipped {stats.Skipped} / failed {stats.Failed}";
            AppendLog($"All done: {summary} ({stats.Total} files).", LogLevel.Success);
            StatusText.Text = "Finished — " + summary;
        }
        catch (OperationCanceledException)
        {
            AppendLog("Cancelled. What was already converted stays in the output folder.", LogLevel.Warn);
            StatusText.Text = "Cancelled";
        }
        catch (Exception ex)
        {
            AppendLog("Conversion aborted: " + ex.Message, LogLevel.Error);
            StatusText.Text = "Aborted";
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetRunningState(false);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is null || _cts.IsCancellationRequested)
            return;

        _cts.Cancel();
        StatusText.Text = "Cancelling…";
    }

    private void SetRunningState(bool running)
    {
        StartButton.IsEnabled = !running;
        CancelButton.IsEnabled = running;
        ScanButton.IsEnabled = !running;
        SourceBox.IsEnabled = !running;
        OutputBox.IsEnabled = !running;
        FormatCombo.IsEnabled = !running;
        RecursiveCheck.IsEnabled = !running;
        OverwriteCheck.IsEnabled = !running;
        WorkerSlider.IsEnabled = !running;
        FfmpegBox.IsEnabled = !running;
        GetFfmpegButton.IsEnabled = !running;

        if (running)
        {
            Progress.Maximum = 1;
            Progress.Value = 0;
            ProgressText.Text = "0 / 0";
        }
    }

    private void AppendLog(string message, LogLevel level = LogLevel.Info)
    {
        if (_logLines > 4000)
        {
            LogBox.Clear();
            _logLines = 0;
        }

        LogBox.AppendText(message + Environment.NewLine);
        _logLines++;
        LogBox.ScrollToEnd();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _cts?.Cancel();
        base.OnClosing(e);
    }
}
