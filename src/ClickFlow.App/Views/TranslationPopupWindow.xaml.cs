using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ClickFlow.App.Native;

namespace ClickFlow.App.Views;

/// <summary>
/// 划词翻译浮窗：置顶、不抢焦点（ShowActivated=False），在光标附近显示选中文字的译文。
/// 复用同一个窗口实例；关闭按钮或失去焦点时隐藏，真正退出时调用 <see cref="ForceClose"/>。
/// </summary>
public partial class TranslationPopupWindow : Window
{
    private bool _allowClose;

    public TranslationPopupWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) => { if (!_allowClose) Hide(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Hide();
                e.Handled = true;
            }
        };
    }

    /// <summary>重置为「读取 / 翻译中」状态（原文与译文暂时隐藏）。</summary>
    public void Prepare(string metaText, string status, string footerHint)
    {
        MetaBadgeText.Text = metaText;
        MetaBadge.Visibility = string.IsNullOrEmpty(metaText) ? Visibility.Collapsed : Visibility.Visible;
        OriginalPanel.Visibility = Visibility.Collapsed;
        OriginalText.Text = "";
        OriginalText.ToolTip = null;
        ResultMetaText.Text = "";
        StatusText.Text = status;
        StatusText.Visibility = Visibility.Visible;
        ResultScroll.Visibility = Visibility.Collapsed;
        TranslationText.Text = "";
        NoticeBorder.Visibility = Visibility.Collapsed;
        NoticeText.Text = "";
        CopyButton.Visibility = Visibility.Collapsed;
        CopyButtonText.Text = "复制译文";
        FooterHintText.Text = footerHint;
        FooterHintText.ToolTip = footerHint;
    }

    public void SetMeta(string metaText)
    {
        MetaBadgeText.Text = metaText;
        MetaBadge.Visibility = string.IsNullOrEmpty(metaText) ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetOriginal(string original, bool truncated)
    {
        OriginalText.Text = original;
        OriginalText.ToolTip = original;
        OriginalLabelText.Text = truncated ? "原文 · 已截取前 3000 字" : "原文";
        OriginalPanel.Visibility = Visibility.Visible;
    }

    public void SetStatus(string status)
    {
        StatusText.Text = status;
        StatusText.Visibility = Visibility.Visible;
    }

    /// <summary>流式更新当前译文；仅在结果区已显示时生效。</summary>
    public void SetStreaming(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        bool stick = ResultScroll.Visibility != Visibility.Visible || ResultScroll.ScrollableHeight <= 1
                     || ResultScroll.ScrollableHeight - ResultScroll.VerticalOffset < 24;
        StatusText.Visibility = Visibility.Collapsed;
        ResultScroll.Visibility = Visibility.Visible;
        TranslationText.Text = text;
        UpdateCopyVisibility();
        if (stick)
        {
            ResultScroll.UpdateLayout();
            ResultScroll.ScrollToEnd();
        }
    }

    public void ShowResult(string translation, string metaText)
    {
        StatusText.Visibility = Visibility.Collapsed;
        ResultScroll.Visibility = Visibility.Visible;
        TranslationText.Text = translation ?? "";
        ResultMetaText.Text = metaText ?? "";
        NoticeBorder.Visibility = Visibility.Collapsed;
        CopyButtonText.Text = "复制译文";
        ResultScroll.ScrollToTop();
        UpdateCopyVisibility();
    }

    public void ShowNotice(string message, bool isError)
    {
        NoticeText.Text = message;
        NoticeBorder.Background = Freeze(isError ? "#FEF2F2" : "#FFF7ED");
        NoticeBorder.BorderBrush = Freeze(isError ? "#FECACA" : "#FED7AA");
        NoticeText.Foreground = Freeze(isError ? "#B91C1C" : "#9A3412");
        NoticeBorder.Visibility = Visibility.Visible;
        StatusText.Visibility = Visibility.Collapsed;
        bool hasStreamed = ResultScroll.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(TranslationText.Text);
        if (!hasStreamed) ResultScroll.Visibility = Visibility.Collapsed;
        UpdateCopyVisibility();
    }

    /// <summary>把浮窗移动到鼠标光标附近，并限制在当前虚拟桌面范围内。窗口未显示时先显示（不激活）。</summary>
    public void ShowNearCursor()
    {
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }
        UpdateLayout();

        if (NativeMethods.GetCursorPos(out NativeMethods.POINT pt))
        {
            Point cursor = new(pt.X, pt.Y);
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null)
                cursor = source.CompositionTarget.TransformFromDevice.Transform(cursor);

            double width = ActualWidth > 0 ? ActualWidth : Width;
            double height = ActualHeight > 0 ? ActualHeight : 220;
            double left = cursor.X + 18;
            double top = cursor.Y + 22;
            double virtualLeft = SystemParameters.VirtualScreenLeft;
            double virtualTop = SystemParameters.VirtualScreenTop;
            double virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
            double virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

            if (left + width > virtualRight - 8) left = cursor.X - width - 14;
            if (left < virtualLeft + 8) left = virtualLeft + 8;
            if (top + height > virtualBottom - 8) top = cursor.Y - height - 12;
            if (top < virtualTop + 8) top = virtualTop + 8;

            Left = left;
            Top = top;
        }
        Opacity = 1;
    }

    /// <summary>判断屏幕物理像素坐标是否落在浮窗范围内（用于点击浮窗外部时自动收起）。</summary>
    public bool ContainsScreenPoint(int screenX, int screenY)
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return false;
            if (!NativeMethods.GetWindowRect(hwnd, out NativeMethods.RECT rect)) return false;
            return screenX >= rect.Left && screenX <= rect.Right && screenY >= rect.Top && screenY <= rect.Bottom;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>真正关闭窗口（程序退出时使用）；平时点击关闭只隐藏。</summary>
    public void ForceClose()
    {
        _allowClose = true;
        try { Close(); } catch { /* 忽略 */ }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    private void UpdateCopyVisibility()
    {
        bool has = ResultScroll.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(TranslationText.Text);
        CopyButton.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        string text = TranslationText.Text ?? "";
        if (text.Trim().Length == 0) return;
        try
        {
            Clipboard.SetText(text);
            CopyButtonText.Text = "已复制";
        }
        catch
        {
            CopyButtonText.Text = "复制失败";
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
