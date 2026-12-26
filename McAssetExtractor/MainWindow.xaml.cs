using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using McAssetExtractor.Core;
using Microsoft.Win32;

namespace McAssetExtractor;

public partial class MainWindow : Window
{
    private const int MaxLogLines = 20000;

    private CancellationTokenSource? _cts;
    private int _logLines;

    // ---- 点对点预览用的缓存与防抖 ----
    private readonly DispatcherTimer _previewTimer;
    private bool _previewBusy;
    private AssetIndex? _index;      // 已解析的索引，预览和正式任务共用
    private string? _indexPath;

    public MainWindow()
    {
        InitializeComponent();

        // 无边框窗口自己画圆角（Win11 交给 DWM，Win10 用窗口区域裁角）
        RoundedWindow.Apply(this);

        // 输入时不必每敲一个字符就重算，停顿 350ms 再算一次
        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _previewTimer.Tick += PreviewTimer_Tick;

        InitDefaultPaths();
        RefreshLocalVersions();
        UpdateFilterHint();
        UpdateThreadLabel();
        UpdateVersionFolderPreview();
    }

    // ==================================================================
    // 并发线程滑块
    // ==================================================================
    private int ThreadCount => Math.Clamp((int)Math.Round(ThreadSlider.Value), 1, 32);

    private void ThreadSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // 构造阶段滑块还没建好，直接跳过
        if (ThreadValueText is not null)
            UpdateThreadLabel();
    }

    private void UpdateThreadLabel()
    {
        ThreadValueText.Text = ThreadCount switch
        {
            <= 1 => "1（单线程）",
            <= 8 => $"{ThreadCount} 线程",
            _ => $"{ThreadCount} 线程（较快）"
        };
    }

    private void OutputDirBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateVersionFolderPreview();
    }

    // ==================================================================
    // 版本子文件夹：输出到「输出目录\1.21.4\sounds\…」
    // ==================================================================
    private void VersionFolderCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (VersionFolderPreview is not null)
            UpdateVersionFolderPreview();
    }

    private void UpdateVersionFolderPreview()
    {
        if (VersionFolderPreview is null)
            return;

        if (VersionFolderCheck.IsChecked != true)
        {
            VersionFolderPreview.Text = "→ 直接输出到输出目录";
            return;
        }

        var baseDir = OutputDirBox.Text.Trim();
        var folder = CurrentVersionFolderName();
        VersionFolderPreview.Text = string.IsNullOrEmpty(baseDir)
            ? $"→ …\\{folder}\\"
            : $"→ {Path.Combine(baseDir, folder)}\\";
    }

    /// <summary>
    /// 当前索引对应的版本目录名：线上版本直接用版本号；本地索引先用版本 JSON 反查出
    /// 游戏版本名，查不到就退回 index-&lt;id&gt;。
    /// </summary>
    private string CurrentVersionFolderName()
    {
        if (VersionCombo.SelectedItem is VersionChoice choice &&
            !string.IsNullOrWhiteSpace(choice.VersionId) &&
            choice.VersionId.Contains('.'))
        {
            return SafeFolderName(choice.VersionId);
        }

        var indexId = _index?.Id ?? Path.GetFileNameWithoutExtension(IndexFileBox.Text.Trim());
        if (string.IsNullOrWhiteSpace(indexId))
            return "unknown";

        var mapped = VersionCatalog.FindVersionNameForIndex(MinecraftDir, indexId);
        return SafeFolderName(string.IsNullOrWhiteSpace(mapped) ? "index-" + indexId : mapped);
    }

    private static string SafeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return cleaned.Length > 0 ? cleaned : "unknown";
    }

    // ==================================================================
    // 初始化：按 Minecraft 的约定猜默认路径
    // ==================================================================
    private static string MinecraftDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");

    private void InitDefaultPaths()
    {
        ObjectsDirBox.Text = Path.Combine(MinecraftDir, "assets", "objects");

        // 资源索引默认取 indexes 里最新的 json，省得逐个版本猜
        var indexesDir = Path.Combine(MinecraftDir, "assets", "indexes");
        if (Directory.Exists(indexesDir))
        {
            var newest = new DirectoryInfo(indexesDir)
                .GetFiles("*.json")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();

            if (newest is not null)
                IndexFileBox.Text = newest.FullName;
        }

        OutputDirBox.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "MinecraftAssets");

        // 默认路径填好后先算一次匹配数
        SchedulePreview();
    }

    // ==================================================================
    // 浏览按钮
    // ==================================================================
    private void BrowseObjects_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择 .minecraft\\assets\\objects 目录",
            InitialDirectory = ExistingDirOr(ObjectsDirBox.Text, MinecraftDir)
        };

        if (dialog.ShowDialog(this) == true)
            ObjectsDirBox.Text = dialog.FolderName;
    }

    private void BrowseIndex_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 asset index JSON（.minecraft\\assets\\indexes\\*.json）",
            Filter = "资源索引 JSON (*.json)|*.json|所有文件 (*.*)|*.*",
            InitialDirectory = ExistingDirOr(
                Path.GetDirectoryName(IndexFileBox.Text),
                Path.Combine(MinecraftDir, "assets", "indexes"))
        };

        if (dialog.ShowDialog(this) == true)
            IndexFileBox.Text = dialog.FileName;
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择输出目录",
            InitialDirectory = ExistingDirOr(OutputDirBox.Text, Environment.CurrentDirectory)
        };

        if (dialog.ShowDialog(this) == true)
            OutputDirBox.Text = dialog.FolderName;
    }

    private static string ExistingDirOr(string? candidate, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate))
            return candidate;

        return Directory.Exists(fallback) ? fallback : Environment.CurrentDirectory;
    }

    // ==================================================================
    // 版本切换：本地 indexes 里的索引 + 线上版本（选中即切换索引文件）
    // ==================================================================
    private readonly VersionCatalog _catalog = new(
        Path.Combine(MinecraftDir, "assets", "indexes"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "McAssetExtractor", "indexes"));

    private bool _versionBusy;

    /// <summary>扫描 .minecraft\assets\indexes，把已有索引列进下拉框。</summary>
    private void RefreshLocalVersions()
    {
        VersionCombo.ItemsSource = _catalog.BuildList();
    }

    /// <summary>拉一次官方版本清单（只保留正式版），和本地索引合在一起列出。</summary>
    private async void FetchVersions_Click(object sender, RoutedEventArgs e)
    {
        if (_versionBusy || _cts is not null)
            return;

        var button = (System.Windows.Controls.Button)sender;
        _versionBusy = true;
        button.IsEnabled = false;
        StatsText.Text = "正在获取版本列表…";

        try
        {
            var remoteCount = await _catalog.LoadRemoteAsync();
            VersionCombo.ItemsSource = _catalog.BuildList();
            VersionCombo.IsDropDownOpen = true;

            StatsText.Text = $"版本列表就绪：本地索引 {_catalog.ScanLocal().Count} 个，线上正式版 {remoteCount} 个";
        }
        catch (Exception ex)
        {
            StatsText.Text = "获取版本列表失败：" + ex.Message;
            Warn("获取线上版本列表失败：\n" + ex.Message + "\n\n（本地已下载的索引仍可直接选择使用）");
        }
        finally
        {
            _versionBusy = false;
            button.IsEnabled = true;
        }
    }

    private async void VersionCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_cts is not null || VersionCombo.SelectedItem is not VersionChoice choice)
            return;

        // 选了版本就顺手刷新“输出到 …\版本\”的提示
        UpdateVersionFolderPreview();

        // 键盘前缀搜索会连续触发好几次选择，这里只保留最后一次，避免并发下载和状态错乱
        _pendingChoice = choice;
        if (_versionBusy)
            return;

        _versionBusy = true;
        try
        {
            while (_pendingChoice is not null)
            {
                var current = _pendingChoice;
                _pendingChoice = null;

                if (current.LocalPath is not null)
                {
                    IndexFileBox.Text = current.LocalPath;
                    continue;
                }

                StatsText.Text = $"正在获取 {current.VersionId} 的资源索引…";
                var result = await _catalog.EnsureIndexAsync(current);
                IndexFileBox.Text = result.Path;   // 触发预览重算
                StatsText.Text = result.Message;
            }
        }
        catch (Exception ex)
        {
            StatsText.Text = "获取该版本索引失败：" + ex.Message;
            Warn($"无法获取版本 {choice.VersionId} 的资源索引：\n{ex.Message}");
        }
        finally
        {
            _versionBusy = false;
        }
    }

    private VersionChoice? _pendingChoice;

    // 官方本地化名称表（sounds.json 的 subtitle + lang/zh_cn.json），按需加载一次
    private SoundNameTable? _soundNames;
    private bool _soundNamesTried;

    /// <summary>
    /// 统一入口：带官方名称的展示名称。名称表加载失败时自动退回按目录分类。
    /// </summary>
    private string DescribeName(string logicalPath)
    {
        EnsureSoundNames();
        return AssetNaming.Describe(logicalPath, _soundNames);
    }

    private void EnsureSoundNames()
    {
        if (_soundNamesTried)
            return;

        _soundNamesTried = true;

        if (_index is null)
            return;

        var objectsDir = ObjectsDirBox.Text.Trim();
        if (!Directory.Exists(objectsDir))
            return;

        _soundNames = SoundNameTable.TryLoad(_index, objectsDir, "zh_cn", MinecraftDir);
        if (_soundNames is not null)
        {
            AppendLog($"已加载游戏自带名称：{_soundNames.SubtitleCount} 条音效字幕、" +
                      $"{_soundNames.DiscCount} 张唱片曲名（来源：{_soundNames.Source}）。",
                      LogLevel.Info, withStamp: false);
        }
    }

    // ==================================================================
    // 点对点过滤：输入时实时显示「会提取多少条」
    // ==================================================================
    private void FilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateFilterHint();
        SchedulePreview();
    }

    private void IndexFileBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // 换了索引文件，缓存作废
        _index = null;
        _indexPath = null;
        _soundNames = null;
        _soundNamesTried = false;
        SchedulePreview();
    }

    private void FilterChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // 控件初始化阶段也会触发，此时后面的控件还没创建
        if (FilterBox is null || PreviewText is null)
            return;

        SchedulePreview();
    }

    private void UpdateFilterHint()
    {
        if (FilterHint is null || FilterBox is null)
            return;

        FilterHint.Visibility = string.IsNullOrEmpty(FilterBox.Text)
            ? Visibility.Visible
            : Visibility.Hidden;
    }

    private void SchedulePreview()
    {
        if (_cts is not null) // 任务运行中不改预览
            return;

        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private async void PreviewTimer_Tick(object? sender, EventArgs e)
    {
        _previewTimer.Stop();
        await RefreshPreviewAsync();
    }

    /// <summary>用「当前索引 + 分类 + 搜索条件」算一次条目数，并把结果填进列表（只更新界面，不碰文件）。</summary>
    private async Task RefreshPreviewAsync()
    {
        if (_previewBusy || _cts is not null)
            return;

        var path = IndexFileBox.Text.Trim();

        if (!File.Exists(path))
        {
            PreviewText.Text = "—";
            ResultCountText.Text = "";
            ResultsList.ItemsSource = null;
            return;
        }

        _previewBusy = true;
        try
        {
            var index = await GetIndexAsync(path);
            var entries = AssetFilter.Filter(
                index, SelectedCategory, FilterBox.Text, out _, DescribeName);

            PreviewText.Text = $"{entries.Count} 条";
            FillResultList(index, entries);
        }
        catch (Exception ex)
        {
            PreviewText.Text = "—";
            ResultCountText.Text = "";
            ResultsList.ItemsSource = null;
            PreviewText.ToolTip = "索引读取失败：" + ex.Message;
        }
        finally
        {
            _previewBusy = false;
        }
    }

    /// <summary>列表只显示前 <see cref="MaxResultRows"/> 条，避免上万行卡界面。</summary>
    private const int MaxResultRows = 300;

    private void FillResultList(AssetIndex index, List<AssetEntry> entries)
    {
        var rows = new List<AssetRow>(Math.Min(entries.Count, MaxResultRows));

        foreach (var entry in entries.Take(MaxResultRows))
        {
            var rel = AssetNaming.StripNamespace(entry.LogicalPath);

            // 大小从索引里取，取不到就留空
            var size = index.Objects.TryGetValue(entry.LogicalPath, out var obj) && obj is not null
                ? FormatSize(obj.Size)
                : string.Empty;

            rows.Add(new AssetRow(DescribeName(entry.LogicalPath), rel, size));
        }

        ResultsList.ItemsSource = rows;

        ResultCountText.Text = entries.Count > MaxResultRows
            ? $"共 {entries.Count} 条 · 显示前 {MaxResultRows} 条 · 继续输入可缩小范围"
            : $"共 {entries.Count} 条";
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        <= 0 => string.Empty,
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.##} MB"
    };

    /// <summary>双击某行 = 把搜索条件收窄成这一个文件。</summary>
    private void ResultsList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_cts is not null)
            return; // 任务运行中不改条件

        if (ResultsList.SelectedItem is not AssetRow row)
            return;

        FilterBox.Text = row.Path;      // 完整相对路径本身就是唯一子串，命中即这一条
        FilterBox.CaretIndex = FilterBox.Text.Length;
    }

    private sealed record AssetRow(string Name, string Path, string Size);

    /// <summary>索引只解析一次：预览和正式任务共用同一份缓存。</summary>
    private async Task<AssetIndex> GetIndexAsync(string path)
    {
        if (_index is not null && string.Equals(_indexPath, path, StringComparison.OrdinalIgnoreCase))
            return _index;

        var loaded = await AssetIndexIO.LoadAsync(path);
        _index = loaded;
        _indexPath = path;
        return loaded;
    }

    // ==================================================================
    // 开始 / 取消
    // ==================================================================
    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
            return; // 已在运行，忽略重复点击

        var objectsDir = ObjectsDirBox.Text.Trim();
        var indexPath = IndexFileBox.Text.Trim();
        var outputDir = OutputDirBox.Text.Trim();
        var category = SelectedCategory;
        var pathFilter = FilterBox.Text.Trim();

        if (!Directory.Exists(objectsDir))
        {
            Warn($"objects 目录不存在：\n{objectsDir}");
            return;
        }

        if (!File.Exists(indexPath))
        {
            Warn($"asset index 文件不存在：\n{indexPath}");
            return;
        }

        if (string.IsNullOrWhiteSpace(outputDir))
        {
            Warn("请先选择输出目录。");
            return;
        }

        // ---------- 1. 解析索引（优先复用预览时已解析的结果） ----------
        AssetIndex index;
        try
        {
            index = await GetIndexAsync(indexPath);
        }
        catch (Exception ex)
        {
            Warn("解析 asset index 失败：\n" + ex.Message);
            return;
        }

        // ---------- 2. 分类 + 搜索条件（名称与路径都参与匹配） ----------
        var entries = AssetFilter.Filter(index, category, pathFilter, out var invalidCount, DescribeName);

        // ---------- 3. 先输出任务摘要，便于确认过滤是否符合预期 ----------
        LogBox.Clear();
        _logLines = 0;

        // 按版本隔离：在用户选的输出目录下再套一层「版本名」，多个版本互不覆盖
        var exportDir = outputDir;
        if (VersionFolderCheck.IsChecked == true)
        {
            var versionFolder = CurrentVersionFolderName();
            exportDir = Path.Combine(outputDir, versionFolder);
            AppendLog($"按版本隔离：输出到 {exportDir}");
        }

        AppendLog($"索引 id = {index.Id ?? "(未标注)"}，objects 共 {index.Objects.Count} 条。");
        AppendLog($"分类：{AssetFilter.Describe(category)}" +
                  (pathFilter.Length > 0 ? $"；搜索：{pathFilter}" : "") +
                  $" → 命中 {entries.Count} 条" +
                  (invalidCount > 0 ? $"（另有 {invalidCount} 条哈希异常，已跳过）" : "") + "。");

        foreach (var entry in entries.Take(20))
            AppendLog("    " + DescribeName(entry.LogicalPath) + "  "
                      + AssetNaming.StripNamespace(entry.LogicalPath), LogLevel.Info, withStamp: false);

        if (entries.Count > 20)
            AppendLog($"    …（仅预览前 20 条，共 {entries.Count} 条）", LogLevel.Info, withStamp: false);

        if (entries.Count == 0)
        {
            AppendLog("没有可提取的条目，请检查分类或路径过滤条件。", LogLevel.Warn);
            StatsText.Text = "没有匹配条目";
            return;
        }

        // ---------- 4. 执行 ----------
        _cts = new CancellationTokenSource();
        SetRunningState(true);
        StatsText.Text = "正在处理…";

        // Progress<T> 会把回调 post 回 UI 线程，所以 OnProgress 里可以直接改控件
        var progress = new Progress<ProgressReport>(OnProgress);

        try
        {
            var extractor = new AssetExtractor();
            var stats = await extractor.RunAsync(
                new ExtractOptions
                {
                    ObjectsDir = objectsDir,
                    OutputDir = exportDir,
                    Entries = entries,
                    FlatOutput = KeepTreeCheck.IsChecked != true,
                    VerifySha1 = VerifyCheck.IsChecked == true,
                    Overwrite = OverwriteCheck.IsChecked == true,
                    Parallelism = ThreadCount
                },
                progress,
                _cts.Token);

            var summary = $"本地复制 {stats.LocalCopies} / 网络下载 {stats.Downloaded} / " +
                          $"跳过 {stats.Skipped} / 失败 {stats.Failed}";

            AppendLog($"全部完成：{summary}（共 {stats.Total} 条）。", LogLevel.Success);
            StatsText.Text = "完成 — " + summary;

            // ---------- 5. 有音频就问一句：要不要顺手转成 MP3 ----------
            var oggCount = entries.Count(e =>
                e.LogicalPath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase));
            if (oggCount > 0 && stats.LocalCopies + stats.Downloaded > 0)
            {
                var answer = MessageBox.Show(this,
                    $"这次导出了 {oggCount} 个 .ogg 音频。\n\n要现在把它们转成 MP3 吗？" +
                    "（转换需要 ffmpeg；窗口里可以一键下载约 21 MB 的静态包）",
                    "转换音频", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (answer == MessageBoxResult.Yes)
                    OpenConverter(exportDir, AudioTargetFormat.Mp3);
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog("已取消，已完成的文件保留在输出目录。", LogLevel.Warn);
            StatsText.Text = "已取消";
        }
        catch (Exception ex)
        {
            AppendLog("任务异常中止：" + ex.Message, LogLevel.Error);
            StatsText.Text = "异常中止：" + ex.Message;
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

        AppendLog("正在取消（当前文件处理完就停）…", LogLevel.Warn);
        CancelButton.IsEnabled = false; // 防重复点击，真正的停止由 Token 完成
        _cts.Cancel();
    }

    /// <summary>下拉框顺序与 AssetCategory 的枚举顺序一一对应。</summary>
    private AssetCategory SelectedCategory => CategoryCombo.SelectedIndex switch
    {
        1 => AssetCategory.Sounds,
        2 => AssetCategory.Lang,
        3 => AssetCategory.Font,
        4 => AssetCategory.Textures,
        5 => AssetCategory.Other,
        _ => AssetCategory.All
    };

    private void SetRunningState(bool running)
    {
        StartButton.IsEnabled = !running;
        CancelButton.IsEnabled = running;

        ObjectsDirBox.IsEnabled = !running;
        IndexFileBox.IsEnabled = !running;
        OutputDirBox.IsEnabled = !running;
        CategoryCombo.IsEnabled = !running;
        FilterBox.IsEnabled = !running;
        ResultsList.IsEnabled = !running;
        VersionCombo.IsEnabled = !running;
        ThreadSlider.IsEnabled = !running;
        VersionFolderCheck.IsEnabled = !running;
        KeepTreeCheck.IsEnabled = !running;
        VerifyCheck.IsEnabled = !running;
        OverwriteCheck.IsEnabled = !running;

        if (running)
        {
            Progress.Maximum = 1;
            Progress.Value = 0;
            ProgressText.Text = "0 / 0";
        }
    }

    // ==================================================================
    // 进度回调（已由 Progress<T> 切回 UI 线程）
    // ==================================================================
    private void OnProgress(ProgressReport report)
    {
        if (report.Total > 0)
        {
            Progress.Maximum = report.Total;
            Progress.Value = Math.Min(report.Processed, report.Total);
            ProgressText.Text = $"{report.Processed} / {report.Total}";
        }

        if (!string.IsNullOrEmpty(report.Message))
            AppendLog(report.Message, report.Level);
    }

    private void AppendLog(string message, LogLevel level = LogLevel.Info, bool withStamp = true)
    {
        var mark = level switch
        {
            LogLevel.Success => "✓",
            LogLevel.Warn => "!",
            LogLevel.Error => "✗",
            _ => "·"
        };

        var prefix = withStamp ? $"[{DateTime.Now:HH:mm:ss}] {mark} " : "        ";
        LogBox.AppendText(prefix + message + Environment.NewLine);

        if (++_logLines > MaxLogLines)
        {
            LogBox.Clear();
            _logLines = 0;
            LogBox.AppendText("（日志过长，已清空早先内容）" + Environment.NewLine);
        }

        LogBox.ScrollToEnd();
    }

    // ==================================================================
    // 其它
    // ==================================================================
    // ==================================================================
    // 自定义标题栏与左侧导航
    // ==================================================================
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // 鼠标已经松开，忽略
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

        // 最大化时换成「还原」图标（Segoe MDL2: E923）
        var glyph = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        MaxButton.Content = glyph;
        MaxButton.ToolTip = WindowState == WindowState.Maximized ? "还原" : "最大化";

        // WindowChrome 最大化会把窗口外扩一圈（露出边框），用等量内边距补回来
        if (Content is System.Windows.Controls.Border shell)
            shell.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageExtract is null || PageAbout is null)
            return;

        var about = (sender as FrameworkElement)?.Tag as string == "about";
        PageExtract.Visibility = about ? Visibility.Collapsed : Visibility.Visible;
        PageAbout.Visibility = about ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenConverter_Click(object sender, RoutedEventArgs e)
    {
        OpenConverter(CurrentExportDir(), AudioTargetFormat.Mp3);
    }

    /// <summary>当前导出目录（按版本隔离时带上版本子目录）。</summary>
    private string CurrentExportDir()
    {
        var dir = OutputDirBox.Text.Trim();
        if (VersionFolderCheck.IsChecked == true && !string.IsNullOrWhiteSpace(dir))
            dir = Path.Combine(dir, CurrentVersionFolderName());
        return dir;
    }

    private void OpenConverter(string sourceDir, AudioTargetFormat format)
    {
        var window = new ConvertWindow
        {
            Owner = this,
            InitialSourceDir = Directory.Exists(sourceDir) ? sourceDir : string.Empty,
            InitialFormat = format
        };

        window.ShowDialog();
    }

    private void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        var dir = OutputDirBox.Text.Trim();

        // 按版本隔离时优先打开对应版本子目录（已经导出过的话）
        if (VersionFolderCheck.IsChecked == true && !string.IsNullOrWhiteSpace(dir))
        {
            var versionDir = Path.Combine(dir, CurrentVersionFolderName());
            if (Directory.Exists(versionDir))
                dir = versionDir;
        }

        if (!Directory.Exists(dir))
        {
            Warn("输出目录还不存在，请先运行一次任务。");
            return;
        }

        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private void Warn(string message) =>
        MessageBox.Show(this, message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // 关窗时顺手取消，避免后台还在下载
        _previewTimer.Stop();
        _cts?.Cancel();
        base.OnClosing(e);
    }
}



