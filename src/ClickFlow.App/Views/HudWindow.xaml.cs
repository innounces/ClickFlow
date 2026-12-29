using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ClickFlow.App.Native;

namespace ClickFlow.App.Views;

/// <summary>顶部悬浮状态条：置顶、不抢焦点、鼠标穿透，在录制/回放/连点期间显示实时状态。</summary>
public partial class HudWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    public HudWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int style = NativeMethods.GetWindowLong(hwnd, GWL_EXSTYLE);
        NativeMethods.SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }

    public void ShowStatus(string title, string detail, string hint, Color accent)
    {
        TitleText.Text = title;
        DetailText.Text = detail;
        HintText.Text = hint;
        HintText.Visibility = string.IsNullOrEmpty(hint) ? Visibility.Collapsed : Visibility.Visible;
        Dot.Fill = new SolidColorBrush(accent);

        if (!IsVisible)
            Show();

        UpdateLayout();
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + Math.Max(0, (workArea.Width - ActualWidth) / 2.0);
        Top = workArea.Top - 6;
    }

    public void HideHud()
    {
        if (IsVisible) Hide();
    }
}
