using System.Diagnostics;
using System.Text;

namespace WinDesk.Interop;

/// <summary>一个顶层窗口的描述。</summary>
public sealed record WindowInfo(
    IntPtr Handle,
    string Title,
    string ClassName,
    string ProcessName,
    uint ProcessId,
    bool IsMinimized);

/// <summary>
/// 枚举所有虚拟桌面上的顶层窗口。
/// 关键点：被切到别的桌面的窗口依旧被 EnumWindows 返回（只是被 DWM cloaked），
/// 所以"看得到别的桌面有哪些窗口"这件事本身不需要切换桌面。
/// </summary>
public static class WindowEnumerator
{
    private static readonly HashSet<string> SkipClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow", "ApplicationFrameInputSinkWindow",
        "Windows.Internal.Shell.TabProxyWindow", "XamlExplorerHostIslandWindow",
        "MultitaskingViewFrame", "ForegroundStaging", "TaskListThumbnailWnd",
        "MSCTFIME UI", "IME", "SysShadow", "tooltips_class32",
        "#32768", "Dwm", "DropShadow",
    };

    /// <summary>
    /// 枚举所有窗口并附带其虚拟桌面 GUID。desktopId 为 Guid.Empty 表示不属于任何虚拟桌面（已丢弃）。
    /// </summary>
    public static List<(WindowInfo Info, Guid DesktopId)> Enumerate(VirtualDesktopService vd, uint excludePid = 0)
    {
        var result = new List<(WindowInfo, Guid)>();
        var procs = new Dictionary<uint, string>();

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;
            if (NativeMethods.GetWindowTextLength(hwnd) == 0) return true;

            var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            var style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE).ToInt64();
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0 && (exStyle & NativeMethods.WS_EX_APPWINDOW) == 0)
                return true;

            var cls = GetClass(hwnd);
            if (SkipClasses.Contains(cls)) return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == excludePid || pid == 0) return true;

            var desktopId = vd.GetWindowDesktopId(hwnd);
            if (desktopId == Guid.Empty) return true;   // 不属于任何虚拟桌面

            var title = GetTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            if (!procs.TryGetValue(pid, out var pname))
            {
                try { pname = Process.GetProcessById((int)pid).ProcessName; }
                catch { pname = "unknown"; }
                procs[pid] = pname;
            }

            var minimized = NativeMethods.IsIconic(hwnd);
            result.Add((new WindowInfo(hwnd, title, cls, pname, pid, minimized), desktopId));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    public static string GetTitle(IntPtr hwnd)
    {
        var len = NativeMethods.GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 2);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string GetClass(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>激活窗口：最小化则还原，然后前置。</summary>
    public static bool Activate(IntPtr hwnd)
    {
        if (!NativeMethods.IsWindow(hwnd)) return false;
        if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
        return NativeMethods.SetForegroundWindow(hwnd);
    }

    public static void Close(IntPtr hwnd)
    {
        if (NativeMethods.IsWindow(hwnd)) NativeMethods.SendMessage(hwnd, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero);
    }

    public static void Minimize(IntPtr hwnd)
    {
        if (NativeMethods.IsWindow(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.SW_MINIMIZE);
    }

    /// <summary>取窗口图标（不依赖 System.Drawing）。</summary>
    public static IntPtr GetWindowIcon(IntPtr hwnd)
    {
        // 用带超时的 SendMessageTimeout，别被一个不响应的窗口把 UI 线程卡死
        if (NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETICON, NativeMethods.ICON_BIG, IntPtr.Zero,
                NativeMethods.SMTO_ABORTIFHUNG, 80, out var result) != IntPtr.Zero && result != IntPtr.Zero)
            return result;
        var h = NativeMethods.GetClassLongPtr(hwnd, NativeMethods.GCLP_HICON);
        return h;
    }
}
