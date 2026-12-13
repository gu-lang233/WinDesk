namespace WinDesk.Interop;

/// <summary>所有需要的 CLSID / IID / SID 常量。坑：IVirtualDesktopManager 的 IID != CLSID。</summary>
public static class ComGuids
{
    // ImmersiveShell：只能用 CLSCTX_LOCAL_SERVER / ALL 创建，INPROC 会 REGDB_E_CLASSNOTREG
    public static readonly Guid CLSID_ImmersiveShell = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    public static readonly Guid IID_IServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");

    // 内部管理器（未公开），通过 ImmersiveShell.QueryService 拿
    public static readonly Guid SID_VirtualDesktopManagerInternal = new("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");

    // 公开接口
    public static readonly Guid CLSID_VirtualDesktopManager = new("AA509086-5CA9-4C25-8F95-589D3C07B48A");
    public static readonly Guid IID_IVirtualDesktopManager = new("A5CD92FF-29BE-454C-8D04-D82879FB3F1B");

    public static readonly Guid IID_IVirtualDesktop = new("3F07F4BE-B107-441A-AF0F-39D82529072C");
    public static readonly Guid IID_IObjectArray = new("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9");
}
