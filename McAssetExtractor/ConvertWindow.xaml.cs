using System.IO;
using System.Windows;
using McAssetExtractor.Core;

namespace McAssetExtractor;

/// <summary>
/// 音频转换窗口：把导出目录里的 .ogg 批量转成 MP3 / WAV。
/// 真正的解码交给 ffmpeg，这里只管界面、确认、进度和取消。
/// </summary>
public partial class ConvertWindow : Window
{
    private CancellationTokenSource? _cts;
    private int _logLines;

    /// <summary>从主窗口传入的默认源目录（一般是当前版本的导出目录）。</summary>
    public string InitialSourceDir { get; set; } = string.Empty;

    /// <summary>默认目标格式，导出完成后弹窗时用 MP3。</summary>
    public AudioTargetFormat InitialFormat { get; set; } = AudioTargetFormat.Mp3;

    public ConvertWindow()
    {
        InitializeComponent();

        // 无边框窗口自己画圆角（Win11 交给 DWM，Win10 用窗口区域裁角）
        RoundedWindow.Apply(this);

        FfmpegBox.Text = FfmpegProvider.Locate() ?? string.Empty;
        WorkerText.Text = "4 个进程";
    }

    private bool _initialized;

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);

        // ContentRendered 在窗口从最小化恢复时可能再次触发，这里只做一次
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
            AppendLog("请先选择源目录（一般是导出的版本目录，例如 …\\MinecraftAssets\\26.4）。");
        }

        if (InitialFormat == AudioTargetFormat.Wav)
            FormatCombo.SelectedIndex = 1;

        if (string.IsNullOrWhiteSpace(FfmpegBox.Text))
            AppendLog("没有在系统里找到 ffmpeg：可以点「下载 ffmpeg」自动装到工具目录（约 21 MB），或手动选择已有的 ffmpeg.exe。");
    }

    // ==================================================================
    // 自定义标题栏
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
                // 鼠标已经松开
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

        MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        MaxButton.ToolTip = WindowState == WindowState.Maximized ? "还原" : "最大化";

        // WindowChrome 最大化会把窗口外扩一圈（露出边框），用等量内边距补回来
        if (Content is System.Windows.Controls.Border shell)
            shell.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    // ==================================================================
    // 基础交互
    // ==================================================================
    private AudioTargetFormat SelectedFormat =>
        FormatCombo.SelectedIndex == 1 ? AudioTargetFormat.Wav : AudioTargetFormat.Mp3;

    private int WorkerCount => Math.Clamp((int)Math.Round(WorkerSlider.Value), 1, 8);

    private void WorkerSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WorkerText is not null)
            WorkerText.Text = WorkerCount + " 个进程";
    }

    private void SourceBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // 换源目录时顺手把输出目录跟着换（用户改过就不动）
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

    private string _lastSource = string.Empty;

    /// <summary>默认输出：源目录同级、按格式命名，避免和导出的 .ogg 混在一起。</summary>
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
            Title = "选择包含 .ogg 的源目录",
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
            Title = "选择转换结果输出目录",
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
            Title = "选择 ffmpeg.exe",
            Filter = "ffmpeg (ffmpeg.exe)|ffmpeg.exe|可执行文件 (*.exe)|*.exe"
        };

        if (dialog.ShowDialog(this) == true)
            FfmpegBox.Text = dialog.FileName;
    }

    // ==================================================================
    // 下载 ffmpeg
    // ==================================================================
    private async void GetFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(this,
            "将从一个公开镜像下载 ffmpeg 静态包（约 21 MB），解压到工具自己的目录：\n" +
            FfmpegProvider.ToolDir + "\n\n不会修改系统 PATH，也不会安装到 Program Files。继续吗？",
            "下载 ffmpeg", MessageBoxButton.OKCancel, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.OK)
            return;

        GetFfmpegButton.IsEnabled = false;
        StatusText.Text = "正在下载 ffmpeg…";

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
            StatusText.Text = "ffmpeg 已就绪";
        }
        catch (Exception ex)
        {
            StatusText.Text = "下载失败";
            AppendLog("下载 ffmpeg 失败：" + ex.Message, LogLevel.Error);
            MessageBox.Show(this, "下载 ffmpeg 失败：\n" + ex.Message, "提示",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            GetFfmpegButton.IsEnabled = true;
        }
    }

    // ==================================================================
    // 扫描 / 转换
    // ==================================================================
    private void Scan_Click(object sender, RoutedEventArgs e) => AutoScan();

    private void AutoScan()
    {
        var source = SourceBox.Text.Trim();
        if (!Directory.Exists(source))
        {
            ScanText.Text = "源目录不存在";
            return;
        }

        var files = AudioConverter.FindOggFiles(source, RecursiveCheck.IsChecked == true);
        var size = files.Sum(f => new FileInfo(f).Length) / 1024.0 / 1024.0;

        ScanText.Text = files.Count == 0
            ? "这个目录里没有 .ogg 文件"
            : $"找到 {files.Count} 个 .ogg（共 {size:0.#} MB），将输出为 {AudioConverter.TargetExtension(SelectedFormat).ToUpperInvariant()}";

        StatusText.Text = "已扫描";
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
            MessageBox.Show(this, "源目录不存在。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            MessageBox.Show(this, "请先选择输出目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!File.Exists(ffmpeg))
        {
            // 再找一次，用户可能刚把 ffmpeg 装进 PATH
            ffmpeg = FfmpegProvider.Locate() ?? string.Empty;
            FfmpegBox.Text = ffmpeg;
        }

        if (!File.Exists(ffmpeg))
        {
            MessageBox.Show(this,
                "找不到 ffmpeg.exe。\n可以点「下载 ffmpeg（约 21 MB）」自动装到工具目录，或用「浏览…」选择已经有的 ffmpeg.exe。",
                "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var files = AudioConverter.FindOggFiles(source, RecursiveCheck.IsChecked == true);
        if (files.Count == 0)
        {
            MessageBox.Show(this, "源目录里没有 .ogg 文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // ---------- 确认：真正开始前把数量、格式、输出位置说清楚 ----------
        var format = SelectedFormat;
        var ext = AudioConverter.TargetExtension(format).ToUpperInvariant();
        var confirm = MessageBox.Show(this,
            $"将把 {files.Count} 个 .ogg 转换为 {ext}。\n\n" +
            $"源目录：{source}\n输出目录：{output}\n同时转换：{WorkerCount} 个\n" +
            (OverwriteCheck.IsChecked == true ? "已存在同名文件会被覆盖。" : "已存在同名文件会跳过。") +
            "\n\n现在开始吗？",
            "确认转换", MessageBoxButton.OKCancel, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.OK)
            return;

        // ---------- 执行 ----------
        LogBox.Clear();
        _logLines = 0;
        _cts = new CancellationTokenSource();
        SetRunningState(true);
        StatusText.Text = "正在转换…";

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

            var summary = $"转换 {stats.Converted} / 跳过 {stats.Skipped} / 失败 {stats.Failed}";

            // Progress<T> 的报告是异步投递的，最后一条可能晚于这里到达，收尾时显式补满
            if (stats.Total > 0)
            {
                Progress.Maximum = stats.Total;
                Progress.Value = stats.Total;
                ProgressText.Text = $"{stats.Total} / {stats.Total}";
            }

            AppendLog($"全部完成：{summary}（共 {stats.Total} 条）。", LogLevel.Success);
            StatusText.Text = "完成 — " + summary;
        }
        catch (OperationCanceledException)
        {
            AppendLog("已取消，已完成的部分保留在输出目录。", LogLevel.Warn);
            StatusText.Text = "已取消";
        }
        catch (Exception ex)
        {
            AppendLog("转换异常中止：" + ex.Message, LogLevel.Error);
            StatusText.Text = "异常中止";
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
        StatusText.Text = "正在取消…";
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
