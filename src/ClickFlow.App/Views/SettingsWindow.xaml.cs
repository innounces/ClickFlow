using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClickFlow.App.Native;
using ClickFlow.Core.Models;

namespace ClickFlow.App.Views;

public partial class SettingsWindow : Window
{
    private static readonly Brush NormalBackground = Freeze("#FFFFFF");
    private static readonly Brush NormalForeground = Freeze("#1E293B");
    private static readonly Brush NormalBorder = Freeze("#D8E0EC");
    private static readonly Brush CaptureBackground = Freeze("#EEF2FF");
    private static readonly Brush CaptureForeground = Freeze("#3B5BFF");
    private static readonly Brush CaptureBorder = Freeze("#3B5BFF");

    private readonly HotkeySettings _hotkeys;
    private HotkeyAction? _capturing;

    public SettingsWindow(AppSettings current)
    {
        InitializeComponent();
        _hotkeys = (current.Hotkeys ?? new HotkeySettings()).Clone();
        MinimizeOnStartCheck.IsChecked = current.MinimizeOnStart;
        ShowHudCheck.IsChecked = current.ShowHud;
        RefreshButtons();
        Loaded += (_, _) => Focus();
    }

    public AppSettings? ResultSettings { get; private set; }

    private void RefreshButtons()
    {
        SetButton(ClickerKeyButton, HotkeyAction.ClickerToggle, _hotkeys.ClickerToggle);
        SetButton(RecordKeyButton, HotkeyAction.RecordToggle, _hotkeys.RecordToggle);
        SetButton(PlaybackKeyButton, HotkeyAction.PlaybackToggle, _hotkeys.PlaybackToggle);
        SetButton(PauseKeyButton, HotkeyAction.PauseResume, _hotkeys.PauseResume);
    }

    private void SetButton(Button button, HotkeyAction action, int vk)
    {
        bool capturing = _capturing == action;
        button.Content = capturing ? "请按 F1–F12…" : HotkeyNames.ForVirtualKey(vk);
        button.Background = capturing ? CaptureBackground : NormalBackground;
        button.Foreground = capturing ? CaptureForeground : NormalForeground;
        button.BorderBrush = capturing ? CaptureBorder : NormalBorder;
    }

    private void BeginCapture(HotkeyAction action)
    {
        _capturing = action;
        HotkeyErrorText.Visibility = Visibility.Collapsed;
        HotkeyErrorText.Text = string.Empty;
        RefreshButtons();
    }

    private void EndCapture()
    {
        _capturing = null;
        RefreshButtons();
    }

    private void KeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<HotkeyAction>(tag, out var action))
            BeginCapture(action);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (_capturing == null)
        {
            if (key == Key.Escape)
            {
                DialogResult = false;
                e.Handled = true;
            }
            return;
        }

        e.Handled = true;
        if (key == Key.Escape)
        {
            EndCapture();
            HotkeyErrorText.Visibility = Visibility.Collapsed;
            HotkeyErrorText.Text = string.Empty;
            return;
        }

        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (!HotkeySettings.IsFunctionKey(vk))
        {
            ShowError("请按 F1–F12 功能键，按 Esc 取消");
            return;
        }

        var action = _capturing.Value;
        var conflict = FindConflict(vk, action);
        if (conflict != null)
        {
            ShowError($"{HotkeyNames.ForVirtualKey(vk)} 已被「{ActionDisplayName(conflict.Value)}」占用，请换一个按键");
            return;
        }

        Assign(action, vk);
        _capturing = null;
        HotkeyErrorText.Visibility = Visibility.Collapsed;
        RefreshButtons();
    }

    private HotkeyAction? FindConflict(int vk, HotkeyAction except)
    {
        if (except != HotkeyAction.ClickerToggle && _hotkeys.ClickerToggle == vk) return HotkeyAction.ClickerToggle;
        if (except != HotkeyAction.RecordToggle && _hotkeys.RecordToggle == vk) return HotkeyAction.RecordToggle;
        if (except != HotkeyAction.PlaybackToggle && _hotkeys.PlaybackToggle == vk) return HotkeyAction.PlaybackToggle;
        if (except != HotkeyAction.PauseResume && _hotkeys.PauseResume == vk) return HotkeyAction.PauseResume;
        return null;
    }

    private void Assign(HotkeyAction action, int vk)
    {
        switch (action)
        {
            case HotkeyAction.ClickerToggle: _hotkeys.ClickerToggle = vk; break;
            case HotkeyAction.RecordToggle: _hotkeys.RecordToggle = vk; break;
            case HotkeyAction.PlaybackToggle: _hotkeys.PlaybackToggle = vk; break;
            case HotkeyAction.PauseResume: _hotkeys.PauseResume = vk; break;
        }
    }

    private static string ActionDisplayName(HotkeyAction action) => action switch
    {
        HotkeyAction.ClickerToggle => "连点器启停",
        HotkeyAction.RecordToggle => "录制启停",
        HotkeyAction.PlaybackToggle => "回放启停",
        HotkeyAction.PauseResume => "暂停 / 继续",
        _ => action.ToString()
    };

    private void ShowError(string message)
    {
        HotkeyErrorText.Text = message;
        HotkeyErrorText.Visibility = Visibility.Visible;
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _capturing = null;
        var defaults = HotkeySettings.Defaults();
        _hotkeys.ClickerToggle = defaults.ClickerToggle;
        _hotkeys.RecordToggle = defaults.RecordToggle;
        _hotkeys.PlaybackToggle = defaults.PlaybackToggle;
        _hotkeys.PauseResume = defaults.PauseResume;
        HotkeyErrorText.Visibility = Visibility.Collapsed;
        RefreshButtons();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var errors = _hotkeys.Validate();
        if (errors.Count > 0)
        {
            ShowError(string.Join("；", errors));
            return;
        }

        ResultSettings = new AppSettings
        {
            Hotkeys = _hotkeys.Clone(),
            MinimizeOnStart = MinimizeOnStartCheck.IsChecked == true,
            ShowHud = ShowHudCheck.IsChecked == true
        };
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

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
