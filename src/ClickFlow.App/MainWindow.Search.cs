using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClickFlow.App.Native;
using ClickFlow.App.Views;
using ClickFlow.Core.Models;
using ClickFlow.Core.Search;
using ClickFlow.Core.Utilities;
using Microsoft.Win32;

namespace ClickFlow.App;

public partial class MainWindow
{
    private SearchIndexer? _searchIndexer;
    private SearchIndexStore? _searchStore;
    private readonly List<FileSystemWatcher> _searchWatchers = new();
    private readonly ObservableCollection<SearchFolderItem> _searchFolderItems = new();
    private DispatcherTimer? _searchInputTimer;
    private DispatcherTimer? _searchWatchTimer;
    private CancellationTokenSource? _searchCts;
    private SearchSnapshot _searchSnapshot = SearchSnapshot.Empty;
    private bool _searchInitialized;
    private bool _searchRefreshing;
    private bool _searchRefreshQueued;
    private bool _searchRebuildQueued;
    private int _searchRunId;
    private int _searchQueryVersion;
    private int _searchLastFilesFound = -1;

    // ===================== Lifecycle =====================

    private void InitSearch()
    {
        if (_searchInitialized) return;
        _searchInitialized = true;
        try
        {
            InitDefaultSearchFolders();
            _searchFolderItems.Clear();
            foreach (string folder in _settings.SearchFolders)
                _searchFolderItems.Add(CreateFolderItem(folder));
            SearchFolderList.ItemsSource = _searchFolderItems;
            UpdateSearchFolderEmptyState();

            _searchInputTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _searchInputTimer.Tick += (_, _) =>
            {
                _searchInputTimer!.Stop();
                ExecuteSearch();
            };

            _searchWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
            _searchWatchTimer.Tick += (_, _) =>
            {
                _searchWatchTimer!.Stop();
                _ = RefreshSearchAsync(rebuild: false);
            };

            _searchCts = new CancellationTokenSource();
            _searchStore = new SearchIndexStore(AppPaths.SearchIndexDirectory);
            _searchIndexer = new SearchIndexer(_searchStore, () => _settings.SearchFolders, LegacyOfficeExtractor.ExtractInChildProcess);
            _searchSnapshot = _searchIndexer.CurrentSnapshot;

            ApplySearchSnapshotUi();
            UpdateSearchEmptyState();
            RebuildSearchWatchers();
            _ = RefreshSearchAsync(rebuild: false);
        }
        catch (Exception ex)
        {
            AppLog.Error("InitSearch", ex);
            SetSearchIndexPill("索引不可用", "#F59E0B", "#B45309");
            SearchIndexDetailText.Text = "初始化全文索引失败：" + ex.Message;
        }
    }

    private void DisposeSearch()
    {
        try { _searchInputTimer?.Stop(); _searchWatchTimer?.Stop(); } catch { }
        DisposeSearchWatchers();
        try { _searchCts?.Cancel(); } catch { }
        try { _searchCts?.Dispose(); } catch { }
        _searchCts = null;
    }

    private void InitDefaultSearchFolders()
    {
        if (_settings.SearchFoldersInitialized) return;
        _settings.SearchFoldersInitialized = true;
        _settings.SearchFolders ??= new List<string>();

        var candidates = new List<string>();
        TryCollectDefaultFolder(candidates, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        TryCollectDefaultFolder(candidates, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        try
        {
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            TryCollectDefaultFolder(candidates, downloads);
        }
        catch
        {
            // 忽略
        }

        foreach (string folder in candidates)
            _settings.AddSearchFolder(folder);
        SaveSettingsQuietly();
    }

    private static void TryCollectDefaultFolder(List<string> list, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return;
        try
        {
            if (!Directory.Exists(folder)) return;
            string? normalized = AppSettings.NormalizeFolderPath(folder);
            if (normalized != null && !list.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                list.Add(normalized);
        }
        catch
        {
            // 忽略
        }
    }

    private static SearchFolderItem CreateFolderItem(string path)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(name)) name = path;
        return new SearchFolderItem { Path = path, DisplayName = name };
    }

    // ===================== Watchers =====================

    private void RebuildSearchWatchers()
    {
        DisposeSearchWatchers();
        foreach (string folder in _settings.SearchFolders)
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 32 * 1024
                };
                watcher.Created += OnSearchFolderChanged;
                watcher.Changed += OnSearchFolderChanged;
                watcher.Deleted += OnSearchFolderChanged;
                watcher.Renamed += OnSearchFolderChanged;
                watcher.Error += (_, _) => OnUi(ScheduleSearchRefresh);
                watcher.EnableRaisingEvents = true;
                _searchWatchers.Add(watcher);
            }
            catch (Exception ex)
            {
                AppLog.Error("RebuildSearchWatchers", ex);
            }
        }
    }

    private void DisposeSearchWatchers()
    {
        foreach (var watcher in _searchWatchers)
        {
            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            catch
            {
                // 忽略
            }
        }
        _searchWatchers.Clear();
    }

    private void OnSearchFolderChanged(object sender, FileSystemEventArgs e) => OnUi(ScheduleSearchRefresh);

    private void ScheduleSearchRefresh()
    {
        if (!_searchInitialized || _isClosing) return;
        _searchWatchTimer?.Stop();
        _searchWatchTimer?.Start();
    }

    // ===================== Index refresh =====================

    private async Task RefreshSearchAsync(bool rebuild)
    {
        if (_searchIndexer == null || _searchCts == null) return;
        if (_searchRefreshing)
        {
            _searchRefreshQueued = true;
            if (rebuild) _searchRebuildQueued = true;
            return;
        }

        _searchRefreshing = true;
        UpdateSearchIndexPillBusy();
        try
        {
            bool runRebuild = rebuild;
            do
            {
                _searchRefreshQueued = false;
                bool useRebuild = runRebuild || _searchRebuildQueued;
                runRebuild = false;
                _searchRebuildQueued = false;

                int runId = ++_searchRunId;
                var token = _searchCts.Token;
                int lastFilesFound = -1;
                var snapshot = await _searchIndexer.RefreshAsync(
                    useRebuild,
                    p =>
                    {
                        // 在后台线程直接记下最新扫描数量，避免结束时进度回调被丢弃导致状态栏停在「索引尚未建立」
                        lastFilesFound = p.FilesFound;
                        OnUi(() =>
                        {
                            if (runId == _searchRunId) OnSearchProgress(p);
                        });
                    },
                    token);

                if (_isClosing) return;
                _searchRunId++; // 使尚未执行的进度回调失效
                if (lastFilesFound >= 0) _searchLastFilesFound = lastFilesFound;
                _searchSnapshot = snapshot;
                ApplySearchSnapshotUi();
                UpdateSearchEmptyState();
                if (!string.IsNullOrWhiteSpace(SearchBox.Text)) ExecuteSearch();
                if (_ragInitialized && !_isClosing) _ = RefreshRagIndexAsync();
            } while (_searchRefreshQueued && !_isClosing);
        }
        catch (OperationCanceledException)
        {
            // 程序退出或重建期间被取消
        }
        catch (Exception ex)
        {
            AppLog.Error("RefreshSearchAsync", ex);
            if (!_isClosing)
            {
                SetSearchIndexPill("索引异常", "#F59E0B", "#B45309");
                SearchIndexDetailText.Text = "索引刷新失败：" + ex.Message;
            }
        }
        finally
        {
            _searchRefreshing = false;
        }
    }

    private void OnSearchProgress(SearchIndexProgress progress)
    {
        if (_isClosing) return;
        _searchLastFilesFound = progress.FilesFound;
        SetSearchIndexPill("正在更新索引", "#3B5BFF", "#2943E0");
        if (progress.Scanning && progress.FilesFound == 0 && progress.ToExtract == 0)
        {
            SearchIndexDetailText.Text = "正在扫描文件夹…";
        }
        else if (progress.ToExtract > 0)
        {
            string name = progress.CurrentFile != null ? Path.GetFileName(progress.CurrentFile) : "";
            SearchIndexDetailText.Text = progress.Extracted == 0
                ? $"准备解析 {progress.ToExtract:N0} 个文档（共扫描到 {progress.FilesFound:N0} 个文件）"
                : $"正在解析 {progress.Extracted:N0}/{progress.ToExtract:N0}：{Shorten(name, 24)}";
        }
        else
        {
            SearchIndexDetailText.Text = $"扫描完成，共 {progress.FilesFound:N0} 个文件，无需解析新文档";
        }

        if (string.IsNullOrWhiteSpace(SearchBox.Text)) UpdateSearchEmptyState();
    }

    private void UpdateSearchIndexPillBusy()
    {
        SetSearchIndexPill("正在更新索引", "#3B5BFF", "#2943E0");
        SearchIndexDetailText.Text = "准备更新索引…";
        UpdateSearchEmptyState();
    }

    private void ApplySearchSnapshotUi()
    {
        if (SearchStatIndexed == null) return;
        var snapshot = _searchSnapshot;
        SearchStatIndexed.Text = snapshot.Documents.Count.ToString("N0");
        SearchStatNoText.Text = snapshot.NoTextCount.ToString("N0");
        SearchStatFailed.Text = snapshot.FailedCount.ToString("N0");

        if (_settings.SearchFolders.Count == 0)
            SetSearchIndexPill("未设置搜索范围", "#94A3B8", "#64748B");
        else if (snapshot.Documents.Count > 0)
            SetSearchIndexPill($"索引就绪 · {snapshot.Documents.Count:N0} 个文档", "#10B981", "#047857");
        else if (snapshot.NoTextCount + snapshot.FailedCount > 0)
            SetSearchIndexPill("索引就绪 · 暂无可搜文档", "#F59E0B", "#B45309");
        else
            SetSearchIndexPill("索引为空", "#94A3B8", "#64748B");

        if (_searchLastFilesFound >= 0)
        {
            string detail = $"上次更新 {DateTime.Now:HH:mm:ss} · 扫描 {_searchLastFilesFound:N0} 个文件";
            if (snapshot.FailedCount > 0) detail += $" · {snapshot.FailedCount:N0} 个无法解析";
            if (snapshot.NoTextCount > 0) detail += $" · {snapshot.NoTextCount:N0} 个无文字";
            SearchIndexDetailText.Text = detail;
        }
        else
        {
            SearchIndexDetailText.Text = "索引尚未建立";
        }
    }

    private void SetSearchIndexPill(string text, string dotHex, string textHex)
    {
        SearchIndexPillText.Text = text;
        SearchIndexDot.Fill = Freeze(dotHex);
        SearchIndexPillText.Foreground = Freeze(textHex);
    }

    // ===================== Folder management =====================

    private void SearchAddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.SearchFolders.Count >= AppSettings.MaxSearchFolders)
        {
            ShowToast($"最多添加 {AppSettings.MaxSearchFolders} 个搜索文件夹", ToastKind.Warning);
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "选择要加入搜索范围的文件夹",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;

        string? normalized = AppSettings.NormalizeFolderPath(dialog.FolderName);
        if (normalized == null) return;
        if (!Directory.Exists(normalized))
        {
            ShowToast("所选文件夹不存在", ToastKind.Warning);
            return;
        }
        if (!_settings.AddSearchFolder(normalized))
        {
            ShowToast("该文件夹已在搜索范围内", ToastKind.Info);
            return;
        }

        SaveSettingsQuietly();
        _searchFolderItems.Add(CreateFolderItem(normalized));
        UpdateSearchFolderEmptyState();
        RebuildSearchWatchers();
        ShowToast($"已添加搜索范围：{CreateFolderItem(normalized).DisplayName}", ToastKind.Success);
        _ = RefreshSearchAsync(rebuild: false);
    }

    private void SearchRemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string path }) return;
        if (!_settings.RemoveSearchFolder(path)) return;

        SaveSettingsQuietly();
        var item = _searchFolderItems.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
        if (item != null) _searchFolderItems.Remove(item);
        UpdateSearchFolderEmptyState();
        RebuildSearchWatchers();
        ApplySearchSnapshotUi();
        UpdateSearchEmptyState();
        ShowToast("已移除搜索范围，正在清理索引", ToastKind.Info);
        _ = RefreshSearchAsync(rebuild: false);
    }

    private void UpdateSearchFolderEmptyState()
    {
        SearchFolderEmpty.Visibility = _searchFolderItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchFolderList.Visibility = _searchFolderItems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SearchRefresh_Click(object sender, RoutedEventArgs e)
    {
        _ = RefreshSearchAsync(rebuild: false);
    }

    private async void SearchRebuild_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.SearchFolders.Count == 0)
        {
            ShowToast("请先添加搜索文件夹", ToastKind.Info);
            return;
        }
        bool confirmed = MessageDialog.Show(this, "全量重建索引",
            $"将清空现有索引并重新解析 {_settings.SearchFolders.Count} 个文件夹内的全部文档。重建期间搜索结果可能不完整，确定继续吗？",
            "开始重建", "取消");
        if (!confirmed) return;

        ShowToast("开始全量重建索引…", ToastKind.Info);
        await RefreshSearchAsync(rebuild: true);
    }

    // ===================== Search box =====================

    private void OnSearchPageShown()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_isClosing || SearchBox == null) return;
            SearchBox.Focus();
            SearchBox.CaretIndex = SearchBox.Text.Length;
        }), DispatcherPriority.Input);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchPlaceholder == null) return;
        bool hasText = SearchBox.Text.Length > 0;
        SearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        SearchClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;

        _searchInputTimer?.Stop();
        if (string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            _searchQueryVersion++;
            ResetSearchResultsToIdle();
            return;
        }
        _searchInputTimer?.Start();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (SearchBox.Text.Length > 0)
            {
                SearchBox.Text = "";
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Enter)
        {
            _searchInputTimer?.Stop();
            ExecuteSearch();
            e.Handled = true;
        }
    }

    private void SearchClear_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
    }

    private async void ExecuteSearch()
    {
        if (!_searchInitialized || _isClosing) return;
        string query = SearchBox.Text;
        int version = ++_searchQueryVersion;
        if (string.IsNullOrWhiteSpace(query))
        {
            ResetSearchResultsToIdle();
            return;
        }

        var snapshot = _searchSnapshot;
        var sw = Stopwatch.StartNew();
        SearchOutcome outcome;
        try
        {
            outcome = await Task.Run(() => SearchEngine.Search(snapshot, query));
        }
        catch (Exception ex)
        {
            AppLog.Error("ExecuteSearch", ex);
            return;
        }
        if (version != _searchQueryVersion || _isClosing) return;
        sw.Stop();

        var rows = outcome.Hits.Select(SearchResultRowFactory.Create).ToList();
        if (rows.Count == 0)
        {
            SearchResultList.ItemsSource = null;
            SearchSummaryText.Text = $"未找到匹配「{Shorten(query.Trim(), 28)}」的文档";
            SearchSortHint.Text = $"用时 {sw.ElapsedMilliseconds} ms";
            ShowSearchEmpty(
                "没有找到匹配的文档",
                $"已索引的 {_searchSnapshot.Documents.Count:N0} 个文档中没有同时包含「{Shorten(string.Join(" ", outcome.Terms), 36)}」全部关键词的内容",
                "试试更短的关键词、去掉引号短语，或确认目标文件夹已加入右侧搜索范围",
                "IconSearch", "#F1F5F9", "#64748B");
            return;
        }

        SearchResultList.ItemsSource = rows;
        SearchEmptyState.Visibility = Visibility.Collapsed;
        SearchSortHint.Text = outcome.Terms.Count > 1 ? "多关键词同时命中 · 按命中次数排序" : "按命中次数排序";
        SearchSummaryText.Text = outcome.Truncated
            ? $"共匹配 {outcome.TotalMatched:N0} 个文档，显示前 {rows.Count:N0} 个 · 用时 {sw.ElapsedMilliseconds} ms"
            : $"找到 {outcome.TotalMatched:N0} 个文档 · 用时 {sw.ElapsedMilliseconds} ms";
    }

    private void ResetSearchResultsToIdle()
    {
        if (SearchResultList == null) return;
        SearchResultList.ItemsSource = null;
        SearchSummaryText.Text = "输入关键词开始搜索";
        SearchSortHint.Text = "";
        SearchEmptyState.Visibility = Visibility.Visible;
        UpdateSearchEmptyState();
    }

    private void UpdateSearchEmptyState()
    {
        if (SearchEmptyState == null) return;
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            // 有查询词但还没有出结果（防抖/搜索中）
            if (SearchResultList.ItemsSource == null && SearchEmptyTitle.Text != "没有找到匹配的文档")
            {
                ShowSearchEmpty("正在搜索…",
                    _searchSnapshot.Documents.Count > 0 ? $"正在已索引的 {_searchSnapshot.Documents.Count:N0} 个文档中查找" : "索引中暂时没有可搜索的文档",
                    "", "IconSearch", "#EEF2FF", "#3B5BFF");
            }
            return;
        }

        if (_settings.SearchFolders.Count == 0)
        {
            ShowSearchEmpty("还没有搜索范围",
                "点击右侧「添加文件夹…」选择要搜索的目录，支持 PDF、Word、Excel、PPT、Markdown 与纯文本",
                "索引只保存在本机，文档内容不会上传",
                "IconFolder", "#EEF2FF", "#3B5BFF");
        }
        else if (_searchSnapshot.Documents.Count == 0)
        {
            if (_searchRefreshing)
                ShowSearchEmpty("正在建立索引…",
                    "首次索引需要解析文件夹内的文档，文档较多时请稍等片刻",
                    "解析过程中就可以开始输入关键词搜索已完成的文档",
                    "IconSearch", "#EEF2FF", "#3B5BFF");
            else if (_searchSnapshot.NoTextCount + _searchSnapshot.FailedCount > 0)
                ShowSearchEmpty("暂无可搜索的文档",
                    $"扫描到 {_searchSnapshot.NoTextCount + _searchSnapshot.FailedCount:N0} 个文件，但没有提取到可检索的文字",
                    "扫描件 PDF 等无文字层的文件记为「无文字」，可在右侧查看数量",
                    "IconInfo", "#FFF7ED", "#C2620A");
            else
                ShowSearchEmpty("索引中还没有文档",
                    "请确认搜索范围内有受支持的文档，或点击右侧「刷新索引」/「全量重建」",
                    "支持 PDF、Word、Excel、PPT、Markdown、txt / log / csv",
                    "IconSearch", "#EEF2FF", "#3B5BFF");
        }
        else
        {
            ShowSearchEmpty("输入关键词开始搜索",
                $"已索引 {_searchSnapshot.Documents.Count:N0} 个文档，支持多关键词（空格分隔，同时命中）与引号短语",
                "例如：项目 验收 · 或 \"季度 计划\" · 文件名命中的文档也会列出",
                "IconSearch", "#EEF2FF", "#3B5BFF");
        }
    }

    private void ShowSearchEmpty(string title, string desc, string desc2, string iconKey, string badgeHex, string iconHex)
    {
        SearchEmptyTitle.Text = title;
        SearchEmptyDesc.Text = desc;
        SearchEmptyDesc2.Text = desc2;
        SearchEmptyDesc2.Visibility = string.IsNullOrEmpty(desc2) ? Visibility.Collapsed : Visibility.Visible;
        SearchEmptyBadge.Background = Freeze(badgeHex);
        SearchEmptyIcon.Fill = Freeze(iconHex);
        SearchEmptyIcon.Data = (Geometry)FindResource(iconKey);
        SearchEmptyState.Visibility = Visibility.Visible;
    }

    // ===================== Result actions =====================

    private void SearchOpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SearchResultRow row }) OpenSearchFile(row.Path);
    }

    private void SearchRevealFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SearchResultRow row }) RevealSearchFile(row.Path);
    }

    private void SearchResultList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SearchResultList.SelectedItem is SearchResultRow row) OpenSearchFile(row.Path);
    }

    private void OpenSearchFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                ShowToast("文件已不存在，正在刷新索引", ToastKind.Warning);
                _ = RefreshSearchAsync(rebuild: false);
                return;
            }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("OpenSearchFile", ex);
            ShowToast("无法打开文件：" + ex.Message, ToastKind.Warning);
        }
    }

    private void RevealSearchFile(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                ShowToast("文件已不存在，正在刷新索引", ToastKind.Warning);
                _ = RefreshSearchAsync(rebuild: false);
                return;
            }
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("RevealSearchFile", ex);
            ShowToast("无法定位文件：" + ex.Message, ToastKind.Warning);
        }
    }

    private static string Shorten(string text, int maxChars)
    {
        string single = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length > maxChars ? single[..(maxChars - 1)] + "…" : single;
    }
}
