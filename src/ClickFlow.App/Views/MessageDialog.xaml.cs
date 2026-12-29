using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ClickFlow.App.Views;

public partial class MessageDialog : Window
{
    public MessageDialog()
    {
        InitializeComponent();
    }

    public static bool Show(
        Window? owner,
        string title,
        string message,
        string primaryText = "确定",
        string? secondaryText = null,
        bool danger = false,
        bool warning = false)
    {
        var dialog = new MessageDialog();
        dialog.Title = title;
        dialog.TitleText.Text = title;
        dialog.MessageText.Text = message;
        dialog.ConfirmButton.Content = primaryText;
        dialog.ConfirmButton.Style = (Style)dialog.FindResource(danger ? "RecordButtonStyle" : "PrimaryButtonStyle");
        if (secondaryText == null)
        {
            dialog.CancelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            dialog.CancelButton.Content = secondaryText;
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

        return dialog.ShowDialog() == true;
    }

    public static void ShowError(Window? owner, string title, string message)
    {
        Show(owner, title, message, primaryText: "知道了", secondaryText: null, danger: false, warning: true);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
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
