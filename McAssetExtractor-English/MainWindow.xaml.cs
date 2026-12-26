using System.Diagnostics;
using System.IO;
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

    // ---- Cache and debounce used by the precise-filter preview ----
    private readonly DispatcherTimer _previewTimer;
    private bool _previewBusy;
    private AssetIndex? _index;      // Parsed index, shared by the preview and the real run
    private string? _indexPath;

    public MainWindow()
    {
        InitializeComponent();

        // Rounded corners for the borderless window (DWM on Win11, a window region on Win10)
        RoundedWindow.Apply(this);

        // No need to recount on every keystroke: wait 350 ms after typing stops
        _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _previewTimer.Tick += PreviewTimer_Tick;

        InitDefaultPaths();
        RefreshLocalVersions();
        UpdateFilterHint();
        UpdateThreadLabel();
        UpdateVersionFolderPreview();
    }

    // ==================================================================
    // Parallel download slider
    // ==================================================================
    private int ThreadCount => Math.Clamp((int)Math.Round(ThreadSlider.Value), 1, 32);

    private void ThreadSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // The label may not exist yet while the window is still being built
        if (ThreadValueText is not null)
            UpdateThreadLabel();
    }

    private void UpdateThreadLabel()
    {
        ThreadValueText.Text = ThreadCount switch
        {
            <= 1 => "1 (single)",
            <= 8 => $"{ThreadCount} threads",
            _ => $"{ThreadCount} threads (fast)"
        };
    }

    private void OutputDirBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateVersionFolderPreview();
    }

    // ==================================================================
    // Per-version subfolder: output\<version>\sounds\…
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
            VersionFolderPreview.Text = "→ straight into the output folder";
            return;
        }

        var baseDir = OutputDirBox.Text.Trim();
        var folder = CurrentVersionFolderName();
        VersionFolderPreview.Text = string.IsNullOrEmpty(baseDir)
            ? $"→ …\\{folder}\\"
            : $"→ {Path.Combine(baseDir, folder)}\\";
    }

    /// <summary>
    /// Folder name for the current index: an online pick already carries the game version;
    /// for a local index the installed version JSONs are asked, else index-&lt;id&gt;.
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
    // Startup: guess the default paths from Minecraft conventions
    // ==================================================================
    private static string MinecraftDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft");

    private void InitDefaultPaths()
    {
        ObjectsDirBox.Text = Path.Combine(MinecraftDir, "assets", "objects");

        // Default the index to the newest json in "indexes" instead of guessing a version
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

        // Defaults are in place: compute the entry count once
        SchedulePreview();
    }

    // ==================================================================
    // Browse buttons
    // ==================================================================
    private void BrowseObjects_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select the .minecraft\\assets\\objects folder",
            InitialDirectory = ExistingDirOr(ObjectsDirBox.Text, MinecraftDir)
        };

        if (dialog.ShowDialog(this) == true)
            ObjectsDirBox.Text = dialog.FolderName;
    }

    private void BrowseIndex_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select an asset index JSON (.minecraft\\assets\\indexes\\*.json)",
            Filter = "Asset index JSON (*.json)|*.json|All files (*.*)|*.*",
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
            Title = "Select the output folder",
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
    // Version switch: local indexes + online versions (picking one swaps the index file)
    // ==================================================================
    private readonly VersionCatalog _catalog = new(
        Path.Combine(MinecraftDir, "assets", "indexes"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "McAssetExtractor", "indexes"));

    private bool _versionBusy;

    /// <summary>Lists the indexes already present in .minecraft\assets\indexes.</summary>
    private void RefreshLocalVersions()
    {
        VersionCombo.ItemsSource = _catalog.BuildList();
    }

    /// <summary>Pulls the official release list once and merges it with the local indexes.</summary>
    private async void FetchVersions_Click(object sender, RoutedEventArgs e)
    {
        if (_versionBusy || _cts is not null)
            return;

        var button = (System.Windows.Controls.Button)sender;
        _versionBusy = true;
        button.IsEnabled = false;
        StatsText.Text = "Fetching the version list…";

        try
        {
            var remoteCount = await _catalog.LoadRemoteAsync();
            VersionCombo.ItemsSource = _catalog.BuildList();
            VersionCombo.IsDropDownOpen = true;

            StatsText.Text = $"Version list ready: {_catalog.ScanLocal().Count} local indexes, {remoteCount} online releases";
        }
        catch (Exception ex)
        {
            StatsText.Text = "Could not fetch the version list: " + ex.Message;
            Warn("Failed to fetch the online version list:\n" + ex.Message +
                 "\n\n(Local indexes can still be selected.)");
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

        // Refresh the "output → …\<version>\" hint as soon as a version is picked
        UpdateVersionFolderPreview();

        // Keyboard prefix search fires several selections in a row; keep only the last one so we
        // never download in parallel or end up with a stale index path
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

                StatsText.Text = $"Fetching the asset index for {current.VersionId}…";
                var result = await _catalog.EnsureIndexAsync(current);
                IndexFileBox.Text = result.Path;   // triggers the preview refresh
                StatsText.Text = result.Message;
            }
        }
        catch (Exception ex)
        {
            StatsText.Text = "Could not get the index for this version: " + ex.Message;
            Warn($"Unable to get the asset index for {choice.VersionId}:\n{ex.Message}");
        }
        finally
        {
            _versionBusy = false;
        }
    }

    private VersionChoice? _pendingChoice;

    // Official name table (sounds.json subtitles + en_us.json), loaded once on demand
    private SoundNameTable? _soundNames;
    private bool _soundNamesTried;

    /// <summary>Single entry point for display names; falls back to folder labels automatically.</summary>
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

        _soundNames = SoundNameTable.TryLoad(_index, objectsDir, "en_us", MinecraftDir);
        if (_soundNames is not null)
        {
            AppendLog($"Loaded the game's own names: {_soundNames.SubtitleCount} sound subtitles, " +
                      $"{_soundNames.DiscCount} disc titles (from {_soundNames.Source}).",
                      LogLevel.Info, withStamp: false);
        }
    }

    // ==================================================================
    // Precise filter: show how many entries would be extracted while typing
    // ==================================================================
    private void FilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateFilterHint();
        SchedulePreview();
    }

    private void IndexFileBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        // A different index file invalidates the cache
        _index = null;
        _indexPath = null;
        SchedulePreview();
    }

    private void FilterChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // Fires during control construction too, before the later controls exist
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
        if (_cts is not null) // do not refresh the preview while a job is running
            return;

        _previewTimer.Stop();
        _previewTimer.Start();
    }

    private async void PreviewTimer_Tick(object? sender, EventArgs e)
    {
        _previewTimer.Stop();
        await RefreshPreviewAsync();
    }

    /// <summary>Counts entries for the current index + category + search text and fills the list. UI only, no file I/O.</summary>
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

            PreviewText.Text = $"{entries.Count} entries";
            FillResultList(index, entries);
        }
        catch (Exception ex)
        {
            PreviewText.Text = "—";
            ResultCountText.Text = "";
            ResultsList.ItemsSource = null;
            PreviewText.ToolTip = "Failed to read the index: " + ex.Message;
        }
        finally
        {
            _previewBusy = false;
        }
    }

    /// <summary>Only the first <see cref="MaxResultRows"/> rows are shown, so big result sets stay smooth.</summary>
    private const int MaxResultRows = 300;

    private void FillResultList(AssetIndex index, List<AssetEntry> entries)
    {
        var rows = new List<AssetRow>(Math.Min(entries.Count, MaxResultRows));

        foreach (var entry in entries.Take(MaxResultRows))
        {
            var rel = AssetNaming.StripNamespace(entry.LogicalPath);

            // Size comes from the index; leave it blank when unavailable
            var size = index.Objects.TryGetValue(entry.LogicalPath, out var obj) && obj is not null
                ? FormatSize(obj.Size)
                : string.Empty;

            rows.Add(new AssetRow(DescribeName(entry.LogicalPath), rel, size));
        }

        ResultsList.ItemsSource = rows;

        ResultCountText.Text = entries.Count > MaxResultRows
            ? $"{entries.Count} entries · showing first {MaxResultRows} · keep typing to narrow down"
            : $"{entries.Count} entries";
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        <= 0 => string.Empty,
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.##} MB"
    };

    /// <summary>Double-click a row to narrow the search down to that single file.</summary>
    private void ResultsList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_cts is not null)
            return; // do not change the filter while a job is running

        if (ResultsList.SelectedItem is not AssetRow row)
            return;

        FilterBox.Text = row.Path;      // the full relative path is a unique substring
        FilterBox.CaretIndex = FilterBox.Text.Length;
    }

    private sealed record AssetRow(string Name, string Path, string Size);

    /// <summary>The index is parsed only once: preview and real run share the same cache.</summary>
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
    // Start / Cancel
    // ==================================================================
    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
            return; // already running, ignore repeated clicks

        var objectsDir = ObjectsDirBox.Text.Trim();
        var indexPath = IndexFileBox.Text.Trim();
        var outputDir = OutputDirBox.Text.Trim();
        var category = SelectedCategory;
        var pathFilter = FilterBox.Text.Trim();

        if (!Directory.Exists(objectsDir))
        {
            Warn($"The objects folder does not exist:\n{objectsDir}");
            return;
        }

        if (!File.Exists(indexPath))
        {
            Warn($"The asset index file does not exist:\n{indexPath}");
            return;
        }

        if (string.IsNullOrWhiteSpace(outputDir))
        {
            Warn("Please choose an output folder first.");
            return;
        }

        // ---------- 1. Parse the index (reuse the preview's result when possible) ----------
        AssetIndex index;
        try
        {
            index = await GetIndexAsync(indexPath);
        }
        catch (Exception ex)
        {
            Warn("Failed to parse the asset index:\n" + ex.Message);
            return;
        }

        // ---------- 2. Category + search text (matches name and path) ----------
        var entries = AssetFilter.Filter(index, category, pathFilter, out var invalidCount, DescribeName);

        // ---------- 3. Print a summary first, so the filter can be verified ----------
        LogBox.Clear();
        _logLines = 0;

        // Per-version isolation: append the game version as a subfolder of the chosen output folder
        var exportDir = outputDir;
        if (VersionFolderCheck.IsChecked == true)
        {
            var versionFolder = CurrentVersionFolderName();
            exportDir = Path.Combine(outputDir, versionFolder);
            AppendLog($"Per-version folder: writing to {exportDir}");
        }

        AppendLog($"Index id = {index.Id ?? "(not specified)"}, {index.Objects.Count} objects in total.");
        AppendLog($"Category: {AssetFilter.Describe(category)}" +
                  (pathFilter.Length > 0 ? $"; search: {pathFilter}" : "") +
                  $" → {entries.Count} entries" +
                  (invalidCount > 0 ? $" ({invalidCount} entries with a bad hash were skipped)" : "") + ".");

        foreach (var entry in entries.Take(20))
            AppendLog("    " + DescribeName(entry.LogicalPath) + "  "
                      + AssetNaming.StripNamespace(entry.LogicalPath), LogLevel.Info, withStamp: false);

        if (entries.Count > 20)
            AppendLog($"    …(first 20 shown, {entries.Count} in total)", LogLevel.Info, withStamp: false);

        if (entries.Count == 0)
        {
            AppendLog("Nothing to extract. Check the category or the path filter.", LogLevel.Warn);
            StatsText.Text = "No matching entries";
            return;
        }

        // ---------- 4. Run ----------
        _cts = new CancellationTokenSource();
        SetRunningState(true);
        StatsText.Text = "Working…";

        // Progress<T> posts callbacks back to the UI thread, so OnProgress may touch controls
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

            var summary = $"copied {stats.LocalCopies} / downloaded {stats.Downloaded} / " +
                          $"skipped {stats.Skipped} / failed {stats.Failed}";

            AppendLog($"Done: {summary} ({stats.Total} entries).", LogLevel.Success);
            StatsText.Text = "Finished — " + summary;

            // ---------- 5. Ask whether the audio should be converted as well ----------
            var oggCount = entries.Count(e =>
                e.LogicalPath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase));
            if (oggCount > 0 && stats.LocalCopies + stats.Downloaded > 0)
            {
                var answer = MessageBox.Show(this,
                    $"This job exported {oggCount} .ogg audio files.\n\nConvert them to MP3 now?" +
                    " (Conversion needs ffmpeg; the converter window can download it, ~21 MB.)",
                    "Convert audio", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (answer == MessageBoxResult.Yes)
                    OpenConverter(exportDir, AudioTargetFormat.Mp3);
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog("Cancelled. Files already written stay in the output folder.", LogLevel.Warn);
            StatsText.Text = "Cancelled";
        }
        catch (Exception ex)
        {
            AppendLog("Job aborted: " + ex.Message, LogLevel.Error);
            StatsText.Text = "Aborted: " + ex.Message;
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

        AppendLog("Cancelling (stops after the current file)…", LogLevel.Warn);
        CancelButton.IsEnabled = false; // no double clicks; the token does the actual stopping
        _cts.Cancel();
    }

    /// <summary>ComboBox order maps one-to-one onto the AssetCategory enum order.</summary>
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
        KeepTreeCheck.IsEnabled = !running;
        VerifyCheck.IsEnabled = !running;
        OverwriteCheck.IsEnabled = !running;
        ThreadSlider.IsEnabled = !running;
        VersionFolderCheck.IsEnabled = !running;

        if (running)
        {
            Progress.Maximum = 1;
            Progress.Value = 0;
            ProgressText.Text = "0 / 0";
        }
    }

    // ==================================================================
    // Progress callback (already marshalled to the UI thread by Progress<T>)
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
            LogBox.AppendText("(log too long, earlier lines were cleared)" + Environment.NewLine);
        }

        LogBox.ScrollToEnd();
    }

    // ==================================================================
    // Misc
    // ==================================================================
    private void OpenConverter_Click(object sender, RoutedEventArgs e)
    {
        OpenConverter(CurrentExportDir(), AudioTargetFormat.Mp3);
    }

    /// <summary>Current export folder (includes the per-version sub-folder when isolation is on).</summary>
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

        // With per-version isolation, open that version's folder when it already exists
        if (VersionFolderCheck.IsChecked == true && !string.IsNullOrWhiteSpace(dir))
        {
            var versionDir = Path.Combine(dir, CurrentVersionFolderName());
            if (Directory.Exists(versionDir))
                dir = versionDir;
        }

        if (!Directory.Exists(dir))
        {
            Warn("The output folder does not exist yet. Run a job first.");
            return;
        }

        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private void Warn(string message) =>
        MessageBox.Show(this, message, "Notice", MessageBoxButton.OK, MessageBoxImage.Warning);

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Cancel on close so nothing keeps downloading in the background
        _previewTimer.Stop();
        _cts?.Cancel();
        base.OnClosing(e);
    }

    // ==================================================================
    // Custom title bar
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

        MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        MaxButton.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize";

        if (Content is System.Windows.Controls.Border shell)
            shell.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    }

    // Left nav: switch between the extract page and the about page
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageExtract is null || PageAbout is null)
            return;

        var about = (sender as FrameworkElement)?.Tag as string == "about";
        PageExtract.Visibility = about ? Visibility.Collapsed : Visibility.Visible;
        PageAbout.Visibility = about ? Visibility.Visible : Visibility.Collapsed;
    }}



