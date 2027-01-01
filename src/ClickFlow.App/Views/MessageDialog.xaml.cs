using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ClickFlow.App.Views;

/// <summary>三选一对话框的返回结果：主按钮 / 次按钮 / 取消（含 Esc、关闭窗口）。</summary>
public enum DialogChoice
{
    Primary,
    Secondary,
    Cancel
}

public partial class MessageDialog : Window
{
    private bool _secondaryChosen;

    public MessageDialog()
    {
        InitializeComponent();
    }

    /// <summary>两按钮确认框：primaryText 为主按钮，secondaryText 为取消按钮文字（为 null 时只显示主按钮）。返回是否点击了主按钮。</summary>
    public static bool Show(
        Window? owner,
        string title,
        string message,
        string primaryText = "确定",
        string? secondaryText = null,
        bool danger = false,
        bool warning = false)
    {
        return RunDialog(owner, title, message, primaryText, choiceText: null, cancelText: secondaryText, danger, warning) == DialogChoice.Primary;
    }

    /// <summary>最多三按钮的选择框：primary 为主按钮，secondaryText 为中间按钮（可为 null），cancelText 为取消按钮（默认「取消」）。</summary>
    public static DialogChoice ShowChoice(
        Window? owner,
        string title,
        string message,
        string primaryText,
        string? secondaryText = null,
        string? cancelText = "取消",
        bool danger = false,
        bool warning = false)
    {
        string? effectiveCancel = secondaryText != null ? (cancelText ?? "取消") : cancelText;
        return RunDialog(owner, title, message, primaryText, choiceText: secondaryText, cancelText: effectiveCancel, danger, warning);
    }

    private static DialogChoice RunDialog(
        Window? owner,
        string title,
        string message,
        string primaryText,
        string? choiceText,
        string? cancelText,
        bool danger,
        bool warning)
    {
        var dialog = new MessageDialog();
        dialog.Title = title;
        dialog.TitleText.Text = title;
        dialog.MessageText.Text = message;
        dialog.ConfirmButton.Content = primaryText;
        dialog.ConfirmButton.Style = (Style)dialog.FindResource(danger ? "RecordButtonStyle" : "PrimaryButtonStyle");

        if (choiceText == null)
        {
            dialog.ChoiceButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            dialog.ChoiceButton.Content = choiceText;
            dialog.ChoiceButton.Visibility = Visibility.Visible;
        }

        if (cancelText == null)
        {
            dialog.CancelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            dialog.CancelButton.Content = cancelText;
        }

        if (warning || danger)
        {
            dialog.IconBadge.Background = new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2));
            dialog.IconPath.Fill = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
            dialog.IconPath.Data = (Geometry)dialog.FindResource("IconWarning");
        }
        else
        {
            dialog.IconBadge.Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xFF));
            dialog.IconPath.Fill = new SolidColorBrush(Color.FromRgb(0x3B, 0x5B, 0xFF));
            dialog.IconPath.Data = (Geometry)dialog.FindResource("IconInfo");
        }

        if (owner != null && owner.IsVisible)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        bool? result = dialog.ShowDialog();
        if (result == true) return DialogChoice.Primary;
        return dialog._secondaryChosen ? DialogChoice.Secondary : DialogChoice.Cancel;
    }

    public static void ShowError(Window? owner, string title, string message)
    {
        Show(owner, title, message, primaryText: "知道了", secondaryText: null, danger: false, warning: true);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void Choice_Click(object sender, RoutedEventArgs e)
    {
        _secondaryChosen = true;
        DialogResult = false;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            DialogResult = true;
            e.Handled = true;
        }
    }
}
