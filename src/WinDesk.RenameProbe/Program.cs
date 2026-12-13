using System.Runtime.InteropServices;

namespace WinDesk.RenameProbe;

/// <summary>
/// 探测“给虚拟桌面改名”到底落在哪个 vtable 下标。
/// 参考布局（IID 53F5CA0B）：internal 15 = SetDesktopName(desktop, name)，
/// IVirtualDesktop(3F07F4BE) 5 = GetName / 6 = GetWallpaperPath / 7 = IsRemote。
/// 崩溃只影响本进程，控制台逐行 flush，崩溃前的位置能从输出看出来。
/// 用法: RenameProbe.exe [--via internal|desk] [--slot 15] [--name X] [--keep] [--read]
/// </summary>
internal static class Program
{
    private const ushort CLSCTX_ALL = 0x17;
    private const uint COINIT_APARTMENTTHREADED = 0x2;

    private static readonly Guid CLSID_ImmersiveShell = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    private static readonly Guid IID_IServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
    private static readonly Guid SID_Internal = new("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
    private static readonly Guid IID_Internal = new("53F5CA0B-158F-4124-900C-057158060B27");
    private static readonly Guid IID_IVirtualDesktop = new("3F07F4BE-B107-441A-AF0F-39D82529072C");

    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int WindowsCreateString(string src, int len, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint len);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr p, uint flags);

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, ushort ctx, ref Guid iid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int QueryServiceFn(IntPtr self, ref Guid service, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDesktopFn(IntPtr self, out IntPtr desk);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetNameFn(IntPtr self, out IntPtr hstring);

    /// <summary>internal 上的签名：SetDesktopName(IVirtualDesktop, HSTRING)</summary>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetDesktopNameFn(IntPtr self, IntPtr desk, IntPtr hstring);

    /// <summary>IVirtualDesktop 上的签名（只有老版本才有）</summary>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetNameOnDeskFn(IntPtr self, IntPtr hstring);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDesktopsFn(IntPtr self, out IntPtr array);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetCountFn(IntPtr self, out int count);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetAtFn(IntPtr self, int index, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetIdFn(IntPtr self, out Guid id);

    private static IntPtr Slot(IntPtr obj, int index)
    {
        var vtbl = Marshal.ReadIntPtr(obj);
        return Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
    }

    private static void Step(string text)
    {
        Console.WriteLine(text);
        Console.Out.Flush();
    }

    private static string NameOf(IntPtr desk)
    {
        var fn = (GetNameFn)Marshal.GetDelegateForFunctionPointer(Slot(desk, 5), typeof(GetNameFn));
        var hr = fn(desk, out var h);
        if (hr != 0) return $"<err 0x{hr:X8}>";
        if (h == IntPtr.Zero) return "";
        var p = WindowsGetStringRawBuffer(h, out var len);
        var s = Marshal.PtrToStringUni(p, (int)len) ?? "";
        WindowsDeleteString(h);
        return s;
    }

    private static int CallSet(IntPtr mgr, IntPtr desk, string name, int slot, bool viaInternal)
    {
        var c = WindowsCreateString(name, name.Length, out var h);
        if (c != 0) return c;
        try
        {
            if (viaInternal)
            {
                var fn = (SetDesktopNameFn)Marshal.GetDelegateForFunctionPointer(Slot(mgr, slot), typeof(SetDesktopNameFn));
                return fn(mgr, desk, h);
            }
            var f = (SetNameOnDeskFn)Marshal.GetDelegateForFunctionPointer(Slot(desk, slot), typeof(SetNameOnDeskFn));
            return f(desk, h);
        }
        finally { WindowsDeleteString(h); }
    }

    /// <summary>用 GetDesktops 重新取一遍对象，避免只看 GetCurrentDesktop 那个指针。</summary>
    private static void DumpAll(IntPtr mgr, string header)
    {
        try
        {
            var getDesktops = (GetDesktopsFn)Marshal.GetDelegateForFunctionPointer(Slot(mgr, 7), typeof(GetDesktopsFn));
            var hr = getDesktops(mgr, out var arr);
            if (hr != 0) { Step($"{header} GetDesktops 0x{hr:X8}"); return; }

            var getCount = (GetCountFn)Marshal.GetDelegateForFunctionPointer(Slot(arr, 3), typeof(GetCountFn));
            getCount(arr, out var count);
            Step($"{header} count={count}");

            var getAt = (GetAtFn)Marshal.GetDelegateForFunctionPointer(Slot(arr, 4), typeof(GetAtFn));
            for (var i = 0; i < count; i++)
            {
                var iid = IID_IVirtualDesktop;
                var h = getAt(arr, i, ref iid, out var desk);
                if (h != 0) { Step($"  [{i}] GetAt 0x{h:X8}"); continue; }
                var getId = (GetIdFn)Marshal.GetDelegateForFunctionPointer(Slot(desk, 4), typeof(GetIdFn));
                getId(desk, out var id);
                Step($"  [{i}] id={id} name=[{NameOf(desk)}]");
                Marshal.Release(desk);
            }
            Marshal.Release(arr);
        }
        catch (Exception ex) { Step($"{header} threw {ex.GetType().Name}: {ex.Message}"); }
    }

    private static int Main(string[] args)
    {
        var slot = 15;
        var name = "WinDesk Probe";
        var keep = false;
        var read = false;
        var viaInternal = true;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--slot" && i + 1 < args.Length) slot = int.Parse(args[++i]);
            else if (args[i] == "--name" && i + 1 < args.Length) name = args[++i];
            else if (args[i] == "--keep") keep = true;
            else if (args[i] == "--read") read = true;
            else if (args[i] == "--via" && i + 1 < args.Length) viaInternal = args[++i] == "internal";
        }

        Step($"via={(viaInternal ? "internal" : "desk")} slot={slot} name=[{name}] read={read}");

        var hr = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
        Step($"CoInitializeEx 0x{hr:X8}");

        var cls = CLSID_ImmersiveShell;
        var sp = IID_IServiceProvider;
        hr = CoCreateInstance(ref cls, IntPtr.Zero, CLSCTX_ALL, ref sp, out var shell);
        Step($"CoCreateInstance(IServiceProvider) 0x{hr:X8}");
        if (hr != 0) return 2;

        var qs = (QueryServiceFn)Marshal.GetDelegateForFunctionPointer(Slot(shell, 3), typeof(QueryServiceFn));
        var sid = SID_Internal;
        var iid = IID_Internal;
        hr = qs(shell, ref sid, ref iid, out var mgr);
        Step($"QueryService(internal) 0x{hr:X8}");
        if (hr != 0) return 3;

        var getCur = (GetDesktopFn)Marshal.GetDelegateForFunctionPointer(Slot(mgr, 6), typeof(GetDesktopFn));
        hr = getCur(mgr, out var desk);
        Step($"GetCurrentDesktop 0x{hr:X8}");
        if (hr != 0) return 4;

        var before = NameOf(desk);
        Step($"name before = [{before}]");

        if (read) { DumpAll(mgr, "all desktops:"); return 0; }

        Step("calling set...");
        var setHr = CallSet(mgr, desk, name, slot, viaInternal);
        Step($"set 0x{setHr:X8}");

        var after = NameOf(desk);
        Step($"name after  = [{after}]");
        DumpAll(mgr, "all desktops (after):");

        var ok = after == name;
        if (ok && !keep)
        {
            var back = CallSet(mgr, desk, before, slot, viaInternal);
            Step($"restore 0x{back:X8} -> [{NameOf(desk)}]");
        }

        Step(ok ? "RESULT: WORKS" : "RESULT: did not change the name");
        return ok ? 0 : 5;
    }
}
