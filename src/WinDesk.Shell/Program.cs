namespace WinDesk.Shell;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        StartupTrace.Mark("app.onStartup");
        ApplicationConfiguration.Initialize();
        StartupTrace.Mark("app.afterBase");
        StartupPrefetch.Begin((uint)Environment.ProcessId);
        using var form = new MainForm();
        Application.Run(form);
        StartupTrace.Flush();
    }
}
