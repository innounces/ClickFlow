using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClickFlow.App.Native;
using ClickFlow.App.Views;
using ClickFlow.Core.Models;
using ClickFlow.Core.Rag;
using ClickFlow.Core.Search;
using ClickFlow.Core.Utilities;

namespace ClickFlow.App;

/// <summary>知识库问答（RAG）页面：检索本地索引、调用模型流式生成带引用的回答并展示出处。</summary>
public partial class MainWindow
{
    private readonly RagApiClient _ragApi = new();
    private readonly RagService _ragService = new();
    private readonly ObservableCollection<RagSourceItem> _ragSources = new();
    private readonly object _ragStreamLock = new();

    private RagIndex _ragIndex = RagIndex.Empty;
    private RagVectorIndex? _ragVectors;
    private CancellationTokenSource? _ragLifetimeCts;
    private CancellationTokenSource? _ragIndexCts;
    private CancellationTokenSource? _ragBuildCts;
    private CancellationTokenSource? _ragAskCts;

    private bool _ragInitialized;
    private bool _ragIndexBuilding;
    private bool _ragIndexReloadQueued;
    private bool _ragBuildRunning;
    private bool _ragAskRunning;
    private bool _ragStreamingUi;
    private bool _ragVectorError;
    private string? _ragVectorErrorText;
    private bool _ragEmptyIsWelcome;
    private bool _ragLastQuestionShown;
    private string? _ragSourceSignature;
    private int _ragBuildRunId;
    private int _ragAskGeneration;
    private string _ragStreamText = "";

    // ===================== Lifecycle =====================

    private void InitRag()
    {
        if (_ragInitialized) return;
        _ragInitialized = true;
        try
        {
            _ragLifetimeCts = new CancellationTokenSource();
            RagSourceList.ItemsSource = _ragSources;
            ResetRagView();
            UpdateRagSettingsUi();
            UpdateRagKbUi();
            _ = RefreshRagIndexAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("InitRag", ex);
            SetRagStatus("知识库初始化失败", "#F59E0B", "#B45309");
        }
    }

    private void DisposeRag()
    {
        try { _ragAskCts?.Cancel(); } catch { }
        try { _ragBuildCts?.Cancel(); } catch { }
        try { _ragIndexCts?.Cancel(); } catch { }
        try { _ragLifetimeCts?.Cancel(); } catch { }
    }

    private void OnRagPageShown()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_isClosing || RagQuestionBox == null) return;
            UpdateRagSettingsUi();
            UpdateRagKbUi();
            if (!RagQuestionBox.IsKeyboardFocused) RagQuestionBox.Focus();
        }), DispatcherPriority.Input);
    }

    // ===================== Index building =====================

    /// <summary>全文索引快照更新后，在后台重新切分资料片段并加载向量缓存（不访问网络，除非设置了自动构建）。</summary>
    private async Task RefreshRagIndexAsync()
    {
        if (!_ragInitialized || _isClosing) return;
        if (_ragIndexBuilding)
        {
            _ragIndexReloadQueued = true;
            return;
        }

        _ragIndexBuilding = true;
        try
        {
            do
            {
                _ragIndexReloadQueued = false;
                var snapshot = _searchSnapshot;
                string signature = RagSnapshotSignature(snapshot);
                if (signature == _ragSourceSignature)
                {
                    if (!_ragAskRunning) UpdateRagEmptyForState();
                    break; // 已索引的文档没有变化，沿用现有知识库索引
                }
                var store = _searchStore;
                _ragIndexCts?.Dispose();
                _ragIndexCts = CancellationTokenSource.CreateLinkedTokenSource(_ragLifetimeCts?.Token ?? CancellationToken.None);
                var token = _ragIndexCts.Token;

                if (!_isClosing)
                {
                    if (!_ragAskRunning) SetRagStatus("正在构建知识库索引…", "#3B5BFF", "#2943E0");
                    UpdateRagEmptyForState();
                }

                RagIndex index;
                try
                {
                    index = await Task.Run(() => RagIndex.Build(snapshot, doc =>
                    {
                        token.ThrowIfCancellationRequested();
                        return store?.ReadSections(doc.Entry.ContentFile);
                    }, token), token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (_isClosing) return;

                var vectors = await LoadRagVectorsForAsync(index, _settings.Rag.Clone(), token);
                if (_isClosing) return;

                _ragIndex = index;
                _ragVectors = vectors;
                _ragSourceSignature = signature;
                try { _ragBuildCts?.Cancel(); } catch { }
                _ragBuildRunId++;
                _ragBuildRunning = false;
                _ragService.SetIndex(index, vectors);
                UpdateRagKbUi();
                UpdateRagEmptyForState();
            } while (_ragIndexReloadQueued && !_isClosing);
        }
        catch (Exception ex)
        {
            AppLog.Error("RefreshRagIndexAsync", ex);
            if (!_isClosing)
            {
                SetRagStatus("知识库索引异常", "#F59E0B", "#B45309");
                ShowToast("知识库索引构建失败：" + ex.Message, ToastKind.Warning);
            }
        }
        finally
        {
            _ragIndexBuilding = false;
            if (!_isClosing)
            {
                UpdateRagKbUi();
                UpdateRagEmptyForState();
            }
        }
    }

    /// <summary>已索引文档集合的轻量指纹：文档路径 / 大小 / 修改时间 / 总字数变化时重建知识库片段索引。</summary>
    private static string RagSnapshotSignature(SearchSnapshot snapshot)
    {
        unchecked
        {
            long hash = 17;
            long totalChars = 0;
            int count = 0;
            foreach (var doc in snapshot.Documents)
            {
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(doc.Entry.Path);
                hash = hash * 31 + doc.Entry.Size;
                hash = hash * 31 + doc.Entry.LastWriteUtcTicks;
                totalChars += doc.Text.Length;
                count++;
            }
            return $"{count}:{totalChars}:{hash}";
        }
    }

    private static async Task<RagVectorIndex?> LoadRagVectorsForAsync(RagIndex index, RagSettings rag, CancellationToken token)
    {
        if (index.IsEmpty || !rag.HasEmbeddingModel) return null;
        string dataDir = AppPaths.RagDataDirectory;
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var vectors = new RagVectorIndex(dataDir, rag.ApiBaseUrl, rag.EmbeddingModel);
            vectors.SetChunks(index.Chunks);
            return vectors;
        }, token).ConfigureAwait(false);
    }

    private async Task ReloadRagVectorsAsync()
    {
        if (!_ragInitialized) return;
        var index = _ragIndex;
        var rag = _settings.Rag.Clone();
        var token = _ragLifetimeCts?.Token ?? CancellationToken.None;
        RagVectorIndex? vectors = null;
        try
        {
            vectors = await LoadRagVectorsForAsync(index, rag, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            AppLog.Error("ReloadRagVectorsAsync", ex);
        }
        if (_isClosing || !_ragInitialized) return;
        _ragVectors = vectors;
        _ragService.SetIndex(index, vectors);
        UpdateRagKbUi();
    }

    // ===================== Vector index build =====================

    private void RagVectorBuild_Click(object sender, RoutedEventArgs e)
    {
        _ = BuildRagVectorsAsync();
    }

    private async Task BuildRagVectorsAsync()
    {
        if (_ragBuildRunning)
        {
            ShowToast("向量索引正在构建中，请稍候", ToastKind.Info);
            return;
        }
        var settings = _settings.Rag.Clone();
        if (!settings.HasEmbeddingModel)
        {
            ShowToast("请先在「模型设置」中填写向量模型", ToastKind.Info);
            return;
        }
        var vectors = _ragVectors;
        if (vectors == null || _ragIndex.IsEmpty)
        {
            ShowToast("知识库中还没有可向量化的资料片段", ToastKind.Info);
            return;
        }
        if (vectors.MissingChunks == 0)
        {
            ShowToast("向量索引已是最新", ToastKind.Info);
            return;
        }

        _ragBuildRunning = true;
        _ragVectorError = false;
        _ragVectorErrorText = null;
        int runId = ++_ragBuildRunId;
        _ragBuildCts?.Dispose();
        _ragBuildCts = CancellationTokenSource.CreateLinkedTokenSource(_ragLifetimeCts?.Token ?? CancellationToken.None);
        var token = _ragBuildCts.Token;
        int total = vectors.MissingChunks;
        UpdateRagVectorProgressUi(0, total, building: true);

        try
        {
            var progress = new Progress<RagBuildProgress>(p =>
            {
                if (!_ragBuildRunning || runId != _ragBuildRunId || _isClosing) return;
                UpdateRagVectorProgressUi(p.Done, p.Total, building: true);
            });
            await Task.Run(() => vectors.BuildMissingAsync(
                (inputs, ct) => _ragApi.EmbedAsync(settings, inputs, ct),
                progress, RagVectorIndex.DefaultBatchSize, token), token).ConfigureAwait(true);

            if (_isClosing || runId != _ragBuildRunId) return;
            ShowToast($"语义向量索引就绪 · 已向量化 {vectors.VectorizedChunks:N0}/{vectors.TotalChunks:N0} 个片段", ToastKind.Success);
        }
        catch (OperationCanceledException)
        {
            // 退出或被新的模型设置打断
        }
        catch (Exception ex)
        {
            if (_isClosing || runId != _ragBuildRunId) return;
            AppLog.Error("BuildRagVectorsAsync", ex);
            _ragVectorError = true;
            _ragVectorErrorText = ex.Message;
            ShowToast("向量索引构建失败：" + ex.Message, ToastKind.Warning);
        }
        finally
        {
            if (runId == _ragBuildRunId)
            {
                _ragBuildRunning = false;
                if (!_isClosing)
                {
                    RagVectorProgress.Visibility = Visibility.Collapsed;
                    UpdateRagKbUi();
                }
            }
        }
    }

    // ===================== Status UI =====================

    private void SetRagStatus(string text, string dotHex, string textHex)
    {
        if (RagStatusText == null) return;
        RagStatusText.Text = text;
        RagStatusDot.Fill = Freeze(dotHex);
        RagStatusText.Foreground = Freeze(textHex);
    }

    private void SetRagModelBadge(string text, string backgroundHex, string foregroundHex)
    {
        RagModelBadgeText.Text = text;
        RagModelBadge.Background = Freeze(backgroundHex);
        RagModelBadgeText.Foreground = Freeze(foregroundHex);
    }

    private void UpdateRagKbUi()
    {
        if (RagKbDocsText == null) return;
        var rag = _settings.Rag;
        var index = _ragIndex;
        var vectors = _ragVectors;

        RagKbDocsText.Text = index.DocumentCount.ToString("N0");
        RagKbChunksText.Text = index.ChunkCount.ToString("N0");

        if (_ragIndexBuilding)
            SetRagStatus("正在构建知识库索引…", "#3B5BFF", "#2943E0");
        else if (index.IsEmpty)
            SetRagStatus("知识库为空", "#94A3B8", "#64748B");
        else
            SetRagStatus($"知识库就绪 · {index.DocumentCount:N0} 篇 / {index.ChunkCount:N0} 片段", "#10B981", "#047857");

        bool vectorActive = rag.HasEmbeddingModel && vectors != null && vectors.VectorizedChunks > 0;
        if (vectorActive)
        {
            RagModeText.Text = "混合检索 · 关键词 + 语义";
            RagModeBadge.Background = Freeze("#F1ECFF");
            RagModeText.Foreground = Freeze("#5B21B6");
        }
        else
        {
            RagModeText.Text = "关键词检索 BM25";
            RagModeBadge.Background = Freeze("#EEF2FF");
            RagModeText.Foreground = Freeze("#3454F5");
        }

        if (_ragIndexBuilding)
            RagKbDetailText.Text = "正在基于全文索引切分资料片段，稍等片刻即可提问…";
        else if (index.IsEmpty)
            RagKbDetailText.Text = "还没有可用的资料片段。请到「全文搜索」添加资料文件夹并等待索引完成，这里会自动同步。";
        else
        {
            string detail = $"由全文索引切分而来，共 {index.TotalChars:N0} 字";
            int skipped = _searchSnapshot.NoTextCount + _searchSnapshot.FailedCount;
            if (skipped > 0) detail += $"；另有 {skipped:N0} 个文件未提取到文字";
            RagKbDetailText.Text = detail;
        }

        RagVectorBuildButton.Visibility = Visibility.Collapsed;
        RagVectorBuildButton.IsEnabled = true;
        if (!rag.HasEmbeddingModel)
        {
            RagVectorProgress.Visibility = Visibility.Collapsed;
            RagVectorStatusText.Text = index.IsEmpty
                ? "未配置向量模型；配置后可在关键词检索之外启用语义检索。"
                : "未配置向量模型，当前仅用 BM25 关键词检索（完全离线）。在「模型设置」中填写向量模型可启用语义检索。";
        }
        else if (_ragBuildRunning)
        {
            RagVectorProgress.Visibility = Visibility.Visible;
        }
        else if (index.IsEmpty || vectors == null)
        {
            RagVectorProgress.Visibility = Visibility.Collapsed;
            RagVectorStatusText.Text = "知识库建立后即可构建语义向量索引。";
        }
        else if (vectors.MissingChunks == 0)
        {
            RagVectorProgress.Visibility = Visibility.Collapsed;
            RagVectorStatusText.Text = $"语义向量已覆盖全部 {vectors.VectorizedChunks:N0} 个片段（{vectors.Dimension} 维），重复提问无需重新计算。";
        }
        else if (_ragVectorError && !string.IsNullOrEmpty(_ragVectorErrorText))
        {
            RagVectorProgress.Visibility = Visibility.Collapsed;
            RagVectorStatusText.Text = "上次向量构建失败：" + _ragVectorErrorText;
            RagVectorBuildButton.Visibility = Visibility.Visible;
            RagVectorBuildButtonText.Text = "重试构建向量索引";
        }
        else if (vectors.VectorizedChunks == 0)
        {
            RagVectorProgress.Visibility = Visibility.Collapsed;
            RagVectorStatusText.Text = $"尚未构建语义向量索引，{vectors.MissingChunks:N0} 个片段待向量化。";
            RagVectorBuildButton.Visibility = Visibility.Visible;
            RagVectorBuildButtonText.Text = "构建向量索引";
        }
        else
        {
            RagVectorProgress.Visibility = Visibility.Collapsed;
            RagVectorStatusText.Text = $"已向量化 {vectors.VectorizedChunks:N0}/{vectors.TotalChunks:N0} 个片段，其余片段仅参与关键词检索。";
            RagVectorBuildButton.Visibility = Visibility.Visible;
            RagVectorBuildButtonText.Text = $"更新向量索引（剩余 {vectors.MissingChunks:N0} 个片段）";
        }
    }

    private void UpdateRagVectorProgressUi(int done, int total, bool building)
    {
        if (RagVectorProgress == null) return;
        if (!building)
        {
            RagVectorProgress.Visibility = Visibility.Collapsed;
            return;
        }
        int safeTotal = Math.Max(1, total);
        RagVectorProgress.Visibility = Visibility.Visible;
        RagVectorProgress.Maximum = safeTotal;
        RagVectorProgress.Value = Math.Clamp(done, 0, safeTotal);
        RagVectorStatusText.Text = $"正在向量化资料片段：{Math.Min(done, total):N0}/{total:N0}（{Math.Clamp(done, 0, total) * 100.0 / safeTotal:0}%）…";
        RagVectorBuildButton.Visibility = Visibility.Collapsed;
    }

    private void UpdateRagSettingsUi()
    {
        if (RagModelSummaryText == null) return;
        var rag = _settings.Rag;
        var lines = new List<string>();
        if (rag.HasChatModel) lines.Add($"对话模型：{rag.ChatModel}");
        else if (!string.IsNullOrWhiteSpace(rag.ChatModel)) lines.Add($"对话模型：{rag.ChatModel}（缺少 API Key，暂不可用）");
        else lines.Add("对话模型：未配置（仅检索资料片段）");

        if (rag.HasEmbeddingModel) lines.Add($"向量模型：{rag.EmbeddingModel}");
        else if (!string.IsNullOrWhiteSpace(rag.EmbeddingModel)) lines.Add($"向量模型：{rag.EmbeddingModel}（缺少 API Key）");
        else lines.Add("向量模型：未配置（仅关键词检索）");

        string? normalized = RagSettings.NormalizeBaseUrl(rag.ApiBaseUrl);
        if (normalized != null && Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
            lines.Add("接口地址：" + uri.Authority);
        lines.Add($"引用片段数：{rag.TopK} 个");
        RagModelSummaryText.Text = string.Join("\n", lines);

        if (rag.HasChatModel && rag.HasEmbeddingModel) SetRagModelBadge("对话 + 向量", "#E6F7F0", "#047857");
        else if (rag.HasChatModel) SetRagModelBadge("对话已配置", "#E6F7F0", "#047857");
        else if (rag.HasEmbeddingModel) SetRagModelBadge("仅向量检索", "#F1ECFF", "#6D28D9");
        else SetRagModelBadge("未配置", "#F1F5F9", "#64748B");
    }

    // ===================== Empty / reset =====================

    private void ResetRagView()
    {
        if (RagEmptyState == null) return;
        _ragStreamingUi = false;
        _ragLastQuestionShown = false;
        _ragEmptyIsWelcome = true;
        _ragSources.Clear();
        RagQuestionBlock.Visibility = Visibility.Collapsed;
        RagProgressBlock.Visibility = Visibility.Collapsed;
        RagNoticeBanner.Visibility = Visibility.Collapsed;
        RagAnswerCard.Visibility = Visibility.Collapsed;
        RagSourcesBlock.Visibility = Visibility.Collapsed;
        RagClearButton.Visibility = Visibility.Collapsed;
        RagAnswerScroll.ScrollToTop();
        UpdateRagEmptyForState();
    }

    /// <summary>空状态覆盖层：仅在欢迎状态（没有自定义提示）时根据知识库状态刷新文案。</summary>
    private void UpdateRagEmptyForState()
    {
        if (RagEmptyState == null || !_ragEmptyIsWelcome || _ragAskRunning) return;
        if (RagEmptyState.Visibility != Visibility.Visible) return;

        if (_ragIndexBuilding)
        {
            ShowRagEmpty("正在构建知识库索引…", "正在把已索引的文档切分为资料片段，完成后即可提问。",
                "IconChatBubble", "#EEF2FF", "#3B5BFF", welcome: true, showExamples: true);
        }
        else if (_ragIndex.IsEmpty)
        {
            int skipped = _searchSnapshot.NoTextCount + _searchSnapshot.FailedCount;
            string desc = skipped > 0
                ? $"扫描到的 {skipped:N0} 个文件都没有提取到可检索的文字（扫描件 PDF 等无文字层文件无法参与问答）。可在「全文搜索」中添加包含文字的文档。"
                : "请先到左侧「全文搜索」添加资料文件夹并等待索引完成，这里会自动同步文档，然后就能基于资料提问。";
            ShowRagEmpty("知识库还没有资料", desc, "IconFolder", "#FFF7ED", "#C2620A", welcome: true, showExamples: false);
        }
        else
        {
            ShowRagEmpty("向你的本地资料提问",
                $"已在 {_ragIndex.DocumentCount:N0} 篇资料、{_ragIndex.ChunkCount:N0} 个片段中建立检索索引：提问后先检索相关片段，再生成带出处的回答。",
                "IconChatBubble", "#EEF2FF", "#3B5BFF", welcome: true, showExamples: true);
        }
    }

    private void ShowRagEmptyMessage(string title, string desc)
    {
        RagQuestionBlock.Visibility = Visibility.Collapsed;
        RagProgressBlock.Visibility = Visibility.Collapsed;
        RagNoticeBanner.Visibility = Visibility.Collapsed;
        RagAnswerCard.Visibility = Visibility.Collapsed;
        RagSourcesBlock.Visibility = Visibility.Collapsed;
        RagClearButton.Visibility = _ragLastQuestionShown ? Visibility.Visible : Visibility.Collapsed;
        ShowRagEmpty(title, desc, "IconInfo", "#FFF7ED", "#C2620A", welcome: false, showExamples: false);
    }

    private void ShowRagEmpty(string title, string desc, string iconKey, string badgeHex, string iconHex, bool welcome, bool showExamples)
    {
        _ragEmptyIsWelcome = welcome;
        RagEmptyTitle.Text = title;
        RagEmptyDesc.Text = desc;
        RagEmptyBadge.Background = Freeze(badgeHex);
        RagEmptyIcon.Fill = Freeze(iconHex);
        RagEmptyIcon.Data = (Geometry)FindResource(iconKey);
        RagExamplesCard.Visibility = showExamples ? Visibility.Visible : Visibility.Collapsed;
        RagEmptyState.Visibility = Visibility.Visible;
    }

    private void ShowRagNotice(string text)
    {
        RagNoticeText.Text = text;
        RagNoticeBanner.Visibility = Visibility.Visible;
    }

    private void AppendRagNotice(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (RagNoticeBanner.Visibility == Visibility.Visible && !string.IsNullOrEmpty(RagNoticeText.Text))
            RagNoticeText.Text += "\n" + text;
        else
            ShowRagNotice(text);
    }

    // ===================== Question input =====================

    private void RagQuestionBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (RagQuestionPlaceholder == null) return;
        RagQuestionPlaceholder.Visibility = RagQuestionBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RagQuestionBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return; // Shift+Enter 换行
        e.Handled = true;
        if (!_ragAskRunning) _ = AskRagAsync();
    }

    private void RagAsk_Click(object sender, RoutedEventArgs e)
    {
        if (!_ragAskRunning) _ = AskRagAsync();
    }

    private void RagStop_Click(object sender, RoutedEventArgs e)
    {
        try { _ragAskCts?.Cancel(); } catch { }
    }

    private void RagClear_Click(object sender, RoutedEventArgs e)
    {
        if (_ragAskRunning) return;
        RagQuestionBox.Text = "";
        ResetRagView();
        UpdateRagKbUi();
        if (!_isClosing && RagQuestionBox != null) RagQuestionBox.Focus();
    }

    private void SetRagAskingUi(bool asking)
    {
        RagAskButton.Visibility = asking ? Visibility.Collapsed : Visibility.Visible;
        RagStopButton.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
        RagAskButton.IsEnabled = !asking;
    }

    private async Task AskRagAsync()
    {
        if (!_ragInitialized || _isClosing || _ragAskRunning) return;
        string question = (RagQuestionBox.Text ?? "").Trim();
        if (question.Length == 0)
        {
            ShowToast("请输入问题", ToastKind.Info);
            return;
        }
        if (question.Length > 500) question = question[..500];

        if (_ragIndex.IsEmpty)
        {
            if (_ragIndexBuilding) ShowToast("知识库索引还在构建中，请稍候再提问", ToastKind.Info);
            else ShowRagEmptyMessage("知识库还不能提问", "还没有可检索的资料片段：请先到左侧「全文搜索」添加资料文件夹并等待索引完成。");
            return;
        }

        _ragAskRunning = true;
        int generation = ++_ragAskGeneration;
        lock (_ragStreamLock) _ragStreamText = "";
        _ragStreamingUi = true;
        _ragAskCts?.Dispose();
        _ragAskCts = CancellationTokenSource.CreateLinkedTokenSource(_ragLifetimeCts?.Token ?? CancellationToken.None);
        var cts = _ragAskCts;
        var settings = _settings.Rag.Clone();

        // 进入提问中界面
        _ragLastQuestionShown = true;
        RagEmptyState.Visibility = Visibility.Collapsed;
        RagQuestionBlock.Visibility = Visibility.Visible;
        RagQuestionText.Text = question;
        RagNoticeBanner.Visibility = Visibility.Collapsed;
        RagAnswerCard.Visibility = Visibility.Collapsed;
        RagAnswerText.Text = "";
        RagAnswerMetaText.Text = "回答";
        RagAnswerStatsText.Text = "";
        _ragSources.Clear();
        RagSourcesBlock.Visibility = Visibility.Collapsed;
        RagProgressBlock.Visibility = Visibility.Visible;
        RagProgressDot.Fill = Freeze("#3B5BFF");
        RagProgressText.Text = "正在检索相关资料…";
        RagClearButton.Visibility = Visibility.Collapsed;
        RagAnswerScroll.ScrollToTop();
        SetRagAskingUi(true);

        var streamWatch = Stopwatch.StartNew();
        long lastUiTick = -1000;
        void OnDelta(string delta)
        {
            if (string.IsNullOrEmpty(delta)) return;
            lock (_ragStreamLock) _ragStreamText += delta;
            long now = streamWatch.ElapsedMilliseconds;
            if (lastUiTick >= 0 && now - lastUiTick < 70) return;
            lastUiTick = now;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_isClosing || generation != _ragAskGeneration || !_ragStreamingUi) return;
                RagProgressText.Text = "正在生成回答…";
                RagAnswerCard.Visibility = Visibility.Visible;
                string current;
                lock (_ragStreamLock) current = _ragStreamText;
                RagAnswerText.Text = current;
                RagAnswerScroll.ScrollToEnd();
            }), DispatcherPriority.Background);
        }

        RagAskResult? result = null;
        Exception? error = null;
        bool cancelled = false;
        try
        {
            result = await Task.Run(() => _ragService.AskAsync(question, settings, _ragApi, _ragApi, OnDelta, cts.Token), cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            error = ex;
            AppLog.Error("AskRagAsync", ex);
        }
        if (_isClosing) return;

        _ragStreamingUi = false;
        _ragAskRunning = false;
        SetRagAskingUi(false);
        RagProgressBlock.Visibility = Visibility.Collapsed;

        if (cancelled)
        {
            string partial;
            lock (_ragStreamLock) partial = _ragStreamText;
            if (partial.Trim().Length > 0)
            {
                RagAnswerCard.Visibility = Visibility.Visible;
                RenderRagAnswerText(partial, 0);
                RagAnswerMetaText.Text = "已停止生成";
                RagAnswerStatsText.Text = "";
                ShowRagNotice("已停止生成，以上为已生成的部分内容，可能不完整。");
            }
            else
            {
                RagAnswerCard.Visibility = Visibility.Collapsed;
                ShowRagNotice("已停止，未生成回答。");
            }
            RagClearButton.Visibility = Visibility.Visible;
            return;
        }

        RagClearButton.Visibility = Visibility.Visible;
        if (error != null || result == null)
        {
            RagAnswerCard.Visibility = Visibility.Collapsed;
            ShowRagNotice("提问失败：" + (error?.Message ?? "未知错误"));
            return;
        }

        switch (result.Kind)
        {
            case RagAnswerKind.Answered:
                RenderRagSources(result.Sources);
                RagAnswerCard.Visibility = Visibility.Visible;
                RenderRagAnswerText(result.AnswerText, result.Sources.Count);
                RagAnswerMetaText.Text = string.IsNullOrWhiteSpace(result.Model) ? "回答" : "回答 · " + result.Model;
                RagAnswerStatsText.Text = $"{result.RetrievalMode} · 用时 {FormatRagElapsed(result.ElapsedMs)}";
                if (string.IsNullOrWhiteSpace(result.AnswerText))
                    ShowRagNotice("模型没有返回回答内容，请查看下方出处或稍后重试。");
                else if (!string.IsNullOrEmpty(result.Warning))
                    ShowRagNotice(result.Warning);
                RagAnswerScroll.ScrollToTop();
                break;

            case RagAnswerKind.SearchOnly:
                RenderRagSources(result.Sources);
                if (!string.IsNullOrEmpty(result.Error))
                    ShowRagNotice("回答生成失败：" + result.Error + "\n已在下方列出来源片段，可直接打开原文核对。");
                else
                    ShowRagNotice("尚未配置对话模型，以下为检索到的相关资料片段；点击右侧「模型设置…」填写接口后重新提问，即可生成带出处的回答。");
                if (!string.IsNullOrEmpty(result.Warning)) AppendRagNotice(result.Warning);
                RagAnswerScroll.ScrollToTop();
                break;

            case RagAnswerKind.NoResults:
                ShowRagEmptyMessage("没有找到相关内容",
                    $"在 {_ragIndex.DocumentCount:N0} 篇资料（{_ragIndex.ChunkCount:N0} 个片段）中没有检索到与「{Shorten(question, 30)}」相关的片段。可以换个说法或补充关键词，或确认相关资料已加入「全文搜索」范围。");
                break;
        }
    }

    // ===================== Answer & sources rendering =====================

    private void RenderRagAnswerText(string answer, int sourceCount)
    {
        RagAnswerText.Inlines.Clear();
        if (string.IsNullOrEmpty(answer))
        {
            RagAnswerText.Text = "";
            return;
        }
        if (sourceCount <= 0)
        {
            AddAnswerPlainText(answer);
            return;
        }

        var (segments, _) = CitationParser.Parse(answer, sourceCount);
        foreach (var segment in segments)
        {
            if (segment.Citation == null)
            {
                AddAnswerPlainText(segment.Text);
                continue;
            }
            int number = segment.Citation.Value;
            var link = new Hyperlink(new Run(segment.Text))
            {
                Foreground = Freeze("#2943E0"),
                FontWeight = FontWeights.SemiBold,
                TextDecorations = null,
                Cursor = Cursors.Hand,
                ToolTip = number - 1 < _ragSources.Count ? BuildCitationTooltip(_ragSources[number - 1]) : $"查看出处 {number}"
            };
            int captured = number;
            link.Click += (_, _) => OnRagCitationClick(captured);
            RagAnswerText.Inlines.Add(link);
        }
    }

    private void AddAnswerPlainText(string text)
    {
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) RagAnswerText.Inlines.Add(new LineBreak());
            if (lines[i].Length > 0) RagAnswerText.Inlines.Add(new Run(lines[i]));
        }
    }

    private static string BuildCitationTooltip(RagSourceItem item) =>
        string.IsNullOrWhiteSpace(item.Location)
            ? $"查看出处 {item.Number}：{item.DocName}"
            : $"查看出处 {item.Number}：{item.DocName}（{item.Location}）";

    private void OnRagCitationClick(int number)
    {
        var target = _ragSources.FirstOrDefault(s => s.Number == number);
        if (target == null) return;
        foreach (var item in _ragSources) item.SetHighlighted(item.Number == number);
        RagSourceList.UpdateLayout();
        if (RagSourceList.ItemContainerGenerator.ContainerFromItem(target) is FrameworkElement container)
            container.BringIntoView();
        else
            RagSourcesBlock.BringIntoView();
    }

    private void RenderRagSources(IReadOnlyList<RagSource> sources)
    {
        _ragSources.Clear();
        int cited = 0;
        foreach (var source in sources)
        {
            if (source.Cited) cited++;
            _ragSources.Add(RagSourceItemFactory.Create(source));
        }
        bool hasSources = sources.Count > 0;
        RagSourcesBlock.Visibility = hasSources ? Visibility.Visible : Visibility.Collapsed;
        RagSourcesCountText.Text = $"{sources.Count} 个来源";
        if (cited > 0) RagSourcesHintText.Text = $"已引用 {cited} 个 · 点回答中的 [编号] 可定位";
        else if (hasSources) RagSourcesHintText.Text = "检索命中的资料片段 · 按相关度排序";
        else RagSourcesHintText.Text = "";
        RagSourcesHintText.ToolTip = "每个来源都标注了文件与页码 / 章节 / 行号，可点「打开」或「定位」核对原文";
    }

    private void RagOpenSource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RagSourceItem item }) OpenSearchFile(item.DocPath);
    }

    private void RagRevealSource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RagSourceItem item }) RevealSearchFile(item.DocPath);
    }

    private static string FormatRagElapsed(long ms) => ms < 1000 ? $"{ms} ms" : $"{ms / 1000.0:0.0} 秒";

    // ===================== Model settings =====================

    private async void RagSettings_Click(object sender, RoutedEventArgs e)
    {
        await EditRagSettingsAsync();
    }

    /// <summary>打开模型设置对话框；保存后写入配置并刷新知识库问答与中英互译的模型状态。</summary>
    private async Task EditRagSettingsAsync()
    {
        if (_activeTask != ActiveTask.None || _pickingCoordinate) return;
        string oldSignature = RagConfigSignature(_settings.Rag);
        RagSettings? result;
        _hooks.SuspendHotkeys(true);
        try
        {
            var dialog = new RagSettingsWindow(_settings.Rag) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.ResultSettings == null) return;
            result = dialog.ResultSettings;
        }
        finally
        {
            _hooks.SuspendHotkeys(false);
        }

        _settings.Rag = result;
        try
        {
            SettingsStore.Save(_settings, _settingsPath);
        }
        catch (Exception ex)
        {
            AppLog.Error("RagSettings.Save", ex);
            ShowToast("设置已生效，但写入配置文件失败：" + ex.Message, ToastKind.Warning);
        }
        UpdateRagSettingsUi();
        UpdateTranslateModelUi();

        if (oldSignature == RagConfigSignature(result))
        {
            UpdateRagKbUi();
            ShowToast("模型设置已保存", ToastKind.Success);
            return;
        }

        // 模型或接口地址变化：打断旧的向量构建并按新配置加载缓存
        if (_ragBuildRunning)
        {
            _ragBuildRunId++;
            _ragBuildRunning = false;
            try { _ragBuildCts?.Cancel(); } catch { }
        }
        _ragVectorError = false;
        _ragVectorErrorText = null;
        await ReloadRagVectorsAsync();
        if (_isClosing) return;

        if (_settings.Rag.HasEmbeddingModel && _ragVectors != null && _ragVectors.MissingChunks > 0 && !_ragIndex.IsEmpty)
        {
            ShowToast("模型设置已保存，开始构建语义向量索引…", ToastKind.Info);
            _ = BuildRagVectorsAsync();
        }
        else
        {
            ShowToast("模型设置已保存", ToastKind.Success);
        }
    }

    private static string RagConfigSignature(RagSettings rag) =>
        string.Join("|", rag.ApiBaseUrl ?? "", rag.ApiKey ?? "", rag.ChatModel ?? "", rag.EmbeddingModel ?? "");
}
