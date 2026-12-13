using System.Windows;
using System.Windows.Threading;

namespace WinDesk.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);
    }

    private void OnUnhandled(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.ToString(), "WinDesk 未处理异常", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
