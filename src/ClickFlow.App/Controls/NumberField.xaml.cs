using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ClickFlow.App.Controls;

/// <summary>
/// 带校验、步进按钮与单位的数值输入框。
/// 输入过程中静默校验；失去焦点/回车/调用 Commit() 时正式提交并显示红色错误边框。
/// </summary>
public partial class NumberField : UserControl
{
    private static readonly Brush NormalBorder = Freeze("#DCE3EE");
    private static readonly Brush ErrorBorder = Freeze("#EF4444");
    private static readonly Brush FocusBorder = Freeze("#3B5BFF");
    private static readonly Brush NormalBackground = Freeze("#F8FAFC");
    private static readonly Brush ErrorBackground = Freeze("#FEF2F2");
    private static readonly Brush FocusBackground = Freeze("#FFFFFF");

    private double _value;
    private string _prefix = string.Empty;
    private string _unit = string.Empty;
    private bool _showSpinButtons = true;
    private bool _loaded;
    private bool _suppressTextChanged;
    private bool _showError;
    private bool _focused;

    public NumberField()
    {
        InitializeComponent();
        ApplyAffixes();
        ApplySpinButtons();
    }

    public event EventHandler? ValueChanged;

    public double Minimum { get; set; } = 0;
    public double Maximum { get; set; } = 100;
    public double Step { get; set; } = 1;
    public int Decimals { get; set; }

    public string Prefix
    {
        get => _prefix;
        set
        {
            _prefix = value ?? string.Empty;
            ApplyAffixes();
        }
    }

    /// <summary>是否显示右侧的 − / + 步进按钮（坐标等较窄的输入框可隐藏，仍支持上下方向键）。</summary>
    public bool ShowSpinButtons
    {
        get => _showSpinButtons;
        set
        {
            _showSpinButtons = value;
            ApplySpinButtons();
        }
    }

    public string Unit
    {
        get => _unit;
        set
        {
            _unit = value ?? string.Empty;
            ApplyAffixes();
        }
    }

    public double Value
    {
        get => _value;
        set
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return;
            _value = Clamp(value);
            if (_loaded) DisplayValue(_value);
        }
    }

    public bool IsValid { get; private set; } = true;

    public string ErrorMessage { get; private set; } = string.Empty;

    public void SetValue(double value, bool raiseEvent = true)
    {
        double clamped = Clamp(Math.Round(value, Decimals));
        bool changed = Math.Abs(clamped - _value) > 1e-9;
        _value = clamped;
        _showError = false;
        IsValid = true;
        ErrorMessage = string.Empty;
        DisplayValue(_value);
        UpdateBorder();
        if (changed && raiseEvent)
            ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Commit()
    {
        if (TryParseCurrent(out double parsed, out string error))
        {
            bool changed = Math.Abs(parsed - _value) > 1e-9;
            _value = parsed;
            _showError = false;
            IsValid = true;
            ErrorMessage = string.Empty;
            DisplayValue(_value);
            UpdateBorder();
            if (changed)
                ValueChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        _showError = true;
        IsValid = false;
        ErrorMessage = error;
        UpdateBorder();
        return false;
    }

    public bool TryGetValue(out double value, out string error)
    {
        if (TryParseCurrent(out value, out error))
            return true;
        _showError = true;
        IsValid = false;
        ErrorMessage = error;
        UpdateBorder();
        return false;
    }

    private void ApplySpinButtons()
    {
        if (DownButton == null || UpButton == null || DownColumn == null || UpColumn == null) return;
        var visibility = _showSpinButtons ? Visibility.Visible : Visibility.Collapsed;
        DownButton.Visibility = visibility;
        UpButton.Visibility = visibility;
        DownColumn.Width = new GridLength(_showSpinButtons ? 22 : 0);
        UpColumn.Width = new GridLength(_showSpinButtons ? 22 : 0);
    }

    private void ApplyAffixes()
    {
        if (PrefixText == null || UnitText == null) return;
        PrefixText.Text = _prefix;
        PrefixText.Visibility = string.IsNullOrEmpty(_prefix) ? Visibility.Collapsed : Visibility.Visible;
        UnitText.Text = _unit;
        UnitText.Visibility = string.IsNullOrEmpty(_unit) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void DisplayValue(double value)
    {
        _suppressTextChanged = true;
        Input.Text = Format(value);
        _suppressTextChanged = false;
    }

    private string Format(double value)
    {
        string fmt = Decimals <= 0 ? "0" : "0." + new string('#', Decimals);
        return Math.Round(value, Decimals).ToString(fmt, CultureInfo.InvariantCulture);
    }

    private double Clamp(double value)
    {
        if (value < Minimum) return Minimum;
        if (value > Maximum) return Maximum;
        return value;
    }

    private bool TryParseCurrent(out double value, out string error)
    {
        value = 0;
        string raw = (Input.Text ?? string.Empty).Trim().Replace('，', '.').Replace(',', '.');
        if (raw.Length == 0)
        {
            error = "请输入数值";
            return false;
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ||
            double.IsNaN(parsed) || double.IsInfinity(parsed))
        {
            error = "请输入有效数字";
            return false;
        }

        if (Decimals <= 0 && Math.Abs(parsed - Math.Round(parsed)) > 1e-9)
        {
            error = "请输入整数";
            return false;
        }

        parsed = Math.Round(parsed, Decimals);
        if (parsed < Minimum - 1e-9 || parsed > Maximum + 1e-9)
        {
            error = $"需在 {Format(Minimum)}–{Format(Maximum)} 之间";
            return false;
        }

        value = Math.Min(Maximum, Math.Max(Minimum, parsed));
        error = string.Empty;
        return true;
    }

    private void UpdateBorder()
    {
        if (Root == null) return;
        if (_focused)
        {
            Root.BorderBrush = _showError && !IsValid ? ErrorBorder : FocusBorder;
            Root.Background = _showError && !IsValid ? ErrorBackground : FocusBackground;
        }
        else if (_showError && !IsValid)
        {
            Root.BorderBrush = ErrorBorder;
            Root.Background = ErrorBackground;
        }
        else
        {
            Root.BorderBrush = NormalBorder;
            Root.Background = NormalBackground;
        }
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextChanged) return;
        bool ok = TryParseCurrent(out _, out string error);
        IsValid = ok;
        ErrorMessage = ok ? string.Empty : error;
        if (ok) _showError = false;
        UpdateBorder();
    }

    private void Input_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _focused = true;
        UpdateBorder();
        Input.SelectAll();
    }

    private void Input_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _focused = false;
        if (_loaded) Commit();
        else UpdateBorder();
    }

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Commit();
            Input.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DisplayValue(_value);
            _showError = false;
            IsValid = true;
            ErrorMessage = string.Empty;
            UpdateBorder();
            Input.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            Spin(Step);
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            Spin(-Step);
            e.Handled = true;
        }
    }

    private void Input_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Input.IsKeyboardFocused) return;
        Spin(e.Delta > 0 ? Step : -Step);
        e.Handled = true;
    }

    private void Down_Click(object sender, RoutedEventArgs e) => Spin(-Step);

    private void Up_Click(object sender, RoutedEventArgs e) => Spin(Step);

    private void Spin(double delta)
    {
        double baseValue = TryParseCurrent(out double parsed, out _) ? parsed : _value;
        SetValue(baseValue + delta, raiseEvent: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        DisplayValue(_value);
        IsValid = TryParseCurrent(out _, out _);
        UpdateBorder();
    }

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        Loaded += OnLoaded;
    }
}
