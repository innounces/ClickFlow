using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClickFlow.App.Native;
using ClickFlow.Core.Models;

namespace ClickFlow.App.Views;

/// <summary>
/// 偏好设置对话框：自定义全局快捷键（任意按键与 Ctrl / Alt / Shift 组合）与运行行为。
/// 捕获时直接按键盘：只按修饰键会等待主键，按 Esc 取消。
/// </summary>
public partial class SettingsWindow : Window
{
    private static readonly Brush NormalBackground = Freeze("#FFFFFF");
    private static readonly Brush NormalForeground = Freeze("#1E293B");
    private static readonly Brush NormalBorder = Freeze("#D8E0EC");
    private static readonly Brush CaptureBackground = Freeze("#EEF2FF");
    private static readonly Brush CaptureForeground = Freeze("#3B5BFF");
    private static readonly Brush CaptureBorder = Freeze("#3B5BFF");

    private HotkeySettings _hotkeys;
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
        SetButton(ClickerKeyButton, HotkeyAction.ClickerToggle, HotkeyKind.ClickerToggle);
        SetButton(RecordKeyButton, HotkeyAction.RecordToggle, HotkeyKind.RecordToggle);
        SetButton(PlaybackKeyButton, HotkeyAction.PlaybackToggle, HotkeyKind.PlaybackToggle);
        SetButton(PauseKeyButton, HotkeyAction.PauseResume, HotkeyKind.PauseResume);
        SetButton(TranslateKeyButton, HotkeyAction.TranslateSelection, HotkeyKind.TranslateSelection);
    }

    private void SetButton(Button button, HotkeyAction action, HotkeyKind kind)
    {
        bool capturing = _capturing == action;
        if (capturing)
        {
            string prefix = ModifierPrefix(Keyboard.Modifiers);
            button.Content = prefix.Length == 0 ? "请按快捷键…" : prefix + "…";
        }
        else
        {
            button.Content = HotkeyNames.Describe(_hotkeys.GetBinding(kind));
        }
        button.Background = capturing ? CaptureBackground : NormalBackground;
        button.Foreground = capturing ? CaptureForeground : NormalForeground;
        button.BorderBrush = capturing ? CaptureBorder : NormalBorder;
    }

    private static string ModifierPrefix(ModifierKeys modifiers)
    {
        var parts = new List<string>(3);
        if ((modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        return string.Join("+", parts);
    }

    private static HotkeyModifiers ToHotkeyModifiers(ModifierKeys modifiers)
    {
        var mods = HotkeyModifiers.None;
        if ((modifiers & ModifierKeys.Control) != 0) mods |= HotkeyModifiers.Control;
        if ((modifiers & ModifierKeys.Alt) != 0) mods |= HotkeyModifiers.Alt;
        if ((modifiers & ModifierKeys.Shift) != 0) mods |= HotkeyModifiers.Shift;
        return mods;
    }

    private static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

    private static HotkeyKind ToKind(HotkeyAction action) => action switch
    {
        HotkeyAction.ClickerToggle => HotkeyKind.ClickerToggle,
        HotkeyAction.RecordToggle => HotkeyKind.RecordToggle,
        HotkeyAction.PlaybackToggle => HotkeyKind.PlaybackToggle,
        HotkeyAction.PauseResume => HotkeyKind.PauseResume,
        HotkeyAction.TranslateSelection => HotkeyKind.TranslateSelection,
        _ => HotkeyKind.ClickerToggle
    };

    private void BeginCapture(HotkeyAction action)
    {
        _capturing = action;
        ClearMessages();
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

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_capturing != null) RefreshButtons();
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
            ClearMessages();
            return;
        }

        // 只按住了 Ctrl / Alt / Shift / Win 等修饰键：继续等待主键，按钮上实时显示当前修饰键
        if (IsModifierKey(key))
        {
            RefreshButtons();
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0)
        {
            ShowError("暂不支持 Win 键组合，请使用 Ctrl / Alt / Shift 搭配其它按键，或单独使用某个按键");
            return;
        }

        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (!HotkeySettings.IsBindableKey(vk))
        {
            ShowError("这个按键不能作为全局快捷键，请换一个按键");
            return;
        }

        var modifiers = ToHotkeyModifiers(Keyboard.Modifiers);
        var action = _capturing.Value;
        var conflict = FindConflict(vk, modifiers, action);
        if (conflict != null)
        {
            ShowError($"{HotkeyNames.Describe(new HotkeyBinding(vk, modifiers))} 已被「{ActionDisplayName(conflict.Value)}」占用，请换一个按键或组合");
            return;
        }

        Assign(action, new HotkeyBinding(vk, modifiers));
        _capturing = null;
        ClearMessages();
        RefreshButtons();

        if (HotkeyNames.NeedsModifierWarning(vk, modifiers))
        {
            string keyName = HotkeyNames.ForVirtualKey(vk);
            ShowWarning($"已绑定单个按键 {keyName}（未搭配 Ctrl / Alt / Shift）：按下 {keyName} 时会被 ClickFlow 拦截，其它程序收不到这个键；建议改用组合键，例如 Ctrl+{keyName}。");
        }
    }

    private HotkeyAction? FindConflict(int vk, HotkeyModifiers modifiers, HotkeyAction except)
    {
        var target = new HotkeyBinding(vk, modifiers);
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            if (action == except) continue;
            if (_hotkeys.GetBinding(ToKind(action)) == target) return action;
        }
        return null;
    }

    private void Assign(HotkeyAction action, HotkeyBinding binding)
    {
        _hotkeys.SetBinding(ToKind(action), binding);
    }

    private static string ActionDisplayName(HotkeyAction action) => action switch
    {
        HotkeyAction.ClickerToggle => "连点器启停",
        HotkeyAction.RecordToggle => "录制启停",
        HotkeyAction.PlaybackToggle => "回放启停",
        HotkeyAction.PauseResume => "暂停 / 继续",
        HotkeyAction.TranslateSelection => "划词翻译",
        _ => action.ToString()
    };

    private void ShowError(string message)
    {
        HotkeyWarnText.Visibility = Visibility.Collapsed;
        HotkeyWarnText.Text = string.Empty;
        HotkeyErrorText.Text = message;
        HotkeyErrorText.Visibility = Visibility.Visible;
    }

    private void ShowWarning(string message)
    {
        HotkeyErrorText.Visibility = Visibility.Collapsed;
        HotkeyErrorText.Text = string.Empty;
        HotkeyWarnText.Text = message;
        HotkeyWarnText.Visibility = Visibility.Visible;
    }

    private void ClearMessages()
    {
        HotkeyErrorText.Text = string.Empty;
        HotkeyErrorText.Visibility = Visibility.Collapsed;
        HotkeyWarnText.Text = string.Empty;
        HotkeyWarnText.Visibility = Visibility.Collapsed;
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _capturing = null;
        _hotkeys = HotkeySettings.Defaults();
        ClearMessages();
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
