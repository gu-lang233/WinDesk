using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WinDesk.Interop;

namespace WinDesk.Shell;

/// <summary>WinForms 壳主窗口：启动路径短、无 XAML 预热。行为与 WPF 版一致。</summary>
internal sealed class MainForm : Form
{
    private readonly VirtualDesktopService _vd = new();
    private readonly List<DesktopItem> _desktops = [];
    private readonly Dictionary<Guid, DesktopItem> _deskMap = [];
    private readonly Dictionary<string, Bitmap?> _iconCache = [];
    private readonly HashSet<string> _iconRequested = [];
    private readonly object _iconGate = new();
    private readonly Queue<(string Proc, IntPtr Hwnd)> _iconQueue = new();
    private bool _iconWorkerRunning;
    private bool _connected;
    private bool _startupApplied;
    private string _iid = "";
    private string? _pendingStatus;
    private readonly uint _ownPid = (uint)Environment.ProcessId;

    private readonly System.Windows.Forms.Timer _timer;
    private readonly DeskListView _list;
    private readonly RoundButton _refreshBtn;
    private readonly RoundButton _newBtn;
    private readonly Label _brand;
    private readonly Label _subtitle;
    private readonly Label _current;
    private readonly Label _status;
    private readonly Label _hint;

    private float _scale = 1f;
    private int _headerH = 56, _statusH = 30;
    private Font _fBrand = null!, _fSubtitle = null!, _fBody = null!, _fSmall = null!, _fTiny = null!;

    private int S(int v) => (int)Math.Round(v * _scale);

    public MainForm()
    {
        StartupTrace.Mark("mw.ctor.start");

        Text = "WinDesk — 虚拟桌面窗口管理";
        BackColor = Palette.Bg;
        ForeColor = Palette.Fg;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        MinimumSize = new Size(560, 360);

        _list = new DeskListView();
        _refreshBtn = new RoundButton { Text = "刷新" };
        _newBtn = new RoundButton { Text = "新建桌面" };
        _brand = MakeLabel("WinDesk", Palette.Accent);
        _subtitle = MakeLabel("虚拟桌面窗口管理", Palette.Dim);
        _current = MakeLabel("当前桌面：—", Palette.Fg, ContentAlignment.MiddleRight);
        _status = MakeLabel("正在启动…", Palette.Dim);
        _hint = MakeLabel("拖动窗口行到目标桌面即可移动", Palette.EmptyFg, ContentAlignment.MiddleRight);

        Controls.AddRange([_list, _brand, _subtitle, _current, _refreshBtn, _newBtn, _status, _hint]);

        UpdateScale();
        ClientSize = new Size(S(1000), S(760));
        LayoutChrome();

        _timer = new System.Windows.Forms.Timer { Interval = 1500 };
        _timer.Tick += (_, _) => Reload();

        _refreshBtn.Click += (_, _) => Reload();
        _newBtn.Click += (_, _) => NewDesktop();

        _list.RenameCommitted += CommitRename;
        _list.DeleteRequested += DeleteDesktop;
        _list.ActivateRequested += ActivateWindow;
        _list.MoveToCurrentRequested += MoveToCurrent;
        _list.MinimizeRequested += MinimizeWindow;
        _list.CloseWindowRequested += CloseWindow;
        _list.MoveRequested += MoveWindowToDesktop;
        _list.DragFinished += OnDragFinished;

        StartupTrace.Mark("mw.xaml");
    }

    private Label MakeLabel(string text, Color fore, ContentAlignment align = ContentAlignment.MiddleLeft) => new()
    {
        Text = text,
        ForeColor = fore,
        BackColor = Palette.BarBg,
        AutoSize = false,
        TextAlign = align,
        UseMnemonic = false,
        AutoEllipsis = true,
    };

    private void UpdateScale()
    {
        var s = DeviceDpi / 96f;
        if (s < 0.5f) s = 1f;
        _scale = s;
        _headerH = S(56);
        _statusH = S(30);

        var old = new[] { _fBrand, _fSubtitle, _fBody, _fSmall, _fTiny };
        _fBrand = new Font("Microsoft YaHei UI", 12f * _scale, FontStyle.Bold);
        _fSubtitle = new Font("Microsoft YaHei UI", 9f * _scale);
        _fBody = new Font("Microsoft YaHei UI", 9f * _scale);
        _fSmall = new Font("Microsoft YaHei UI", 8.25f * _scale);
        _fTiny = new Font("Microsoft YaHei UI", 8f * _scale);

        Font = _fBody;
        _brand.Font = _fBrand;
        _subtitle.Font = _fSubtitle;
        _current.Font = _fBody;
        _status.Font = _fSmall;
        _hint.Font = _fTiny;
        _refreshBtn.Font = _fBody;
        _newBtn.Font = _fBody;

        foreach (var f in old) f?.Dispose();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateScale();
        LayoutChrome();
    }

    // ==================================================================
    // 排版
    // ==================================================================
    private void LayoutChrome()
    {
        if (_list is null) return;
        int w = ClientSize.Width;
        if (w <= 0) return;

        int cy = S(13), btnH = S(30);
        _brand.Bounds = new Rectangle(S(16), S(11), S(84), S(32));
        _subtitle.Bounds = new Rectangle(S(102), S(15), S(150), S(26));

        int newW = Math.Max(S(56), TextRenderer.MeasureText("新建桌面", _fBody).Width + S(26));
        int refW = Math.Max(S(48), TextRenderer.MeasureText("刷新", _fBody).Width + S(26));
        int right = w - S(16);
        _newBtn.Bounds = new Rectangle(right - newW, cy, newW, btnH);
        _refreshBtn.Bounds = new Rectangle(_newBtn.Left - S(8) - refW, cy, refW, btnH);

        int curLeft = S(262);
        int curRight = _refreshBtn.Left - S(12);
        _current.Bounds = new Rectangle(curLeft, S(15), Math.Max(S(80), curRight - curLeft), S(26));

        int sy = ClientSize.Height - _statusH;
        int hintW = Math.Min(S(230), Math.Max(S(120), TextRenderer.MeasureText(
            "拖动窗口行到目标桌面即可移动", _fTiny).Width + S(8)));
        _status.Bounds = new Rectangle(S(16), sy + S(4), Math.Max(S(120), w - S(32) - hintW - S(12)), _statusH - S(8));
        _hint.Bounds = new Rectangle(w - S(16) - hintW, sy + S(4), hintW, _statusH - S(8));

        _list.Bounds = new Rectangle(0, _headerH, w, Math.Max(0, ClientSize.Height - _headerH - _statusH));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutChrome();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using (var b = new SolidBrush(Palette.BarBg))
        {
            g.FillRectangle(b, 0, 0, ClientSize.Width, _headerH);
            g.FillRectangle(b, 0, ClientSize.Height - _statusH, ClientSize.Width, _statusH);
        }
        using var pen = new Pen(Palette.Border);
        g.DrawLine(pen, 0, _headerH - 1, ClientSize.Width, _headerH - 1);
        g.DrawLine(pen, 0, ClientSize.Height - _statusH, ClientSize.Width, ClientSize.Height - _statusH);
    }

    // ==================================================================
    // 生命周期
    // ==================================================================
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        StartupTrace.Mark("mw.loaded.start");
        ApplyStartup();
        StartupTrace.Mark("mw.loaded.end");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _timer.Stop();
        _vd.Dispose();
        base.OnFormClosing(e);
    }

    private void ApplyStartup()
    {
        if (_startupApplied) return;
        _startupApplied = true;
        StartupTrace.Mark("apply.begin");

        StartupSnapshot snap;
        try
        {
            snap = StartupPrefetch.Current.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _connected = false;
            SetStatus("初始化失败：" + ex.Message);
            return;
        }
        if (snap.Error is not null)
        {
            _connected = false;
            SetStatus("初始化失败：" + snap.Error);
            MessageBox.Show(this, "无法连接虚拟桌面接口：\n\n" + snap.Error,
                "WinDesk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            _connected = true;
            _iid = snap.Iid;
            SyncDesktops(snap.Desktops, snap.CurrentDesktopId);
            SyncWindows(snap.Desktops, snap.Windows);
            _list.SetDesktops(_desktops);
            UpdateChrome(snap.Desktops.Count, snap.Windows.Count);
            StartupTrace.Mark("apply.synced");
            _timer.Start();
            StartupTrace.Mark("apply.end");

            // UI 线程自己的 _vd 等空闲再连，别挡首帧
            BeginInvoke(new Action(() =>
            {
                try
                {
                    if (!_connected) return;
                    _vd.Connect();
                    var iid = _vd.VariantInfo.Iid;
                    if (!string.IsNullOrEmpty(iid)) _iid = iid;
                }
                catch { }
            }));
        }
        catch (Exception ex)
        {
            _connected = false;
            SetStatus("初始化失败：" + ex.Message);
        }
    }

    private void SetStatus(string s) => _status.Text = s;

    private void UpdateChrome(int deskCount, int winCount)
    {
        var cur = _desktops.FirstOrDefault(d => d.IsCurrent);
        _current.Text = cur is null ? "当前桌面：未知" : $"当前桌面：{cur.DisplayName}（保持不动）";
        _status.Text =
            $"接口 {ShortIid()}  ·  桌面 {deskCount} 个  ·  窗口 {winCount} 个  ·  刷新于 {DateTime.Now:HH:mm:ss}";
    }

    private string ShortIid() => _iid.Length >= 8 ? _iid[..8] : _iid;

    // ==================================================================
    // 操作
    // ==================================================================
    private void NewDesktop()
    {
        if (!_connected) return;
        try
        {
            _vd.CreateDesktop();
            Thread.Sleep(250);
            Reload();
            SetStatus("已新建桌面（未切换）。把窗口拖过去即可。");
        }
        catch (Exception ex) { SetStatus("新建桌面失败：" + ex.Message); }
    }

    private void Reload()
    {
        if (!_connected || _list.IsDragging) return;
        try
        {
            StartupTrace.Mark("refresh.begin");
            var desks = _vd.GetDesktops();
            StartupTrace.Mark("refresh.desktops");
            var current = _vd.GetCurrentDesktopId();
            StartupTrace.Mark("refresh.current");
            var windows = WindowEnumerator.Enumerate(_vd, _ownPid);
            StartupTrace.Mark("refresh.enumerate");

            SyncDesktops(desks, current);
            SyncWindows(desks, windows);
            _list.SetDesktops(_desktops);
            StartupTrace.Mark("refresh.sync");

            UpdateChrome(desks.Count, windows.Count);
        }
        catch (Exception ex)
        {
            SetStatus("刷新失败，尝试重连：" + ex.Message);
            try { _vd.Connect(); } catch { _connected = false; }
        }
    }

    // ==================================================================
    // 数据同步
    // ==================================================================
    private void SyncDesktops(IReadOnlyList<DesktopInfo> desks, Guid current)
    {
        var seen = new HashSet<Guid>();
        foreach (var d in desks)
        {
            seen.Add(d.Id);
            if (!_deskMap.TryGetValue(d.Id, out var vm))
            {
                vm = new DesktopItem { Id = d.Id, Index = d.Index, Name = d.Name, IsCurrent = d.Id == current };
                _deskMap[d.Id] = vm;
            }
            else
            {
                vm.Index = d.Index;
                vm.Name = d.Name;
                vm.IsCurrent = d.Id == current;
            }
        }

        foreach (var gone in _deskMap.Keys.Where(k => !seen.Contains(k)).ToList())
            _deskMap.Remove(gone);

        _desktops.Clear();
        foreach (var d in desks)
            if (_deskMap.TryGetValue(d.Id, out var vm)) _desktops.Add(vm);
    }

    private void SyncWindows(IReadOnlyList<DesktopInfo> desks, List<(WindowInfo Info, Guid DesktopId)> windows)
    {
        var byDesktop = windows.GroupBy(w => w.DesktopId).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var desk in desks)
        {
            if (!_deskMap.TryGetValue(desk.Id, out var vm)) continue;

            var desired = byDesktop.TryGetValue(desk.Id, out var list)
                ? list.Select(x => x.Info)
                      .OrderBy(x => x.ProcessName, StringComparer.OrdinalIgnoreCase)
                      .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase)
                      .ToList()
                : [];

            var existing = vm.Windows.ToDictionary(w => w.Handle);
            var keep = new HashSet<IntPtr>(desired.Select(d => d.Handle));
            foreach (var stale in vm.Windows.Where(w => !keep.Contains(w.Handle)).ToList())
                vm.Windows.Remove(stale);

            var ordered = new List<WindowItem>(desired.Count);
            foreach (var info in desired)
            {
                if (existing.TryGetValue(info.Handle, out var w))
                {
                    w.Title = info.Title;
                    w.ProcessName = info.ProcessName;
                    w.IsMinimized = info.IsMinimized;
                    ordered.Add(w);
                }
                else
                {
                    ordered.Add(MakeWindowItem(info, desk.Id));
                }
            }

            vm.Windows.Clear();
            vm.Windows.AddRange(ordered);
        }
    }

    private WindowItem MakeWindowItem(WindowInfo info, Guid desktopId)
    {
        var vm = new WindowItem
        {
            Handle = info.Handle,
            DesktopId = desktopId,
            Icon = _iconCache.TryGetValue(info.ProcessName, out var icon) ? icon : null,
            Initial = info.ProcessName.Length > 0 ? info.ProcessName[..1].ToUpperInvariant() : "?",
            Title = info.Title,
            ProcessName = info.ProcessName,
            IsMinimized = info.IsMinimized,
        };
        // 图标不在这里等：先显示首字母，图标从线程池取回来再补
        if (!_iconCache.ContainsKey(info.ProcessName)) RequestIcon(info.ProcessName, info.Handle);
        return vm;
    }

    private void RequestIcon(string processName, IntPtr hwnd)
    {
        if (_iconCache.ContainsKey(processName) || !_iconRequested.Add(processName)) return;
        lock (_iconGate)
        {
            _iconQueue.Enqueue((processName, hwnd));
            if (_iconWorkerRunning) return;
            _iconWorkerRunning = true;
        }
        ThreadPool.QueueUserWorkItem(_ => DrainIcons());
    }

    private void DrainIcons()
    {
        while (true)
        {
            (string Proc, IntPtr Hwnd) item;
            lock (_iconGate)
            {
                if (_iconQueue.Count == 0) { _iconWorkerRunning = false; return; }
                item = _iconQueue.Dequeue();
            }

            Bitmap? bmp = null;
            try
            {
                var hIcon = WindowEnumerator.GetWindowIcon(item.Hwnd);
                if (hIcon != IntPtr.Zero)
                {
                    using var icon = Icon.FromHandle(hIcon);
                    var tmp = new Bitmap(32, 32);
                    using (var g = Graphics.FromImage(tmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawIcon(icon, new Rectangle(0, 0, 32, 32));
                    }
                    bmp = tmp;
                }
            }
            catch { /* 拿不到图标就用首字母 */ }

            var proc = item.Proc;
            var captured = bmp;
            Ui(() =>
            {
                _iconCache[proc] = captured;
                foreach (var d in _desktops)
                    foreach (var w in d.Windows)
                        if (string.Equals(w.ProcessName, proc, StringComparison.Ordinal)) w.Icon = captured;
                _list.Invalidate();
            });
        }
    }

    private void Ui(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); } catch { }
    }

    // ==================================================================
    // 行 / 卡片事件
    // ==================================================================
    private void OnDragFinished()
    {
        Reload();
        if (_pendingStatus is not null)
        {
            SetStatus(_pendingStatus);
            _pendingStatus = null;
        }
    }

    private void MoveWindowToDesktop(WindowItem win, DesktopItem target)
    {
        if (!_connected) return;
        string? err;
        try { err = _vd.MoveWindowToDesktop(win.Handle, target.Id); }
        catch (Exception ex) { SetStatus("移动失败：" + ex.Message); return; }

        var msg = err is null
            ? $"已把「{Trim(win.Title)}」移到 {target.DisplayName}"
            : $"移动失败：{err}";
        _pendingStatus = msg;
        SetStatus(msg);
        if (!_list.IsDragging)
        {
            Reload();
            SetStatus(msg);
            _pendingStatus = null;
        }
    }

    private void ActivateWindow(WindowItem vm)
    {
        if (!_connected) return;
        try
        {
            var current = _vd.GetCurrentDesktopId();
            if (vm.DesktopId != current)
            {
                var err = _vd.MoveWindowToDesktop(vm.Handle, current);
                if (err is not null) { SetStatus("移到当前桌面失败：" + err); return; }
                Reload();
                SetStatus("已把窗口移到当前桌面");
            }
            WindowEnumerator.Activate(vm.Handle);
        }
        catch (Exception ex) { SetStatus("激活失败：" + ex.Message); }
    }

    private void MoveToCurrent(WindowItem vm)
    {
        if (!_connected) return;
        try
        {
            var current = _vd.GetCurrentDesktopId();
            var err = _vd.MoveWindowToDesktop(vm.Handle, current);
            Reload();
            SetStatus(err is null ? "已移到当前桌面" : "移动失败：" + err);
        }
        catch (Exception ex) { SetStatus("移动失败：" + ex.Message); }
    }

    private void MinimizeWindow(WindowItem vm)
    {
        WindowEnumerator.Minimize(vm.Handle);
        Reload();
    }

    private void CloseWindow(WindowItem vm)
    {
        WindowEnumerator.Close(vm.Handle);
        Thread.Sleep(150);
        Reload();
    }

    private void CommitRename(DesktopItem desk, string raw)
    {
        if (!_connected) return;
        var text = (raw ?? "").Trim();
        if (text == desk.Name) return;

        var err = _vd.RenameDesktop(desk.Id, text);
        if (err is null)
        {
            Reload();
            SetStatus(text.Length == 0
                ? $"{desk.Label} 已恢复系统默认名"
                : $"{desk.Label} 已改名为「{text}」");
        }
        else
        {
            SetStatus("改名失败：" + err);
        }
    }

    private void DeleteDesktop(DesktopItem vm)
    {
        if (!_connected) return;
        if (_desktops.Count <= 1)
        {
            SetStatus("至少需要保留一个桌面");
            return;
        }

        var fallback = _desktops.FirstOrDefault(d => d.Id != vm.Id);
        if (fallback is null) return;

        var answer = MessageBox.Show(this,
            $"删除 {vm.DisplayName}？\n\n该桌面上的 {vm.Windows.Count} 个窗口会被移动到 {fallback.DisplayName}。",
            "WinDesk", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK) return;

        var label = vm.DisplayName;
        try
        {
            _vd.RemoveDesktop(vm.Id, fallback.Id);
            Thread.Sleep(300);
            Reload();
            SetStatus($"已删除 {label}");
        }
        catch (Exception ex) { SetStatus("删除失败：" + ex.Message); }
    }

    private static string Trim(string s) => s.Length > 30 ? s[..30] + "…" : s;
}
