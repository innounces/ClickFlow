using System.Threading;
using System.Windows;
using System.Windows.Threading;
using ClickFlow.App.Native;

namespace ClickFlow.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private bool _timerPeriodSet;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 旧版 Office 解析子进程（由全文索引用 LegacyOfficeExtractor 启动）：不显示窗口、不占用单实例互斥量
        if (e.Args.Length >= 1 && string.Equals(e.Args[0], LegacyOfficeExtractor.CommandSwitch, StringComparison.OrdinalIgnoreCase))
        {
            int exitCode = e.Args.Length >= 3 ? LegacyOfficeExtractor.RunChild(e.Args[1], e.Args[2]) : 2;
            Shutdown(exitCode);
            return;
        }

        _singleInstanceMutex = new Mutex(true, @"Local\ClickFlow.SingleInstance", out _ownsMutex);
        if (!_ownsMutex)
        {
            MessageBox.Show("ClickFlow 已经在运行中，请切换到已打开的窗口。", "ClickFlow",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // 提高系统定时器分辨率，保证连点/回放节奏稳定（Win10 2004+ 每进程生效）
        _timerPeriodSet = NativeMethods.TimeBeginPeriod(1) == 0;

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                AppLog.Error("UnhandledException", ex);
        };

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("DispatcherUnhandledException", e.Exception);
        e.Handled = true;
        try
        {
            MessageBox.Show(
                "操作过程中发生了未预期的错误，已记录到日志。\n\n" + e.Exception.Message,
                "ClickFlow", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch
        {
            // 忽略提示失败
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_timerPeriodSet)
        {
            NativeMethods.TimeEndPeriod(1);
            _timerPeriodSet = false;
        }
        if (_ownsMutex)
        {
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
