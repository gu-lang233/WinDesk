using System.Runtime.InteropServices;

namespace WinDesk.Interop;

internal static class ComPtr
{
    /// <summary>取 vtable 第 index 个函数指针（0=QueryInterface）。</summary>
    internal static IntPtr Slot(IntPtr p, int index)
    {
        if (p == IntPtr.Zero) throw new ArgumentNullException(nameof(p));
        var vtbl = Marshal.ReadIntPtr(p);
        return Marshal.ReadIntPtr(vtbl, index * IntPtr.Size);
    }

    internal static T Fn<T>(IntPtr p, int index) where T : Delegate
        => Marshal.GetDelegateForFunctionPointer<T>(Slot(p, index));

    internal static void Release(ref IntPtr p)
    {
        if (p == IntPtr.Zero) return;
        try { Marshal.Release(p); } catch { /* ignore */ }
        p = IntPtr.Zero;
    }

    /// <summary>把 HSTRING 读成 C# string（WindowsGetStringRawBuffer 不接管所有权）。</summary>
    internal static string ReadHString(IntPtr hstr)
    {
        if (hstr == IntPtr.Zero) return string.Empty;
        var p = NativeMethods.WindowsGetStringRawBuffer(hstr, out var len);
        return p == IntPtr.Zero || len == 0 ? string.Empty : Marshal.PtrToStringUni(p, (int)len) ?? string.Empty;
    }
}

internal static class Hr
{
    internal static void ThrowIfFailed(int hr, string what)
    {
        if (hr < 0) throw new COMException($"{what} failed: 0x{hr:X8}", hr);
    }

    internal static string Name(int hr) => $"0x{hr:X8}";
}
