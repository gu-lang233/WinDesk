using System.Runtime.InteropServices;

namespace WinDesk.Interop;

/// <summary>一个虚拟桌面的快照。</summary>
public sealed record DesktopInfo(Guid Id, string Name, int Index);

/// <summary>
/// 内部管理器分支适配：不同 build 的 IID 与 vtable 下标不同。
/// SetName 未适配的 build 填 -1，调用时直接返回"不支持"，绝不盲调下标（打错下标会把 explorer 带走）。
/// </summary>
internal sealed record VdVariant(
    string Iid, int GetDesktops, int Create, int Switch, int Remove, int GetCurrent, int MoveView, int SetName)
{
    /// <summary>已在本机 (22631.4037) 实测命中的是 53F5CA0B；SetName=15 已实测可用。</summary>
    internal static readonly VdVariant[] All =
    [
        new("53F5CA0B-158F-4124-900C-057158060B27", 7, 10, 9, 12, 6, 4, 15), // Win11 23H2 后期 ~ 26100 之前
        new("A3175F2D-239C-4BD2-8AA0-EEBA8B0B138E", 7, 10, 9, 12, 6, 4, -1), // Win11 23H2 早期 (<3085)
        new("F31574D6-B682-4CDC-BD56-1827860ABEC6", 7, 10, 9, 12, 6, 4, -1), // Win11 21H2 / 22000 早期
        new("094AFE11-44F2-4BA0-976F-29A97E263EE0", 7, 10, 9, 12, 6, 4, -1), // 21H2 / 20348
    ];
}

/// <summary>
/// 虚拟桌面读操作的主体实现。
/// 只做"看"与"移窗口"，不做切换 —— 切桌面会让界面跳出当前桌面。
/// </summary>
public sealed class VirtualDesktopService : IDisposable
{
    // ---- 公开 IVirtualDesktopManager（vtable: 3 IsWindowOnCurrent / 4 GetWindowDesktopId / 5 MoveWindowToDesktop）----
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int IsWindowOnCurrentFn(IntPtr self, IntPtr hwnd, out int onCurrent);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetWindowDesktopIdFn(IntPtr self, IntPtr hwnd, out Guid id);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int MoveWindowToDesktopFn(IntPtr self, IntPtr hwnd, in Guid desktopId);

    // ---- 内部 IVirtualDesktopManagerInternal ----
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDesktopsFn(IntPtr self, out IntPtr array);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int CreateDesktopFn(IntPtr self, out IntPtr desktop);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SwitchDesktopFn(IntPtr self, IntPtr desktop);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int RemoveDesktopFn(IntPtr self, IntPtr desktop, IntPtr fallback);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetCurrentDesktopFn(IntPtr self, out IntPtr desktop);

    // ---- IVirtualDesktop（vtable: 4 GetID / 5 GetName）----
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDesktopIdFn(IntPtr self, out Guid id);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetDesktopNameFn(IntPtr self, out IntPtr hstring);

    // ---- IObjectArray（vtable: 3 GetCount / 4 GetAt）----
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetCountFn(IntPtr self, out int count);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetAtFn(IntPtr self, int index, ref Guid riid, out IntPtr ppv);

    // ---- IServiceProvider（vtable: 3 QueryService）----
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int QueryServiceFn(IntPtr self, ref Guid service, ref Guid riid, out IntPtr ppv);

    private IntPtr _publicMgr;      // IVirtualDesktopManager
    private IntPtr _internalMgr;    // IVirtualDesktopManagerInternal
    private IntPtr _shell;          // IServiceProvider (ImmersiveShell)
    private VdVariant? _variant;
    private bool _oleInitialized;
    private readonly object _gate = new();

    public VdVariantInfo VariantInfo => new(_variant?.Iid ?? "(none)", _variant is not null);

    public readonly record struct VdVariantInfo(string Iid, bool Resolved);

    // ------------------------------------------------------------------
    // 初始化 / 探测
    // ------------------------------------------------------------------
    public void Connect()
    {
        lock (_gate)
        {
            Disconnect();

            if (!_oleInitialized)
            {
                var hr = NativeMethods.CoInitializeEx(IntPtr.Zero, 0x2 /*STA*/);
                _oleInitialized = true;
                if (hr < 0 && hr != unchecked((int)0x80010106)) Hr.ThrowIfFailed(hr, "CoInitializeEx");
            }

            // 公开接口
            var clsid = ComGuids.CLSID_VirtualDesktopManager;
            var iid = ComGuids.IID_IVirtualDesktopManager;
            Hr.ThrowIfFailed(NativeMethods.CoCreateInstance(ref clsid, IntPtr.Zero, 0x17 /*ALL*/, ref iid, out _publicMgr),
                "CoCreateInstance(IVirtualDesktopManager)");

            // ImmersiveShell（必须走 LOCAL_SERVER / ALL）
            var shellClsid = ComGuids.CLSID_ImmersiveShell;
            var spIid = ComGuids.IID_IServiceProvider;
            Hr.ThrowIfFailed(NativeMethods.CoCreateInstance(ref shellClsid, IntPtr.Zero, 0x17, ref spIid, out _shell),
                "CoCreateInstance(ImmersiveShell)");

            // 探测内部管理器：逐个候选 IID 试，命中即用（不要用文件版本猜）
            var qs = ComPtr.Fn<QueryServiceFn>(_shell, 3);
            var sid = ComGuids.SID_VirtualDesktopManagerInternal;
            var errors = new List<string>();
            foreach (var v in VdVariant.All)
            {
                var candidate = Guid.Parse(v.Iid);
                var svc = sid;
                var hr = qs(_shell, ref svc, ref candidate, out var p);
                if (hr == 0 && p != IntPtr.Zero)
                {
                    _internalMgr = p;
                    _variant = v;
                    break;
                }
                errors.Add($"{v.Iid}={Hr.Name(hr)}");
            }

            if (_internalMgr == IntPtr.Zero)
                throw new PlatformNotSupportedException("未找到匹配的 IVirtualDesktopManagerInternal IID: " + string.Join(", ", errors));
        }
    }

    public void Disconnect()
    {
        lock (_gate)
        {
            ComPtr.Release(ref _internalMgr);
            ComPtr.Release(ref _publicMgr);
            ComPtr.Release(ref _shell);
            _variant = null;
        }
    }

    public void Dispose() => Disconnect();

    // ------------------------------------------------------------------
    // 读：桌面列表
    // ------------------------------------------------------------------
    /// <summary>按系统顺序返回所有虚拟桌面。索引 0 起。</summary>
    public IReadOnlyList<DesktopInfo> GetDesktops()
    {
        lock (_gate)
        {
            EnsureConnected();
            var mgr = _internalMgr;
            var v = _variant!;

            var getDesktops = ComPtr.Fn<GetDesktopsFn>(mgr, v.GetDesktops);
            Hr.ThrowIfFailed(getDesktops(mgr, out var arr), "GetDesktops");
            if (arr == IntPtr.Zero) return [];

            try
            {
                var getCount = ComPtr.Fn<GetCountFn>(arr, 3);
                Hr.ThrowIfFailed(getCount(arr, out var count), "IObjectArray.GetCount");

                var getAt = ComPtr.Fn<GetAtFn>(arr, 4);
                var iid = ComGuids.IID_IVirtualDesktop;
                var list = new List<DesktopInfo>(count);

                for (var i = 0; i < count; i++)
                {
                    var r = iid;
                    var hr = getAt(arr, i, ref r, out var desk);
                    if (hr != 0 || desk == IntPtr.Zero) continue;
                    try
                    {
                        var getId = ComPtr.Fn<GetDesktopIdFn>(desk, 4);
                        Hr.ThrowIfFailed(getId(desk, out var id), "IVirtualDesktop.GetID");

                        var name = string.Empty;
                        try
                        {
                            var getName = ComPtr.Fn<GetDesktopNameFn>(desk, 5);
                            if (getName(desk, out var hs) == 0 && hs != IntPtr.Zero)
                                name = ComPtr.ReadHString(hs);
                        }
                        catch { /* 某些 build 没有 GetName */ }

                        list.Add(new DesktopInfo(id, name, i));
                    }
                    finally { ComPtr.Release(ref desk); }
                }

                return list;
            }
            finally { ComPtr.Release(ref arr); }
        }
    }

    /// <summary>当前所处桌面的 GUID。</summary>
    public Guid GetCurrentDesktopId()
    {
        lock (_gate)
        {
            EnsureConnected();
            var mgr = _internalMgr;
            var getCurrent = ComPtr.Fn<GetCurrentDesktopFn>(mgr, _variant!.GetCurrent);
            Hr.ThrowIfFailed(getCurrent(mgr, out var desk), "GetCurrentDesktop");
            if (desk == IntPtr.Zero) return Guid.Empty;
            try
            {
                var getId = ComPtr.Fn<GetDesktopIdFn>(desk, 4);
                Hr.ThrowIfFailed(getId(desk, out var id), "IVirtualDesktop.GetID");
                return id;
            }
            finally { ComPtr.Release(ref desk); }
        }
    }

    // ------------------------------------------------------------------
    // 读：窗口归属
    // ------------------------------------------------------------------
    /// <summary>窗口所在桌面 GUID；失败返回 Guid.Empty。</summary>
    public Guid GetWindowDesktopId(IntPtr hwnd)
    {
        lock (_gate)
        {
            if (_publicMgr == IntPtr.Zero) return Guid.Empty;
            var fn = ComPtr.Fn<GetWindowDesktopIdFn>(_publicMgr, 4);
            return fn(_publicMgr, hwnd, out var id) == 0 ? id : Guid.Empty;
        }
    }

    public bool IsWindowOnCurrentVirtualDesktop(IntPtr hwnd)
    {
        lock (_gate)
        {
            if (_publicMgr == IntPtr.Zero) return false;
            var fn = ComPtr.Fn<IsWindowOnCurrentFn>(_publicMgr, 3);
            return fn(_publicMgr, hwnd, out var on) == 0 && on != 0;
        }
    }

    // ------------------------------------------------------------------
    // 写：移动窗口（核心 —— 不切换桌面）
    // ------------------------------------------------------------------
    /// <summary>
    /// 把窗口移动到目标虚拟桌面。此调用不会改变当前所在桌面。
    /// 返回 null 表示成功，否则返回失败原因。
    /// </summary>
    public string? MoveWindowToDesktop(IntPtr hwnd, Guid desktopId)
    {
        lock (_gate)
        {
            EnsureConnected();
            if (desktopId == Guid.Empty) return "目标桌面 GUID 为空";
            if (!NativeMethods.IsWindow(hwnd)) return "窗口已不存在";

            var fn = ComPtr.Fn<MoveWindowToDesktopFn>(_publicMgr, 5);
            var hr = fn(_publicMgr, hwnd, in desktopId);
            if (hr == 0) return null;

            // 公开 API 对少数窗口（UWP / 部分商店应用）会失败，回退到内部 MoveViewToDesktop
            var err = MoveViewToDesktop(hwnd, desktopId);
            return err ?? null;
        }
    }

    /// <summary>回退路径：IApplicationViewCollection.GetViewForHwnd → MoveViewToDesktop。</summary>
    private string? MoveViewToDesktop(IntPtr hwnd, Guid desktopId)
    {
        try
        {
            var qs = ComPtr.Fn<QueryServiceFn>(_shell!, 3);

            // 1) 目标桌面接口指针（按 GUID 在 GetDesktops 里找）
            IntPtr targetDesktop = IntPtr.Zero;
            if (!TryGetDesktopPtr(desktopId, out targetDesktop)) return "找不到目标桌面的接口指针";

            try
            {
                // 2) IApplicationView
                var avcSid = new Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5");
                var avcIid = avcSid;
                if (qs(_shell!, ref avcSid, ref avcIid, out var avc) != 0 || avc == IntPtr.Zero)
                    return "IApplicationViewCollection 不可用";

                try
                {
                    var getView = ComPtr.Fn<GetViewForHwndDelegate>(avc, 6);
                    if (getView(avc, hwnd, out var view) != 0 || view == IntPtr.Zero)
                        return "GetViewForHwnd 失败";

                    try
                    {
                        var moveView = ComPtr.Fn<MoveViewToDesktopFn>(_internalMgr!, _variant!.MoveView);
                        var hr = moveView(_internalMgr!, view, targetDesktop);
                        return hr == 0 ? null : $"MoveViewToDesktop 失败 {Hr.Name(hr)}";
                    }
                    finally { ComPtr.Release(ref view); }
                }
                finally { ComPtr.Release(ref avc); }
            }
            finally { ComPtr.Release(ref targetDesktop); }
        }
        catch (Exception ex)
        {
            return "回退路径异常: " + ex.Message;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetViewForHwndDelegate(IntPtr self, IntPtr hwnd, out IntPtr view);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int MoveViewToDesktopFn(IntPtr self, IntPtr view, IntPtr desktop);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetDesktopNameFn(IntPtr self, IntPtr desktop, IntPtr hstring);

    private bool TryGetDesktopPtr(Guid id, out IntPtr ptr)
    {
        ptr = IntPtr.Zero;
        var mgr = _internalMgr!;
        var getDesktops = ComPtr.Fn<GetDesktopsFn>(mgr, _variant!.GetDesktops);
        if (getDesktops(mgr, out var arr) != 0 || arr == IntPtr.Zero) return false;
        try
        {
            var getCount = ComPtr.Fn<GetCountFn>(arr, 3);
            if (getCount(arr, out var count) != 0) return false;
            var getAt = ComPtr.Fn<GetAtFn>(arr, 4);
            var iid = ComGuids.IID_IVirtualDesktop;
            for (var i = 0; i < count; i++)
            {
                var r = iid;
                if (getAt(arr, i, ref r, out var desk) != 0 || desk == IntPtr.Zero) continue;
                var getId = ComPtr.Fn<GetDesktopIdFn>(desk, 4);
                if (getId(desk, out var did) == 0 && did == id) { ptr = desk; return true; }
                ComPtr.Release(ref desk);
            }
            return false;
        }
        finally { ComPtr.Release(ref arr); }
    }

    // ------------------------------------------------------------------
    // 写：桌面增删（App 里新建空桌面用；删除前必须问 fallback）
    // ------------------------------------------------------------------
    public Guid CreateDesktop()
    {
        lock (_gate)
        {
            EnsureConnected();
            var mgr = _internalMgr;
            var create = ComPtr.Fn<CreateDesktopFn>(mgr, _variant!.Create);
            Hr.ThrowIfFailed(create(mgr, out var desk), "CreateDesktop");
            if (desk == IntPtr.Zero) return Guid.Empty;
            try
            {
                var getId = ComPtr.Fn<GetDesktopIdFn>(desk, 4);
                Hr.ThrowIfFailed(getId(desk, out var id), "IVirtualDesktop.GetID");
                return id;
            }
            finally { ComPtr.Release(ref desk); }
        }
    }

    public void RemoveDesktop(Guid desktopId, Guid fallbackId)
    {
        lock (_gate)
        {
            EnsureConnected();
            if (!TryGetDesktopPtr(desktopId, out var desk) || desk == IntPtr.Zero)
                throw new InvalidOperationException("找不到要删除的桌面");
            try
            {
                if (!TryGetDesktopPtr(fallbackId, out var fb) || fb == IntPtr.Zero)
                    throw new InvalidOperationException("找不到 fallback 桌面");
                try
                {
                    var remove = ComPtr.Fn<RemoveDesktopFn>(_internalMgr!, _variant!.Remove);
                    Hr.ThrowIfFailed(remove(_internalMgr!, desk, fb), "RemoveDesktop");
                }
                finally { ComPtr.Release(ref fb); }
            }
            finally { ComPtr.Release(ref desk); }
        }
    }

    // ------------------------------------------------------------------
    // 写：桌面改名（internal 15 = SetDesktopName(desktop, HSTRING)）
    // ------------------------------------------------------------------
    /// <summary>给桌面改名，传空串等于清空名字。返回 null 表示成功。</summary>
    public string? RenameDesktop(Guid desktopId, string name)
    {
        lock (_gate)
        {
            EnsureConnected();

            var slot = _variant!.SetName;
            if (slot < 0) return "当前 Windows build 未适配桌面重命名接口";

            if (!TryGetDesktopPtr(desktopId, out var desk) || desk == IntPtr.Zero)
                return "找不到该桌面";

            var text = name ?? string.Empty;
            try
            {
                var c = NativeMethods.WindowsCreateString(text, text.Length, out var hstr);
                if (c != 0) return "创建 HSTRING 失败：" + Hr.Name(c);
                try
                {
                    var fn = ComPtr.Fn<SetDesktopNameFn>(_internalMgr!, slot);
                    var hr = fn(_internalMgr!, desk, hstr);
                    return hr == 0 ? null : "SetDesktopName 失败：" + Hr.Name(hr);
                }
                finally { NativeMethods.WindowsDeleteString(hstr); }
            }
            finally { ComPtr.Release(ref desk); }
        }
    }

    /// <summary>切换桌面（本程序不使用，仅供调试/测试）。</summary>
    public void SwitchDesktop(Guid desktopId)
    {
        lock (_gate)
        {
            EnsureConnected();
            if (!TryGetDesktopPtr(desktopId, out var desk) || desk == IntPtr.Zero)
                throw new InvalidOperationException("找不到桌面");
            try
            {
                var sw = ComPtr.Fn<SwitchDesktopFn>(_internalMgr!, _variant!.Switch);
                Hr.ThrowIfFailed(sw(_internalMgr!, desk), "SwitchDesktop");
            }
            finally { ComPtr.Release(ref desk); }
        }
    }

    private void EnsureConnected()
    {
        if (_publicMgr == IntPtr.Zero || _internalMgr == IntPtr.Zero) Connect();
    }
}
