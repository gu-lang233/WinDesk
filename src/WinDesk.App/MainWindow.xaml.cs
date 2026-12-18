using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinDesk.Interop;

namespace WinDesk.App;

public partial class MainWindow : Window
{
    private readonly VirtualDesktopService _vd = new();
    private readonly ObservableCollection<DesktopVm> _desktops = [];
    private readonly Dictionary<Guid, DesktopVm> _deskMap = [];
    private readonly Dictionary<string, ImageSource?> _iconCache = [];
    private readonly DispatcherTimer _timer;
    private readonly HashSet<string> _iconRequested = [];
    private readonly object _iconGate = new();
    private readonly Queue<(string Proc, IntPtr Hwnd)> _iconQueue = new();
    private bool _iconWorkerRunning;
    private bool _startupApplied;
    private string _iid = "";

    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private bool _connected;
    private bool _dragging;
    private bool _suppressRefresh;
    private Point _dragStart;
    private WindowVm? _dragVm;
    private WindowVm? _menuVm;

    public MainWindow()
    {
        StartupTrace.Mark("mw.ctor.start");
        InitializeComponent();
        StartupTrace.Mark("mw.xaml");
        DesktopList.ItemsSource = _desktops;

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1500) };
        _timer.Tick += (_, _) => Refresh();

        Loaded += OnLoaded;
        ContentRendered += (_, _) => StartupTrace.Mark("contentRendered");
        CompositionTarget.Rendering += OnFirstRender;
        Closing += (_, _) => { _timer.Stop(); _vd.Dispose(); };
    }

    private void OnFirstRender(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnFirstRender;
        StartupTrace.Mark("first.frame");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        StartupTrace.Mark("hwnd.init");
        base.OnSourceInitialized(e);
    }

    // ==================================================================
    // 生命周期
    // ==================================================================
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        StartupTrace.Mark("mw.loaded.start");
        // 预扫在后台线程早就跑完了，这里直接取结果挂上行（只花十几毫秒），
        // 让第一帧就带着内容一起画出来，不去多等一帧。
        ApplyStartup();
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
            StatusText.Text = "初始化失败：" + ex.Message;
            return;
        }
        if (snap.Error is not null)
        {
            _connected = false;
            StatusText.Text = "初始化失败：" + snap.Error;
            MessageBox.Show(
                "无法连接虚拟桌面接口：\n\n" + snap.Error,
                "WinDesk", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            _connected = true;
            _iid = snap.Iid;
            SyncDesktops(snap.Desktops, snap.CurrentDesktopId);
            SyncWindows(snap.Desktops, snap.Windows);
            StartupTrace.Mark("apply.synced");

            var curVm = _desktops.FirstOrDefault(d => d.Id == snap.CurrentDesktopId);
            CurrentDesktopText.Text = curVm is null
                ? "当前桌面：未知"
                : $"当前桌面：{curVm.DisplayName}（保持不动）";
            StatusText.Text =
                $"接口 {ShortIid(snap.Iid)}  ·  桌面 {snap.Desktops.Count} 个  ·  窗口 {snap.Windows.Count} 个  ·  刷新于 {DateTime.Now:HH:mm:ss}";

            _timer.Start();
            CompositionTarget.Rendering += OnRowsRendered;
            StartupTrace.Mark("apply.end");

            // UI 线程自己的 _vd 等空闲再连，别挡首帧
            _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try { if (_connected) _vd.Connect(); } catch { }
            }));
        }
        catch (Exception ex)
        {
            _connected = false;
            StatusText.Text = "初始化失败：" + ex.Message;
        }
    }

    private void OnRowsRendered(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnRowsRendered;
        StartupTrace.Mark("rows.frame");
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void NewDesktop_Click(object sender, RoutedEventArgs e)
    {
        if (!_connected) return;
        try
        {
            _suppressRefresh = true;
            _vd.CreateDesktop();
            Thread.Sleep(250);
            Refresh();
            StatusText.Text = "已新建桌面（未切换）。把窗口拖过去即可。";
        }
        catch (Exception ex) { StatusText.Text = "新建桌面失败：" + ex.Message; }
        finally { _suppressRefresh = false; }
    }

    // ==================================================================
    // 数据刷新（差量更新，避免整表重建导致闪烁）
    // ==================================================================
    private void Refresh()
    {
        if (!_connected || _dragging || _suppressRefresh) return;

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
            StartupTrace.Mark("refresh.sync");

            var curVm = _desktops.FirstOrDefault(d => d.Id == current);
            CurrentDesktopText.Text = curVm is null
                ? "当前桌面：未知"
                : $"当前桌面：{curVm.DisplayName}（保持不动）";
            StatusText.Text =
                $"接口 {ShortIid()}  ·  桌面 {desks.Count} 个  ·  窗口 {windows.Count} 个  ·  刷新于 {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            StatusText.Text = "刷新失败，尝试重连：" + ex.Message;
            try { _vd.Connect(); } catch { _connected = false; }
        }
    }

    private string ShortIid() => ShortIid(_vd.VariantInfo.Iid);
    private static string ShortIid(string s) => s.Length >= 8 ? s[..8] : s;

    private void SyncDesktops(IReadOnlyList<DesktopInfo> desks, Guid current)
    {
        var seen = new HashSet<Guid>();
        var ordered = new List<DesktopVm>(desks.Count);

        foreach (var d in desks)
        {
            seen.Add(d.Id);
            if (!_deskMap.TryGetValue(d.Id, out var vm))
            {
                vm = new DesktopVm(d.Id, d.Index, d.Name, d.Id == current);
                _deskMap[d.Id] = vm;
                _desktops.Add(vm);
            }
            else
            {
                vm.Index = d.Index;
                vm.Name = d.Name;
                vm.IsCurrent = d.Id == current;
            }
            ordered.Add(vm);
        }

        foreach (var gone in _deskMap.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _desktops.Remove(_deskMap[gone]);
            _deskMap.Remove(gone);
        }

        for (var i = 0; i < ordered.Count; i++)
        {
            var idx = _desktops.IndexOf(ordered[i]);
            if (idx >= 0 && idx != i) _desktops.Move(idx, i);
        }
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

            var newOrder = new List<WindowVm>(desired.Count);
            foreach (var info in desired)
            {
                if (existing.TryGetValue(info.Handle, out var w))
                {
                    w.Title = info.Title;
                    w.ProcessName = info.ProcessName;
                    w.IsMinimized = info.IsMinimized;
                    newOrder.Add(w);
                }
                else
                {
                    var nv = MakeWindowVm(info, desk.Id);
                    vm.Windows.Add(nv);
                    newOrder.Add(nv);
                }
            }

            for (var i = 0; i < newOrder.Count; i++)
            {
                var idx = vm.Windows.IndexOf(newOrder[i]);
                if (idx >= 0 && idx != i) vm.Windows.Move(idx, i);
            }
        }
    }

    private WindowVm MakeWindowVm(WindowInfo info, Guid desktopId)
    {
        var vm = new WindowVm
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

            ImageSource? src = null;
            try
            {
                var hIcon = WindowEnumerator.GetWindowIcon(item.Hwnd);
                if (hIcon != IntPtr.Zero)
                {
                    var bs = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty,
                        BitmapSizeOptions.FromWidthAndHeight(16, 16));
                    bs.Freeze();
                    src = bs;
                }
            }
            catch { /* 拿不到图标就用首字母 */ }

            var proc = item.Proc;
            var captured = src;
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _iconCache[proc] = captured;
                foreach (var d in _desktops)
                    foreach (var w in d.Windows)
                        if (string.Equals(w.ProcessName, proc, StringComparison.Ordinal)) w.Icon = captured;
            }));
        }
    }

    // ==================================================================
    // 拖拽：把窗口行拖到目标桌面卡片上
    // ==================================================================
    private void Row_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => _dragStart = e.GetPosition(null);

    private void Row_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragging) return;

        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        if (sender is not FrameworkElement fe || fe.DataContext is not WindowVm vm) return;

        _dragVm = vm;
        _dragging = true;
        try
        {
            var data = new DataObject("WinDesk.Window", vm.Handle.ToInt64().ToString());
            DragDrop.DoDragDrop(fe, data, DragDropEffects.Move);
        }
        finally
        {
            _dragging = false;
            _dragVm = null;
            Refresh();
        }
    }

    private void Desktop_DragEnter(object sender, DragEventArgs e) => SetDropHighlight(sender, true);

    private void Desktop_DragOver(object sender, DragEventArgs e)
    {
        if (sender is Border b && b.Tag is DesktopVm target && _dragVm is not null && _dragVm.DesktopId != target.Id)
            e.Effects = DragDropEffects.Move;
        else
            e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void Desktop_DragLeave(object sender, DragEventArgs e) => SetDropHighlight(sender, false);

    private void SetDropHighlight(object sender, bool on)
    {
        if (sender is not Border b) return;
        b.BorderBrush = on ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("BorderBrush2");
        b.BorderThickness = new Thickness(on ? 2 : 1);
    }

    private void Desktop_Drop(object sender, DragEventArgs e)
    {
        SetDropHighlight(sender, false);
        if (sender is not Border b || b.Tag is not DesktopVm target) return;
        if (_dragVm is not { } vm) return;
        if (vm.DesktopId == target.Id) { e.Handled = true; return; }

        var err = _vd.MoveWindowToDesktop(vm.Handle, target.Id);
        StatusText.Text = err is null
            ? $"已把「{Trim(vm.Title)}」移到 {target.DisplayName}"
            : $"移动失败：{err}";

        e.Handled = true;
        Refresh();
    }

    private static string Trim(string s) => s.Length > 30 ? s[..30] + "…" : s;

    // ==================================================================
    // 行操作
    // ==================================================================
    private void Row_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        => _menuVm = sender is FrameworkElement fe ? fe.DataContext as WindowVm : null;

    private void Row_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.DataContext is WindowVm vm)
        {
            ActivateWindow(vm);
            e.Handled = true;
        }
    }

    private void Activate_Click(object sender, RoutedEventArgs e)
    {
        if (_menuVm is not { } vm) return;
        ActivateWindow(vm);
    }

    /// <summary>激活：若窗口在别的桌面，先把它移到当前桌面再激活（不会跳转桌面）。</summary>
    private void ActivateWindow(WindowVm vm)
    {
        try
        {
            var current = _vd.GetCurrentDesktopId();
            if (vm.DesktopId != current)
            {
                var err = _vd.MoveWindowToDesktop(vm.Handle, current);
                if (err is not null) { StatusText.Text = "移到当前桌面失败：" + err; return; }
                StatusText.Text = "已把窗口移到当前桌面";
                Refresh();
            }
            WindowEnumerator.Activate(vm.Handle);
        }
        catch (Exception ex) { StatusText.Text = "激活失败：" + ex.Message; }
    }

    private void MoveToCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (_menuVm is not { } vm) return;
        try
        {
            var current = _vd.GetCurrentDesktopId();
            var err = _vd.MoveWindowToDesktop(vm.Handle, current);
            StatusText.Text = err is null ? "已移到当前桌面" : "移动失败：" + err;
            Refresh();
        }
        catch (Exception ex) { StatusText.Text = "移动失败：" + ex.Message; }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        if (_menuVm is not { } vm) return;
        WindowEnumerator.Minimize(vm.Handle);
        Refresh();
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e)
    {
        if (_menuVm is not { } vm) return;
        WindowEnumerator.Close(vm.Handle);
        Thread.Sleep(150);
        Refresh();
    }

    // ==================================================================
    // 重命名桌面
    // ==================================================================
    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.DataContext is DesktopVm vm)
        {
            BeginRename(vm);
            e.Handled = true;
        }
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is DesktopVm vm) BeginRename(vm);
    }

    private void BeginRename(DesktopVm vm)
    {
        if (!_connected) return;
        foreach (var other in _desktops) other.IsEditing = false;
        vm.BeginEdit();
    }

    private void EditBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box || !box.IsVisible) return;

        // 点 ✎ 之后按钮（Focusable=False）不会抢焦点，但排版/输入队列还会跑一轮，
        // 所以 Input 优先级抓一次、ApplicationIdle 再兜一次，避免刚出现就被 LostFocus 收掉。
        void Grab()
        {
            if (!box.IsVisible) return;
            box.Focus();
            box.SelectAll();
        }
        box.Dispatcher.BeginInvoke(new Action(Grab), DispatcherPriority.Input);
        box.Dispatcher.BeginInvoke(new Action(Grab), DispatcherPriority.ApplicationIdle);
    }

    private void EditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not DesktopVm vm) return;

        if (e.Key == Key.Enter) { CommitRename(vm, box.Text); e.Handled = true; }
        else if (e.Key == Key.Escape) { vm.CancelEdit(); e.Handled = true; }
    }

    private void EditBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box && box.DataContext is DesktopVm vm && vm.IsEditing)
            CommitRename(vm, box.Text);
    }

    private void CommitRename(DesktopVm vm, string raw)
    {
        var text = (raw ?? "").Trim();
        vm.IsEditing = false;
        if (text == vm.Name) return;

        var err = _vd.RenameDesktop(vm.Id, text);
        if (err is null)
        {
            Refresh();
            StatusText.Text = text.Length == 0
                ? $"{vm.Label} 已恢复系统默认名"
                : $"{vm.Label} 已改名为「{text}」";
        }
        else
        {
            StatusText.Text = "改名失败：" + err;
            vm.EditName = vm.Name;
        }
    }

    private void DeleteDesktop_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not DesktopVm vm) return;

        if (_desktops.Count <= 1)
        {
            StatusText.Text = "至少需要保留一个桌面";
            return;
        }

        var fallback = _desktops.FirstOrDefault(d => d.Id != vm.Id);
        if (fallback is null) return;

        var answer = MessageBox.Show(
            $"删除 {vm.DisplayName}？\n\n该桌面上的 {vm.Count} 个窗口会被移动到 {fallback.DisplayName}。",
            "WinDesk", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;

        try
        {
            _vd.RemoveDesktop(vm.Id, fallback.Id);
            Thread.Sleep(300);
            Refresh();
            StatusText.Text = $"已删除 {vm.DisplayName}";
        }
        catch (Exception ex) { StatusText.Text = "删除失败：" + ex.Message; }
    }
}
