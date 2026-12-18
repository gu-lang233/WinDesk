using WinDesk.Interop;

namespace WinDesk.App;

/// <summary>启动预扫结果。窗口第一次绘制前就在后台线程算好。</summary>
internal sealed record StartupSnapshot(
    IReadOnlyList<DesktopInfo> Desktops,
    Guid CurrentDesktopId,
    List<(WindowInfo Info, Guid DesktopId)> Windows,
    string Iid,
    string? Error);

/// <summary>
/// 启动时在一条独立 STA 线程上预扫一遍虚拟桌面与窗口（COM 对象各线程各用各的），
/// 与 WPF 建窗口的过程完全并行，所以到窗口可绘制时数据已经在了。
/// </summary>
internal static class StartupPrefetch
{
    private static Task<StartupSnapshot>? _task;
    private static readonly object Gate = new();
    private static readonly StartupSnapshot Empty = new([], Guid.Empty, [], "", null);

    public static void Begin(uint ownPid)
    {
        lock (Gate)
        {
            if (_task is not null) return;

            var tcs = new TaskCompletionSource<StartupSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    using var vd = new VirtualDesktopService();
                    vd.Connect();
                    var desks = vd.GetDesktops();
                    var current = vd.GetCurrentDesktopId();
                    var windows = WindowEnumerator.Enumerate(vd, ownPid);
                    tcs.TrySetResult(new StartupSnapshot(desks, current, windows, vd.VariantInfo.Iid, null));
                    StartupTrace.Mark("prefetch.done");
                }
                catch (Exception ex)
                {
                    tcs.TrySetResult(new StartupSnapshot([], Guid.Empty, [], "", ex.Message));
                }
            })
            {
                IsBackground = true,
                Name = "WinDesk startup scan",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            _task = tcs.Task;
        }
    }

    public static Task<StartupSnapshot> Current
    {
        get
        {
            lock (Gate)
            {
                return _task ?? Task.FromResult(Empty);
            }
        }
    }
}
