using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClickFlow.Core.Models;
using ClickFlow.Core.Rag;

namespace ClickFlow.App.Views;

/// <summary>知识库问答的模型与检索设置对话框（OpenAI 兼容接口地址、密钥、对话/向量模型、引用片段数）。</summary>
public partial class RagSettingsWindow : Window
{
    private readonly RagApiClient _api = new();
    private readonly CancellationTokenSource _cts = new();

    public RagSettingsWindow(RagSettings? current)
    {
        InitializeComponent();
        var settings = (current ?? new RagSettings()).Clone();
        ApiBaseUrlBox.Text = settings.ApiBaseUrl;
        ApiKeyBox.Password = settings.ApiKey;
        ChatModelBox.Text = settings.ChatModel;
        EmbeddingModelBox.Text = settings.EmbeddingModel;
        TopKField.SetValue(Math.Clamp(settings.TopK, RagSettings.MinTopK, RagSettings.MaxTopK), raiseEvent: false);

        Loaded += (_, _) =>
        {
            ApiBaseUrlBox.Focus();
            ApiBaseUrlBox.CaretIndex = ApiBaseUrlBox.Text.Length;
        };
        Closed += (_, _) =>
        {
            try { _cts.Cancel(); } catch { }
            try { _cts.Dispose(); } catch { }
        };
    }

    public RagSettings? ResultSettings { get; private set; }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        switch (tag)
        {
            case "deepseek":
                ApiBaseUrlBox.Text = "https://api.deepseek.com/v1";
                ChatModelBox.Text = "deepseek-chat";
                EmbeddingModelBox.Text = "";
                break;
            case "openai":
                ApiBaseUrlBox.Text = "https://api.openai.com/v1";
                ChatModelBox.Text = "gpt-4o-mini";
                EmbeddingModelBox.Text = "text-embedding-3-small";
                break;
            case "ollama":
                ApiBaseUrlBox.Text = "http://localhost:11434/v1";
                ChatModelBox.Text = "qwen2.5:7b";
                EmbeddingModelBox.Text = "";
                break;
        }
        HideMessages();
        TestResultText.Visibility = Visibility.Collapsed;
    }

    private RagSettings? ReadSettings()
    {
        if (!TopKField.TryGetValue(out double topK, out string topKError))
        {
            ShowError("引用片段数：" + topKError);
            TopKField.Focus();
            return null;
        }
        var settings = new RagSettings
        {
            ApiBaseUrl = ApiBaseUrlBox.Text ?? "",
            ApiKey = ApiKeyBox.Password ?? "",
            ChatModel = ChatModelBox.Text ?? "",
            EmbeddingModel = EmbeddingModelBox.Text ?? "",
            TopK = (int)Math.Round(topK)
        };
        settings.Normalize();
        return settings;
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        HideMessages();
        var settings = ReadSettings();
        if (settings == null) return;

        var errors = settings.Validate();
        if (errors.Count > 0)
        {
            ShowError(string.Join("\n", errors));
            return;
        }
        if (!settings.HasChatModel && !settings.HasEmbeddingModel)
        {
            ShowError("请先填写 API 地址与模型（或点击上方快速填充）。全部留空表示不使用模型，仅检索资料片段。");
            return;
        }

        TestButton.IsEnabled = false;
        TestButton.Content = "测试中…";
        TestResultText.Foreground = Freeze("#64748B");
        TestResultText.Text = "正在连接模型服务，请稍候…";
        TestResultText.Visibility = Visibility.Visible;

        var lines = new List<string>();
        bool failed = false;
        try
        {
            if (settings.HasChatModel)
            {
                try
                {
                    string reply = await _api.TestChatAsync(settings, _cts.Token);
                    lines.Add($"对话模型 {settings.ChatModel} 连接成功" + (string.IsNullOrWhiteSpace(reply) ? "" : "，返回：" + Shorten(reply.Trim(), 24)));
                }
                catch (RagApiException ex)
                {
                    failed = true;
                    lines.Add("对话模型：" + ex.Message);
                }
                catch (InvalidOperationException ex)
                {
                    failed = true;
                    lines.Add("对话模型：" + ex.Message);
                }
            }
            if (settings.HasEmbeddingModel)
            {
                try
                {
                    int dim = await _api.TestEmbeddingAsync(settings, _cts.Token);
                    lines.Add($"向量模型 {settings.EmbeddingModel} 连接成功（{dim} 维向量）");
                }
                catch (RagApiException ex)
                {
                    failed = true;
                    lines.Add("向量模型：" + ex.Message);
                }
                catch (InvalidOperationException ex)
                {
                    failed = true;
                    lines.Add("向量模型：" + ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return; // 对话框已关闭
        }
        finally
        {
            if (!_cts.IsCancellationRequested)
            {
                TestButton.IsEnabled = true;
                TestButton.Content = "测试连接";
            }
        }
        if (_cts.IsCancellationRequested) return;

        TestResultText.Text = string.Join("\n", lines);
        TestResultText.Foreground = Freeze(failed ? "#B45309" : "#047857");
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        HideMessages();
        var settings = ReadSettings();
        if (settings == null) return;
        var errors = settings.Validate();
        if (errors.Count > 0)
        {
            ShowError(string.Join("\n", errors));
            return;
        }
        ResultSettings = settings;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBorder.Visibility = Visibility.Visible;
    }

    private void HideMessages()
    {
        ErrorBorder.Visibility = Visibility.Collapsed;
        ErrorText.Text = "";
    }

    private static string Shorten(string text, int max)
    {
        string single = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length > max ? single[..max] + "…" : single;
    }

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
