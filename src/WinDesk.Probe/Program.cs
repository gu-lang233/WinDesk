using System.Diagnostics;
using System.Runtime.InteropServices;
using WinDesk.Interop;

namespace WinDesk.Probe;

internal static class Program
{
    private static int _pass;
    private static int _fail;

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { _pass++; Console.ForegroundColor = ConsoleColor.Green; Console.Write("  [PASS] "); }
        else { _fail++; Console.ForegroundColor = ConsoleColor.Red; Console.Write("  [FAIL] "); }
        Console.ResetColor();
        Console.WriteLine($"{name}{(detail.Length > 0 ? "  — " + detail : "")}");
    }

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        using var vd = new VirtualDesktopService();
        vd.Connect();
        Console.WriteLine($"接口分支: {vd.VariantInfo.Iid}");
        Console.WriteLine();

        // ---------- 1. 读 ----------
        Console.WriteLine("[1] 读取桌面与当前桌面");
        var desktops = vd.GetDesktops();
        var current = vd.GetCurrentDesktopId();
        Console.WriteLine($"    桌面数={desktops.Count}  当前={current}");
        foreach (var d in desktops) Console.WriteLine($"      [{d.Index}] {d.Id}  name=\"{d.Name}\"");
        Check("当前桌面来自桌面列表", desktops.Any(d => d.Id == current));
        Console.WriteLine();

        // ---------- 2. 自建测试窗口 ----------
        Console.WriteLine("[2] 创建本进程的测试窗口（不依赖任何外部程序）");
        var ready = new ManualResetEventSlim(false);
        System.Windows.Forms.Form? form = null;
        var thread = new Thread(() =>
        {
            System.Windows.Forms.Application.EnableVisualStyles();
            var f = new System.Windows.Forms.Form
            {
                Text = "WinDesk Probe Window",
                StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                Location = new System.Drawing.Point(300, 200),
                Size = new System.Drawing.Size(420, 180),
                ShowInTaskbar = true,
            };
            f.Shown += (_, _) => { form = f; ready.Set(); };
            System.Windows.Forms.Application.Run(f);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!ready.Wait(5000)) { Console.WriteLine("    窗体未能创建"); return 2; }
        Thread.Sleep(400);
        var hwnd = form!.Handle;
        var title = WindowEnumerator.GetTitle(hwnd);
        var cls = WindowEnumerator.GetClass(hwnd);
        var startDesktop = vd.GetWindowDesktopId(hwnd);
        var cur = vd.GetCurrentDesktopId();
        Console.WriteLine($"    hwnd=0x{hwnd:X}  class={cls}  title=\"{title}\"");
        Console.WriteLine($"    窗口归属桌面={startDesktop}  当前桌面={cur}");
        Check("测试窗口有可读标题", title.Length > 0);
        Check("测试窗口在当前桌面", startDesktop == cur);
        Check("IsWindowVisible = true", Native.IsWindowVisible(hwnd));
        Console.WriteLine();

        // ---------- 3. 临时桌面 ----------
        Console.WriteLine("[3] 新建临时桌面");
        var beforeCreate = vd.GetCurrentDesktopId();
        var tempDesk = vd.CreateDesktop();
        Thread.Sleep(600);
        var afterCreate = vd.GetCurrentDesktopId();
        var deskCount2 = vd.GetDesktops().Count;
        Console.WriteLine($"    新桌面={tempDesk}  桌面数 {desktops.Count} -> {deskCount2}");
        Check("桌面数 +1", deskCount2 == desktops.Count + 1);
        Console.WriteLine($"    创建前当前={beforeCreate}");
        Console.WriteLine($"    创建后当前={afterCreate}");
        Check("CreateDesktop 不切换桌面", beforeCreate == afterCreate,
            beforeCreate == afterCreate ? "未切换" : "被切走了！");
        Console.WriteLine();

        // ---------- 4. 核心：移走 ----------
        Console.WriteLine("[4] *** 核心：把窗口移到另一个桌面，全程不切换 ***");
        var curBeforeMove = vd.GetCurrentDesktopId();
        var err = vd.MoveWindowToDesktop(hwnd, tempDesk);
        Check("MoveWindowToDesktop 成功", err is null, err ?? "ok");
        Thread.Sleep(700);

        var nowDesktop = vd.GetWindowDesktopId(hwnd);
        var curAfterMove = vd.GetCurrentDesktopId();
        var onCurrent = vd.IsWindowOnCurrentVirtualDesktop(hwnd);
        var stillVisible = Native.IsWindowVisible(hwnd);

        Console.WriteLine($"    窗口归属: {startDesktop} -> {nowDesktop}");
        Console.WriteLine($"    当前桌面: {curBeforeMove} -> {curAfterMove}");
        Console.WriteLine($"    OnCurrentDesktop={onCurrent}  IsWindowVisible={stillVisible}");
        Check("窗口记录归属已变为临时桌面", nowDesktop == tempDesk);
        Check("当前桌面完全没变", curAfterMove == curBeforeMove);
        Check("窗口判定为不在当前桌面", !onCurrent);
        Check("窗口仍然存活且可见标志为真（可被枚举到）", stillVisible && Native.IsWindow(hwnd));
        Console.WriteLine();

        // ---------- 5. 反向：拉回来 ----------
        Console.WriteLine("[5] *** 反向：把它移回当前桌面 ***");
        var err2 = vd.MoveWindowToDesktop(hwnd, curBeforeMove);
        Check("拉回成功", err2 is null, err2 ?? "ok");
        Thread.Sleep(700);
        var backDesktop = vd.GetWindowDesktopId(hwnd);
        var onCurrentBack = vd.IsWindowOnCurrentVirtualDesktop(hwnd);
        Console.WriteLine($"    窗口归属: {nowDesktop} -> {backDesktop}   OnCurrentDesktop={onCurrentBack}");
        Check("窗口已回到原桌面", backDesktop == curBeforeMove);
        Check("OnCurrentDesktop 恢复 true", onCurrentBack);
        Check("当前桌面依旧没变", vd.GetCurrentDesktopId() == curBeforeMove);
        Console.WriteLine();

        // ---------- 6. 枚举真实窗口 ----------
        Console.WriteLine("[6] 枚举全系统窗口并按桌面分组（这是程序界面要显示的数据）");
        var curNow = vd.GetCurrentDesktopId();
        // excludePid 传 0：本测试要验证刚才自建的测试窗口（属于本进程）也能被枚举到
        var all = WindowEnumerator.Enumerate(vd, 0);
        foreach (var g in all.GroupBy(x => x.DesktopId))
        {
            var d = vd.GetDesktops().FirstOrDefault(x => x.Id == g.Key);
            var label = d is null ? "(未知)" : $"桌面[{d.Index}]{(g.Key == curNow ? " ← 当前" : "")}";
            Console.WriteLine($"    {label}  {g.Count()} 个窗口");
            foreach (var w in g.Take(6)) Console.WriteLine($"        - {w.Info.Title}  ({w.Info.ProcessName})");
        }
        Check("枚举到至少 1 个窗口", all.Count > 0, $"共 {all.Count} 个");
        Check("是否包含刚测试的窗口", all.Any(x => x.Info.Handle == hwnd));
        Console.WriteLine();

        // ---------- 7. 清理 ----------
        Console.WriteLine("[7] 清理");
        try { form.Invoke(new Action(() => form.Close())); } catch { }
        Thread.Sleep(300);
        try
        {
            vd.RemoveDesktop(tempDesk, curBeforeMove);
            Thread.Sleep(500);
            var finalCount = vd.GetDesktops().Count;
            Check("临时桌面已删除", finalCount == desktops.Count, $"当前桌面数={finalCount}");
        }
        catch (Exception ex) { Console.WriteLine("    删除桌面异常: " + ex.Message); }
        Check("最终仍在原桌面", vd.GetCurrentDesktopId() == curBeforeMove);

        Console.WriteLine();
        Console.WriteLine($"===== PASS={_pass} FAIL={_fail} =====");
        return _fail == 0 ? 0 : 1;
    }
}

internal static class Native
{
    internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr h);
}
