using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClickFlow.App.Native;
using ClickFlow.App.Views;
using ClickFlow.Core.Models;
using ClickFlow.Core.Translate;
using ClickFlow.Core.Utilities;

namespace ClickFlow.App;

/// <summary>
/// 中英互译页面：文本翻译（单词、短语、段落，流式输出、保存到译文库并默认加入全文搜索范围）
/// 与全局划词翻译（在任意软件里选中文字按热键，光标旁弹出不抢焦点的译文小窗）。
/// 模型服务复用知识库问答的 OpenAI 兼容配置（<see cref="RagSettings"/>）。
/// </summary>
public partial class MainWindow
{
    private const int MaxSelectionChars = 3000;

    private readonly TranslationService _translator = new();
    private readonly object _translateTextLock = new();
    private readonly StringBuilder _translateTextBuffer = new();

    private TranslationCache? _translateCache;
    private TranslationLibrary? _translateLibrary;
    private CancellationTokenSource? _translateLifetimeCts;
    private CancellationTokenSource? _translateTextCts;

    private bool _translateInitialized;
    private TranslateDirection _translateDirection = TranslateDirection.Auto;
    private bool _translateTextBusy;
    private int _translateTextGeneration;
    private string _translateLastTextSource = "";
    private string _translateLastTextTranslation = "";
    private TranslateDirection _translateLastTextDirection = TranslateDirection.EnToZh;
    private string _translateLastTextModel = "";

    // 划词翻译浮窗
    private TranslationPopupWindow? _translatePopup;
    private CancellationTokenSource? _translatePopupCts;
    private int _translatePopupGeneration;
    private bool _translatePopupCopying;

    // ===================== Lifecycle =====================

    private void InitTranslate()
    {
        if (_translateInitialized) return;
        try
        {
            _translateLifetimeCts = new CancellationTokenSource();
            _hooks.MouseButtonDown += OnGlobalMouseButtonDown;

            var settings = _settings.Translate;
            _translateDirection = settings.Direction;
            TranslateDirAuto.IsChecked = settings.Direction == TranslateDirection.Auto;
            TranslateDirEnZh.IsChecked = settings.Direction == TranslateDirection.EnToZh;
            TranslateDirZhEn.IsChecked = settings.Direction == TranslateDirection.ZhToEn;
            TranslateCacheCheck.IsChecked = settings.UseCache;
            TranslateLibraryCheck.IsChecked = settings.SaveToLibrary;
            TranslateDomainBox.Text = settings.Domain ?? "";
            TranslateDomainPlaceholder.Visibility = string.IsNullOrEmpty(TranslateDomainBox.Text) ? Visibility.Visible : Visibility.Collapsed;

            try
            {
                _translateCache = new TranslationCache(AppPaths.TranslateCacheDirectory);
            }
            catch (Exception ex)
            {
                AppLog.Error("InitTranslate.Cache", ex);
                _translateCache = null;
            }
            try
            {
                _translateLibrary = new TranslationLibrary(AppPaths.TranslationLibraryDirectory);
            }
            catch (Exception ex)
            {
                AppLog.Error("InitTranslate.Library", ex);
                _translateLibrary = null;
            }

            UpdateTranslateModelUi();
            ResetTranslateTextOutput();
            _translateInitialized = true;

            // 默认把译文库加入全文搜索范围（目录不存在时先创建）
            if (_settings.Translate.SaveToLibrary) EnsureTranslationLibraryInSearchScope(notifyOnFailure: false);
            // 旧版配置缺少划词翻译热键时会自动修复，此处把修复后的快捷键与设置写回文件
            SaveSettingsQuietly();
        }
        catch (Exception ex)
        {
            AppLog.Error("InitTranslate", ex);
        }
    }

    private void DisposeTranslate()
    {
        try { _hooks.MouseButtonDown -= OnGlobalMouseButtonDown; } catch { }
        try { _translateLifetimeCts?.Cancel(); } catch { }
        try { _translateTextCts?.Cancel(); } catch { }
        try { _translatePopupCts?.Cancel(); } catch { }
        try { _translatePopup?.ForceClose(); } catch { }
        _translatePopup = null;
    }

    /// <summary>点击浮窗以外的任何窗口时自动收起划词浮窗（即使浮窗从未获得过焦点）。</summary>
    private void OnGlobalMouseButtonDown(int screenX, int screenY)
    {
        var popup = _translatePopup;
        if (popup == null || !popup.IsVisible) return;
        if (popup.ContainsScreenPoint(screenX, screenY)) return;
        popup.Hide();
    }

    private void OnTranslatePageShown()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_isClosing || TranslatePage == null) return;
            UpdateTranslateModelUi();
            UpdateTranslateDirectionLabels();
            if (TranslateInputBox != null && !TranslateInputBox.IsKeyboardFocused)
            {
                TranslateInputBox.Focus();
                TranslateInputBox.CaretIndex = TranslateInputBox.Text.Length;
            }
        }), DispatcherPriority.Input);
    }

    // ===================== Settings & model status =====================

    private void UpdateTranslateModelUi()
    {
        if (TranslateModelSummaryText == null) return;
        var rag = _settings.Rag;
        if (rag.HasChatModel)
        {
            var lines = new List<string> { $"对话模型：{rag.ChatModel}" };
            string? normalized = RagSettings.NormalizeBaseUrl(rag.ApiBaseUrl);
            if (normalized != null && Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
                lines.Add("接口地址：" + uri.Authority);
            TranslateModelSummaryText.Text = string.Join("\n", lines);
            SetTranslateModelBadge("已就绪", "#E6F7F0", "#047857");
            SetTranslateStatus($"翻译模型就绪 · {rag.ChatModel}", "#10B981", "#047857");
        }
        else if (!string.IsNullOrWhiteSpace(rag.ChatModel) || !string.IsNullOrWhiteSpace(rag.ApiBaseUrl))
        {
            TranslateModelSummaryText.Text = "模型配置不完整：请检查接口地址、API Key 与对话模型是否都已填写。";
            SetTranslateModelBadge("未就绪", "#FFF7ED", "#B45309");
            SetTranslateStatus("翻译模型未就绪", "#F59E0B", "#B45309");
        }
        else
        {
            TranslateModelSummaryText.Text = "尚未配置对话模型。\n点击下方「模型设置…」填写 OpenAI 兼容的接口地址、API Key 与对话模型后即可开始翻译。";
            SetTranslateModelBadge("未配置", "#F1F5F9", "#64748B");
            SetTranslateStatus("翻译模型未配置", "#94A3B8", "#64748B");
        }
        UpdateTranslateDirectionLabels();
    }

    private void SetTranslateModelBadge(string text, string backgroundHex, string foregroundHex)
    {
        TranslateModelBadgeText.Text = text;
        TranslateModelBadge.Background = Freeze(backgroundHex);
        TranslateModelBadgeText.Foreground = Freeze(foregroundHex);
    }

    private void SetTranslateStatus(string text, string dotHex, string textHex)
    {
        if (TranslateStatusText == null) return;
        TranslateStatusText.Text = text;
        TranslateStatusDot.Fill = Freeze(dotHex);
        TranslateStatusText.Foreground = Freeze(textHex);
    }

    private bool EnsureTranslateModel()
    {
        if (_settings.Rag.HasChatModel) return true;
        ShowToast("尚未配置翻译模型，请先在右侧「模型设置…」中填写接口地址、API Key 与对话模型", ToastKind.Warning);
        return false;
    }

    private async void TranslateModelSettings_Click(object sender, RoutedEventArgs e)
    {
        await EditRagSettingsAsync();
        if (!_isClosing) UpdateTranslateModelUi();
    }

    private void TranslateDir_Checked(object sender, RoutedEventArgs e)
    {
        if (!_translateInitialized) return;
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse(tag, out TranslateDirection dir)) return;
        if (_translateDirection == dir) return;
        _translateDirection = dir;
        _settings.Translate.Direction = dir;
        SaveSettingsQuietly();

        // 方向变化后旧译文不再对应，清掉当前展示的译文，避免误读
        AbortTranslateText(clearOutput: true);
        UpdateTranslateDirectionLabels();
    }

    private void TranslateSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (!_translateInitialized) return;
        bool changed = false;
        bool useCache = TranslateCacheCheck.IsChecked == true;
        if (_settings.Translate.UseCache != useCache)
        {
            _settings.Translate.UseCache = useCache;
            changed = true;
        }
        bool saveLibrary = TranslateLibraryCheck.IsChecked == true;
        if (_settings.Translate.SaveToLibrary != saveLibrary)
        {
            _settings.Translate.SaveToLibrary = saveLibrary;
            changed = true;
            if (saveLibrary)
            {
                EnsureTranslationLibraryInSearchScope(notifyOnFailure: true);
                SaveCurrentTextTranslationToLibrary();
                ShowToast("已开启：译文将保存到译文库并加入全文搜索范围", ToastKind.Success);
            }
            else
            {
                RemoveTranslationLibraryFromSearchScope();
                ShowToast("已关闭：不再自动保存译文，译文库已移出搜索范围", ToastKind.Info);
            }
        }
        if (changed) SaveSettingsQuietly();
    }

    private void TranslateDomainBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TranslateDomainPlaceholder == null) return;
        TranslateDomainPlaceholder.Visibility = TranslateDomainBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_translateInitialized) return;
        _settings.Translate.Domain = (TranslateDomainBox.Text ?? "").Trim();
    }

    private void TranslateDomainBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_translateInitialized) return;
        _settings.Translate.Domain = (TranslateDomainBox.Text ?? "").Trim();
        SaveSettingsQuietly();
    }

    private void TranslateDomainBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Keyboard.ClearFocus();
    }

    private void TranslateClearCache_Click(object sender, RoutedEventArgs e)
    {
        if (_translateCache == null)
        {
            ShowToast("译文缓存不可用", ToastKind.Info);
            return;
        }
        int count = _translateCache.CountOnDisk();
        if (count == 0)
        {
            ShowToast("译文缓存已经是空的", ToastKind.Info);
            return;
        }
        bool confirmed = MessageDialog.Show(this, "清空译文缓存",
            $"将删除本机保存的 {count:N0} 条译文缓存（用于避免重复调用模型），译文库中已保存的译文文件与当前界面上的译文不受影响。确定继续吗？",
            "清空", "取消");
        if (!confirmed) return;
        _translateCache.Clear();
        ShowToast("译文缓存已清空", ToastKind.Success);
    }

    private void TranslateOpenLibrary_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = _translateLibrary?.DirectoryPath ?? AppPaths.TranslationLibraryDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("TranslateOpenLibrary_Click", ex);
            ShowToast("无法打开译文库文件夹：" + ex.Message, ToastKind.Warning);
        }
    }

    // ===================== 译文库与全文搜索范围 =====================

    /// <summary>
    /// 确保译文库目录存在并已加入「全文搜索」的搜索范围；首次加入时同步刷新搜索面板并触发索引。
    /// 返回译文库当前是否在搜索范围内（搜索范围已达上限而无法加入时返回 false）。
    /// </summary>
    private bool EnsureTranslationLibraryInSearchScope(bool notifyOnFailure = true)
    {
        if (_translateLibrary == null)
        {
            if (notifyOnFailure) ShowToast("译文库不可用：无法确定本机译文库目录", ToastKind.Warning);
            return false;
        }
        string dir = _translateLibrary.DirectoryPath;
        try
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            AppLog.Error("EnsureTranslationLibraryInSearchScope", ex);
            if (notifyOnFailure) ShowToast("创建译文库文件夹失败：" + ex.Message, ToastKind.Warning);
            return false;
        }

        string? normalized = AppSettings.NormalizeFolderPath(dir);
        if (normalized == null) return false;
        if (_settings.SearchFolders.Any(f => string.Equals(f, normalized, StringComparison.OrdinalIgnoreCase)))
            return true;

        if (!_settings.AddSearchFolder(normalized))
        {
            if (notifyOnFailure)
                ShowToast($"搜索范围已达 {AppSettings.MaxSearchFolders} 个文件夹上限，译文库未能自动加入；请在「全文搜索」中移除部分文件夹后重试", ToastKind.Warning);
            return false;
        }
        SaveSettingsQuietly();

        if (_searchInitialized)
        {
            if (_searchFolderItems.All(f => !string.Equals(f.Path, normalized, StringComparison.OrdinalIgnoreCase)))
                _searchFolderItems.Add(CreateFolderItem(normalized));
            UpdateSearchFolderEmptyState();
            RebuildSearchWatchers();
            _ = RefreshSearchAsync(rebuild: false);
        }
        return true;
    }

    /// <summary>把译文库从「全文搜索」的搜索范围中移除（不删除本机已保存的译文文件）。</summary>
    private void RemoveTranslationLibraryFromSearchScope()
    {
        if (_translateLibrary == null) return;
        string? normalized = AppSettings.NormalizeFolderPath(_translateLibrary.DirectoryPath);
        if (normalized == null || !_settings.RemoveSearchFolder(normalized)) return;
        SaveSettingsQuietly();

        if (!_searchInitialized) return;
        var item = _searchFolderItems.FirstOrDefault(f => string.Equals(f.Path, normalized, StringComparison.OrdinalIgnoreCase));
        if (item != null) _searchFolderItems.Remove(item);
        UpdateSearchFolderEmptyState();
        RebuildSearchWatchers();
        ApplySearchSnapshotUi();
        UpdateSearchEmptyState();
        _ = RefreshSearchAsync(rebuild: false);
    }

    /// <summary>译文文件写入或更新后调用：保证译文库在搜索范围内，并让全文索引尽快收录。</summary>
    private void OnTranslationSavedToLibrary()
    {
        EnsureTranslationLibraryInSearchScope(notifyOnFailure: false);
        ScheduleSearchRefresh();
    }

    /// <summary>把最近一次成功的文本翻译同步到译文库。</summary>
    private void SaveCurrentTextTranslationToLibrary()
    {
        if (!_translateInitialized || _translateLibrary == null || !_settings.Translate.SaveToLibrary) return;
        if (string.IsNullOrWhiteSpace(_translateLastTextSource) || string.IsNullOrWhiteSpace(_translateLastTextTranslation)) return;
        var document = new TextTranslationDocument
        {
            Direction = _translateLastTextDirection,
            Model = _translateLastTextModel,
            UpdatedAt = DateTime.Now,
            SourceText = _translateLastTextSource,
            Translation = _translateLastTextTranslation
        };
        if (_translateLibrary.SaveText(document).Length > 0) OnTranslationSavedToLibrary();
    }

    /// <summary>
    /// 把句子 / 段落的划词译文写入译文库（供全文搜索与知识库问答检索）；
    /// 单词 / 术语仍然只写入本机译文缓存，不进入译文库，避免大量词条挤占搜索范围。
    /// </summary>
    private void SavePopupTranslationToLibrary(string source, string translation, TranslateDirection direction, string modelName)
    {
        if (!_translateInitialized || _translateLibrary == null || !_settings.Translate.SaveToLibrary) return;
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(translation)) return;
        var document = new TextTranslationDocument
        {
            Direction = direction,
            Model = modelName ?? "",
            UpdatedAt = DateTime.Now,
            SourceText = source,
            Translation = translation
        };
        if (_translateLibrary.SaveText(document).Length > 0) OnTranslationSavedToLibrary();
    }

    private void UpdateTranslateDirectionLabels()
    {
        if (TranslateDirHint == null) return;
        TranslateDirHint.Text = _translateDirection switch
        {
            TranslateDirection.EnToZh => "英译中：把英文单词、短语或段落翻译为简体中文",
            TranslateDirection.ZhToEn => "中译英：把中文内容翻译为学术英语",
            _ => "自动识别：英文译为中文，中文译为英文"
        };
        if (TranslateTextDirectionHint == null) return;
        string input = (TranslateInputBox?.Text ?? "").Trim();
        TranslateTextDirectionHint.Text = input.Length == 0
            ? "Ctrl+Enter"
            : $"Ctrl+Enter · {DirectionLabel(LanguageDetector.Resolve(_translateDirection, input))}";
    }

    private static string DirectionLabel(TranslateDirection direction) =>
        direction == TranslateDirection.ZhToEn ? "中 → 英" : "英 → 中";

    // ===================== Busy UI =====================

    private void UpdateTranslateBusyUi()
    {
        if (TranslateRunButton == null) return;
        TranslateRunButton.Visibility = _translateTextBusy ? Visibility.Collapsed : Visibility.Visible;
        TranslateTextStopButton.Visibility = _translateTextBusy ? Visibility.Visible : Visibility.Collapsed;
        TranslateClearInputButton.IsEnabled = !_translateTextBusy;
        TranslateInputBox.IsReadOnly = _translateTextBusy;
    }

    // ===================== Text translation =====================

    private void TranslateInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TranslateInputPlaceholder == null) return;
        bool hasText = TranslateInputBox.Text.Length > 0;
        TranslateInputPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        TranslateInputCountText.Text = $"{TranslateInputBox.Text.Length:N0} 字";
        UpdateTranslateDirectionLabels();
    }

    private void TranslateInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        e.Handled = true;
        if (!_translateTextBusy) _ = TranslateTextAsync();
    }

    private void TranslateRun_Click(object sender, RoutedEventArgs e)
    {
        if (!_translateTextBusy) _ = TranslateTextAsync();
    }

    private void TranslateStop_Click(object sender, RoutedEventArgs e)
    {
        try { _translateTextCts?.Cancel(); } catch { }
    }

    private void TranslateClearInput_Click(object sender, RoutedEventArgs e)
    {
        if (_translateTextBusy) return;
        TranslateInputBox.Text = "";
        ResetTranslateTextOutput();
        if (!_isClosing) TranslateInputBox.Focus();
    }

    private void TranslateCopy_Click(object sender, RoutedEventArgs e)
    {
        string text = TranslateOutputText.Text ?? "";
        if (text.Trim().Length == 0) return;
        CopyTextToClipboard(text, "译文");
    }

    private void CopyTextToClipboard(string text, string what)
    {
        try
        {
            Clipboard.SetText(text);
            ShowToast($"已复制{what}", ToastKind.Success);
        }
        catch (Exception ex)
        {
            AppLog.Error("CopyTextToClipboard", ex);
            ShowToast("复制失败：" + ex.Message, ToastKind.Warning);
        }
    }

    private void ResetTranslateTextOutput()
    {
        if (TranslateOutputText == null) return;
        TranslateOutputText.Text = "";
        TranslateOutputText.Visibility = Visibility.Collapsed;
        TranslateOutputScroll.ScrollToTop();
        TranslateOutputEmptyTitle.Text = "译文会显示在这里";
        TranslateOutputEmptyDesc.Text = "粘贴单词、短语或文献段落后点击「翻译」或按 Ctrl+Enter，译文会边生成边显示；也可在任意窗口选中文字后按划词热键。";
        TranslateOutputEmpty.Visibility = Visibility.Visible;
        TranslateOutputMetaBadge.Visibility = Visibility.Collapsed;
        TranslateOutputMetaText.Text = "";
        TranslateCopyButton.Visibility = Visibility.Collapsed;
        TranslateTextProgress.Visibility = Visibility.Collapsed;
        TranslateTextNotice.Visibility = Visibility.Collapsed;
        TranslateTextNoticeText.Text = "";
        _translateLastTextSource = "";
        _translateLastTextTranslation = "";
    }

    /// <summary>中止正在进行的文本翻译并让旧的流式回调失效（不等待后台任务结束）。</summary>
    private void AbortTranslateText(bool clearOutput)
    {
        _translateTextGeneration++;
        try { _translateTextCts?.Cancel(); } catch { }
        _translateTextBusy = false;
        if (clearOutput) ResetTranslateTextOutput();
        UpdateTranslateBusyUi();
    }

    private void ShowTranslateTextNotice(string message)
    {
        TranslateTextNoticeText.Text = message;
        TranslateTextNotice.Visibility = Visibility.Visible;
    }

    private async Task TranslateTextAsync()
    {
        if (!_translateInitialized || _isClosing || _translateTextBusy) return;
        string source = (TranslateInputBox.Text ?? "").Trim();
        if (source.Length == 0)
        {
            ShowToast("请输入要翻译的文本", ToastKind.Info);
            return;
        }
        if (!EnsureTranslateModel()) return;

        var model = _settings.Rag.Clone();
        var settings = _settings.Translate.Clone();
        var direction = LanguageDetector.Resolve(settings.Direction, source);
        string domain = settings.Domain;

        _translateTextBusy = true;
        int generation = ++_translateTextGeneration;
        _translateLastTextSource = "";
        _translateLastTextTranslation = "";
        _translateTextCts?.Dispose();
        _translateTextCts = CancellationTokenSource.CreateLinkedTokenSource(_translateLifetimeCts?.Token ?? CancellationToken.None);
        var token = _translateTextCts.Token;
        lock (_translateTextLock) _translateTextBuffer.Clear();

        TranslateOutputEmpty.Visibility = Visibility.Collapsed;
        TranslateOutputText.Visibility = Visibility.Collapsed;
        TranslateOutputText.Text = "";
        TranslateCopyButton.Visibility = Visibility.Collapsed;
        TranslateTextNotice.Visibility = Visibility.Collapsed;
        TranslateTextNoticeText.Text = "";
        TranslateTextProgress.Visibility = Visibility.Visible;
        TranslateOutputMetaBadge.Visibility = Visibility.Visible;
        TranslateOutputMetaText.Text = $"{DirectionLabel(direction)} · 准备翻译…";
        TranslateOutputScroll.ScrollToTop();
        UpdateTranslateBusyUi();

        var sw = Stopwatch.StartNew();
        long lastUiTick = -1000;
        void OnDelta(string delta)
        {
            if (string.IsNullOrEmpty(delta)) return;
            if (generation != _translateTextGeneration) return;
            lock (_translateTextLock) _translateTextBuffer.Append(delta);
            long now = sw.ElapsedMilliseconds;
            if (lastUiTick >= 0 && now - lastUiTick < 70) return;
            lastUiTick = now;
            Dispatcher.BeginInvoke(new Action(() => RefreshTranslateTextOutput(generation)), DispatcherPriority.Background);
        }

        try
        {
            string cacheKey = TranslationCache.MakeKey(model.ChatModel, direction, domain, source);
            if (settings.UseCache && _translateCache != null && _translateCache.TryGet(cacheKey, out string cached) && !string.IsNullOrWhiteSpace(cached))
            {
                FinishTranslateTextSuccess(source, cached, direction, model.ChatModel, sw, fromCache: true);
                return;
            }

            var chunks = ReadingSplitter.SplitForTranslation(source);
            int totalChunks = chunks.Count;
            for (int i = 0; i < totalChunks; i++)
            {
                token.ThrowIfCancellationRequested();
                string chunk = chunks[i];
                if (totalChunks > 1)
                    TranslateOutputMetaText.Text = $"{DirectionLabel(direction)} · 正在翻译 {i + 1}/{totalChunks} 段…";

                string chunkKey = TranslationCache.MakeKey(model.ChatModel, direction, domain, chunk);
                if (settings.UseCache && _translateCache != null && _translateCache.TryGet(chunkKey, out string cachedChunk) && !string.IsNullOrWhiteSpace(cachedChunk))
                {
                    lock (_translateTextLock)
                    {
                        if (_translateTextBuffer.Length > 0) _translateTextBuffer.Append("\n\n");
                        _translateTextBuffer.Append(cachedChunk.Trim());
                    }
                    RefreshTranslateTextOutput(generation);
                    continue;
                }

                int chunkStart;
                lock (_translateTextLock) chunkStart = _translateTextBuffer.Length;
                string translation = await Task.Run(
                    () => _translator.TranslateAsync(chunk, direction, model, domain, _ragApi, OnDelta, token), token);
                if (_isClosing || generation != _translateTextGeneration) return;

                lock (_translateTextLock)
                {
                    // 以清理后的最终译文为准（流式片段可能带代码围栏或「译文：」前缀）
                    _translateTextBuffer.Length = chunkStart;
                    if (translation.Length > 0)
                    {
                        if (_translateTextBuffer.Length > 0) _translateTextBuffer.Append("\n\n");
                        _translateTextBuffer.Append(translation);
                    }
                }
                RefreshTranslateTextOutput(generation);
                if (settings.UseCache && _translateCache != null && translation.Length > 0)
                    _translateCache.Set(chunkKey, translation);
            }

            string final;
            lock (_translateTextLock) final = _translateTextBuffer.ToString().Trim();
            if (final.Length == 0)
            {
                TranslateTextProgress.Visibility = Visibility.Collapsed;
                TranslateOutputText.Visibility = Visibility.Collapsed;
                TranslateOutputMetaBadge.Visibility = Visibility.Collapsed;
                TranslateOutputEmptyTitle.Text = "模型没有返回译文";
                TranslateOutputEmptyDesc.Text = "请检查右侧「翻译模型」设置或稍后重试。";
                TranslateOutputEmpty.Visibility = Visibility.Visible;
                return;
            }
            if (settings.UseCache && _translateCache != null) _translateCache.Set(cacheKey, final);
            FinishTranslateTextSuccess(source, final, direction, model.ChatModel, sw, fromCache: false);
        }
        catch (OperationCanceledException)
        {
            if (_isClosing || generation != _translateTextGeneration) return;
            sw.Stop();
            TranslateTextProgress.Visibility = Visibility.Collapsed;
            string partial;
            lock (_translateTextLock) partial = _translateTextBuffer.ToString().Trim();
            if (partial.Length > 0)
            {
                TranslateOutputText.Text = partial;
                TranslateOutputText.Visibility = Visibility.Visible;
                TranslateCopyButton.Visibility = Visibility.Visible;
                TranslateOutputMetaText.Text = $"{DirectionLabel(direction)} · 已停止";
                ShowTranslateTextNotice("已停止翻译，以上为已生成的部分内容，可能不完整。");
            }
            else
            {
                TranslateOutputText.Visibility = Visibility.Collapsed;
                TranslateOutputEmptyTitle.Text = "已停止翻译";
                TranslateOutputEmptyDesc.Text = "未生成译文，可调整后重新点击「翻译」。";
                TranslateOutputEmpty.Visibility = Visibility.Visible;
                TranslateOutputMetaBadge.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            if (_isClosing || generation != _translateTextGeneration) return;
            AppLog.Error("TranslateTextAsync", ex);
            sw.Stop();
            TranslateTextProgress.Visibility = Visibility.Collapsed;
            string partial;
            lock (_translateTextLock) partial = _translateTextBuffer.ToString().Trim();
            if (partial.Length > 0)
            {
                TranslateOutputText.Text = partial;
                TranslateOutputText.Visibility = Visibility.Visible;
                TranslateCopyButton.Visibility = Visibility.Visible;
                TranslateOutputMetaText.Text = $"{DirectionLabel(direction)} · 翻译中断";
            }
            else
            {
                TranslateOutputText.Visibility = Visibility.Collapsed;
                TranslateOutputEmpty.Visibility = Visibility.Collapsed;
                TranslateOutputMetaBadge.Visibility = Visibility.Collapsed;
            }
            ShowTranslateTextNotice("翻译失败：" + ex.Message);
        }
        finally
        {
            if (generation == _translateTextGeneration)
            {
                _translateTextBusy = false;
                if (!_isClosing)
                {
                    TranslateTextProgress.Visibility = Visibility.Collapsed;
                    UpdateTranslateBusyUi();
                }
            }
        }
    }

    private void RefreshTranslateTextOutput(int generation)
    {
        if (_isClosing || generation != _translateTextGeneration || !_translateTextBusy) return;
        string snapshot;
        lock (_translateTextLock) snapshot = _translateTextBuffer.ToString();
        bool stickToBottom = TranslateOutputScroll.ScrollableHeight <= 1
                             || TranslateOutputScroll.ScrollableHeight - TranslateOutputScroll.VerticalOffset < 28;
        TranslateOutputEmpty.Visibility = Visibility.Collapsed;
        TranslateOutputText.Visibility = snapshot.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TranslateOutputText.Text = snapshot;
        if (snapshot.Length > 0) TranslateCopyButton.Visibility = Visibility.Visible;
        if (stickToBottom && snapshot.Length > 0)
        {
            TranslateOutputScroll.UpdateLayout();
            TranslateOutputScroll.ScrollToEnd();
        }
    }

    private void FinishTranslateTextSuccess(string source, string text, TranslateDirection direction, string modelName, Stopwatch sw, bool fromCache)
    {
        sw.Stop();
        TranslateTextProgress.Visibility = Visibility.Collapsed;
        TranslateTextNotice.Visibility = Visibility.Collapsed;
        TranslateOutputEmpty.Visibility = Visibility.Collapsed;
        TranslateOutputText.Visibility = Visibility.Visible;
        TranslateOutputText.Text = text;
        TranslateCopyButton.Visibility = Visibility.Visible;
        TranslateOutputMetaBadge.Visibility = Visibility.Visible;
        string kind = TranslationService.LooksLikeTerm(source) ? "术语 · " : "";
        TranslateOutputMetaText.Text = fromCache
            ? $"{kind}{DirectionLabel(direction)} · {text.Length:N0} 字 · 来自缓存"
            : $"{kind}{DirectionLabel(direction)} · {text.Length:N0} 字 · 用时 {FormatRagElapsed(sw.ElapsedMilliseconds)}";
        TranslateOutputMetaText.ToolTip = string.IsNullOrWhiteSpace(modelName) ? null : "翻译模型：" + modelName;
        TranslateOutputScroll.ScrollToTop();

        // 记录本次成功的文本译文并同步到译文库（供全文搜索索引）
        _translateLastTextSource = source;
        _translateLastTextTranslation = text;
        _translateLastTextDirection = direction;
        _translateLastTextModel = modelName ?? "";
        SaveCurrentTextTranslationToLibrary();
    }

    // ===================== 划词翻译（全局热键 + 浮窗） =====================

    private TranslationPopupWindow EnsureTranslatePopup()
    {
        _translatePopup ??= new TranslationPopupWindow();
        return _translatePopup;
    }

    private static bool TryGetClipboardText(out string text)
    {
        text = "";
        try
        {
            if (!Clipboard.ContainsText()) return false;
            text = Clipboard.GetText() ?? "";
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 划词翻译入口：模拟 Ctrl+C 读取前台窗口的选中文字（读取后恢复原剪贴板文本），
    /// 在光标旁的不抢焦点浮窗里流式显示译文。单词 / 术语自动使用术语提示词。
    /// </summary>
    private async Task TranslateSelectionFromHotkeyAsync()
    {
        if (_isClosing || !_translateInitialized) return;
        if (_translatePopupCopying) return;

        var popup = EnsureTranslatePopup();
        string hotkeyName = HotkeyNames.Describe(_settings.Hotkeys.GetBinding(HotkeyKind.TranslateSelection));
        string footer = $"选中文字后按 {hotkeyName} 可再次翻译 · 点击别处自动收起";

        _translatePopupCopying = true;
        try
        {
            // 先弹出小窗提示正在读取，不激活窗口，原文档中的选中文字保持不动
            popup.Prepare("划词翻译", "正在读取选中的文字…", footer);
            popup.ShowNearCursor();

            // 组合键（如 Ctrl+Shift+H）触发时用户可能还没松开修饰键；等快捷键松开后再模拟 Ctrl+C，
            // 否则 Shift/Alt 会混入复制组合键（变成 Ctrl+Shift+C 等）导致读取失败
            await WaitForHotkeyKeysReleasedAsync();
            if (_isClosing) return;

            // 记录剪贴板原有文本（读取完成后恢复；原本为空则清空）
            bool hadText = TryGetClipboardText(out string clipboardTextBefore);
            bool clipboardWasEmpty = false;
            if (!hadText)
            {
                try
                {
                    clipboardWasEmpty = !Clipboard.ContainsImage() && !Clipboard.ContainsFileDropList()
                                        && !Clipboard.ContainsAudio() && !Clipboard.ContainsData(DataFormats.Text);
                }
                catch
                {
                    // 忽略：剪贴板暂时被占用时按「未知」处理
                }
            }
            uint sequenceBefore = NativeMethods.GetClipboardSequenceNumber();

            try
            {
                _simulator.Key(0x11, 0, false, true);   // Ctrl 按下
                _simulator.Key(0x43, 0, false, true);   // C 按下
                _simulator.Key(0x43, 0, false, false);  // C 抬起
                _simulator.Key(0x11, 0, false, false);  // Ctrl 抬起
            }
            catch (Exception ex)
            {
                popup.ShowNotice("无法读取选中的文字：" + ex.Message, isError: true);
                return;
            }

            string? selected = null;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 650)
            {
                await Task.Delay(35);
                if (_isClosing) return;
                if (NativeMethods.GetClipboardSequenceNumber() == sequenceBefore) continue;
                if (TryGetClipboardText(out string copied))
                {
                    selected = copied;
                    break;
                }
            }

            // 恢复原剪贴板文本
            try
            {
                if (hadText) Clipboard.SetText(clipboardTextBefore ?? "");
                else if (clipboardWasEmpty) Clipboard.Clear();
            }
            catch
            {
                // 恢复失败不影响翻译
            }

            selected = NormalizeSelection(selected);
            if (selected.Length == 0)
            {
                popup.Prepare("划词翻译", "", footer);
                popup.ShowNearCursor();
                popup.ShowNotice($"没有读取到选中的文字。请先在文档中选中要翻译的单词、短语或段落，再按 {hotkeyName}。", isError: false);
                return;
            }

            bool truncated = selected.Length > MaxSelectionChars;
            if (truncated) selected = selected[..MaxSelectionChars].TrimEnd();
            _translatePopupCopying = false; // 进入翻译阶段，允许新的划词请求打断当前翻译
            await TranslatePopupTextAsync(selected, truncated, hotkeyName);
        }
        finally
        {
            _translatePopupCopying = false;
        }
    }

    /// <summary>等待划词快捷键（含 Ctrl / Alt / Shift / Win 与主键）全部松开，最长约 700 ms。</summary>
    private async Task WaitForHotkeyKeysReleasedAsync()
    {
        int mainVk = _settings.Hotkeys.GetBinding(HotkeyKind.TranslateSelection).VirtualKey;
        int[] keys = { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, mainVk };
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 700 && AnyKeyDown(keys))
            await Task.Delay(15);
    }

    private static bool AnyKeyDown(int[] virtualKeys)
    {
        foreach (int vk in virtualKeys)
        {
            if ((NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0) return true;
        }
        return false;
    }

    /// <summary>整理选中的文字：统一换行、折叠行内空白、压缩多余空行。</summary>
    private static string NormalizeSelection(string? text)
    {
        string s = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        if (s.Length == 0) return "";
        var sb = new StringBuilder(s.Length);
        bool pendingSpace = false;
        bool pendingNewline = false;
        foreach (char c in s)
        {
            if (c == '\n')
            {
                if (sb.Length > 0) pendingNewline = true;
                pendingSpace = false;
                continue;
            }
            if (char.IsWhiteSpace(c) || c == '\u00A0')
            {
                if (sb.Length > 0) pendingSpace = true;
                continue;
            }
            if (pendingNewline)
            {
                sb.Append('\n');
                pendingNewline = false;
            }
            else if (pendingSpace)
            {
                sb.Append(' ');
            }
            pendingSpace = false;
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private async Task TranslatePopupTextAsync(string original, bool truncated, string hotkeyName)
    {
        var popup = EnsureTranslatePopup();
        var settings = _settings.Translate.Clone();
        var model = _settings.Rag.Clone();
        var direction = LanguageDetector.Resolve(settings.Direction, original);
        bool term = TranslationService.LooksLikeTerm(original);
        popup.SetMeta($"{(term ? "术语" : "段落")} · {DirectionLabel(direction)}");
        popup.SetOriginal(original, truncated);

        if (!model.HasChatModel)
        {
            popup.ShowNotice("尚未配置翻译模型：请打开 ClickFlow 主窗口的「中英互译」页面，在右侧「模型设置…」中填写接口地址、API Key 与对话模型。", isError: true);
            return;
        }

        _translatePopupCts?.Cancel();
        _translatePopupCts?.Dispose();
        _translatePopupCts = CancellationTokenSource.CreateLinkedTokenSource(_translateLifetimeCts?.Token ?? CancellationToken.None);
        var token = _translatePopupCts.Token;
        int generation = ++_translatePopupGeneration;
        popup.SetStatus(term ? "正在查询术语译名…" : "正在翻译…");

        string cacheKey = TranslationCache.MakeKey(model.ChatModel, direction, settings.Domain, original);
        if (settings.UseCache && _translateCache != null && _translateCache.TryGet(cacheKey, out string cached) && !string.IsNullOrWhiteSpace(cached))
        {
            if (!term) SavePopupTranslationToLibrary(original, cached, direction, model.ChatModel);
            popup.ShowResult(cached, "来自缓存");
            return;
        }

        var sw = Stopwatch.StartNew();
        var buffer = new StringBuilder();
        var gate = new object();
        long lastTick = -1000;
        // 流式更新以 Background 优先级排队；最终结果展示后必须拦住尚未执行的旧快照，避免把完整译文覆盖成较早的片段
        bool finished = false;
        void OnDelta(string delta)
        {
            if (string.IsNullOrEmpty(delta)) return;
            lock (gate) buffer.Append(delta);
            long now = sw.ElapsedMilliseconds;
            if (lastTick >= 0 && now - lastTick < 70) return;
            lastTick = now;
            string snapshot;
            lock (gate) snapshot = buffer.ToString();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (finished || _isClosing || generation != _translatePopupGeneration || token.IsCancellationRequested) return;
                popup.SetStreaming(snapshot);
            }), DispatcherPriority.Background);
        }

        try
        {
            string translation = await Task.Run(
                () => _translator.TranslateAsync(original, direction, model, settings.Domain, _ragApi, OnDelta, token), token);
            finished = true;
            if (_isClosing || generation != _translatePopupGeneration) return;
            sw.Stop();
            if (string.IsNullOrWhiteSpace(translation))
            {
                popup.ShowNotice("模型没有返回译文，请稍后重试。", isError: true);
                return;
            }
            if (settings.UseCache && _translateCache != null) _translateCache.Set(cacheKey, translation);
            if (!term) SavePopupTranslationToLibrary(original, translation, direction, model.ChatModel);
            popup.ShowResult(translation, $"用时 {FormatRagElapsed(sw.ElapsedMilliseconds)}");
        }
        catch (OperationCanceledException)
        {
            finished = true;
            // 被新的划词请求或程序退出取消：新请求已经刷新浮窗内容
        }
        catch (Exception ex)
        {
            finished = true;
            if (_isClosing || generation != _translatePopupGeneration) return;
            AppLog.Error("TranslatePopupTextAsync", ex);
            popup.ShowNotice("翻译失败：" + ex.Message, isError: true);
        }
    }
}
