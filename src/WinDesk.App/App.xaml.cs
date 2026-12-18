using System.Windows;
using System.Windows.Threading;

namespace WinDesk.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        StartupTrace.Mark("app.onStartup");
        // 和建窗口并行：独立 STA 线程上先把桌面 / 窗口扫一遍
        StartupPrefetch.Begin((uint)Environment.ProcessId);
        if (Environment.GetEnvironmentVariable("WINDESK_SOFT") == "1")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);
        StartupTrace.Mark("app.afterBase");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        StartupTrace.Flush();
        base.OnExit(e);
    }

    private void OnUnhandled(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.ToString(), "WinDesk 未处理异常", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
