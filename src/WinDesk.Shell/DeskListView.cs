using System.Drawing.Drawing2D;

namespace WinDesk.Shell;

/// <summary>
/// 桌面卡片列表：整块自绘（GDI+），不建子控件，
/// 刷新只重画，不触碰 WinForms 布局引擎。
/// </summary>
public sealed class DeskListView : ScrollableControl
{
    private const TextFormatFlags LineFlags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
        | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.Left;
    private const TextFormatFlags CenterFlags = TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter
        | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;

    private float _s = 1f;
    private Font _fName = new("Microsoft YaHei UI", 9.75f, FontStyle.Bold);
    private Font _fText = new("Microsoft YaHei UI", 9f);
    private Font _fSmall = new("Microsoft YaHei UI", 8.25f);
    private Font _fTiny = new("Microsoft YaHei UI", 8f);
    private Font _fGlyph = new("Segoe UI Symbol", 9f);
    private Font _fBold = new("Microsoft YaHei UI", 8.5f, FontStyle.Bold);

    private void RebuildFonts(float scale)
    {
        var old = new[] { _fName, _fText, _fSmall, _fTiny, _fGlyph, _fBold };
        _fName = new Font("Microsoft YaHei UI", 9.75f * scale, FontStyle.Bold);
        _fText = new Font("Microsoft YaHei UI", 9f * scale);
        _fSmall = new Font("Microsoft YaHei UI", 8.25f * scale);
        _fTiny = new Font("Microsoft YaHei UI", 8f * scale);
        _fGlyph = new Font("Segoe UI Symbol", 9f * scale);
        _fBold = new Font("Microsoft YaHei UI", 8.5f * scale, FontStyle.Bold);
        foreach (var f in old) f.Dispose();
    }

    private List<DesktopItem> _desktops = [];
    private List<CardLayout> _layout = [];
    private bool _firstPaint = true;

    private WindowItem? _hoverWin;
    private DesktopItem? _hoverBtnDesk;
    private HitKind _hoverBtnKind;

    private WindowItem? _dragItem;
    private WindowItem? _dragCandidate;
    private WindowItem? _dragFrom;
    private Point _dragStart;
    private DesktopItem? _dropDesk;

    private TextBox? _editBox;
    private DesktopItem? _editDesk;
    private bool _closingEdit;

    public bool IsDragging { get; private set; }

    public event Action<DesktopItem, string>? RenameCommitted;
    public event Action<DesktopItem>? DeleteRequested;
    public event Action<WindowItem>? ActivateRequested;
    public event Action<WindowItem>? MoveToCurrentRequested;
    public event Action<WindowItem>? MinimizeRequested;
    public event Action<WindowItem>? CloseWindowRequested;
    public event Action<WindowItem, DesktopItem>? MoveRequested;
    public event Action? DragFinished;

    public DeskListView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw | ControlStyles.StandardClick | ControlStyles.StandardDoubleClick, true);
        BackColor = Palette.Bg;
        AllowDrop = true;
        AutoScroll = true;
        TabStop = true;
    }

    // ==================================================================
    // 布局
    // ==================================================================
    private enum HitKind { None, Card, Row, EditButton, DeleteButton, Name }

    private readonly record struct HitInfo(HitKind Kind, DesktopItem? Desk, WindowItem? Win);

    private sealed class CardLayout
    {
        public DesktopItem Desk = null!;
        public Rectangle Bounds;
        public Rectangle Header;
        public Rectangle NameRect;
        public Rectangle EditRect;
        public Rectangle BadgeRect;
        public Rectangle CountRect;
        public Rectangle DeleteRect;
        public Rectangle EmptyRect;
        public List<RowLayout> Rows = [];
    }

    private sealed class RowLayout
    {
        public WindowItem Win = null!;
        public Rectangle Bounds;
        public Rectangle IconRect;
        public Rectangle TitleRect;
        public Rectangle ProcRect;
        public Rectangle MinRect;
    }

    private int S(float v) => (int)Math.Round(v * _s);

    private void UpdateScale()
    {
        var s = DeviceDpi / 96f;
        if (s < 0.5f) s = 1f;
        if (Math.Abs(s - _s) > 0.001f)
        {
            _s = s;
            RebuildFonts(s);
        }
    }

    private void BuildLayout()
    {
        var list = new List<CardLayout>();
        int padX = S(14), top = S(12), gap = S(12);
        int sb = VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0;
        int availW = Math.Max(S(240), ClientSize.Width - sb - padX * 2);
        int headerH = S(44), rowPad = S(6), rowH = S(44), rowGap = S(4);
        int y = top;

        foreach (var desk in _desktops)
        {
            var card = new CardLayout { Desk = desk };
            int x = padX;

            int hx = x + S(12);
            var nameSize = TextRenderer.MeasureText(desk.DisplayName, _fName, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            int nameW = Math.Min(nameSize.Width + S(4), S(280));
            card.NameRect = new Rectangle(hx, y + S(11), nameW, S(22));

            int bx = hx + nameW + S(8);
            card.EditRect = new Rectangle(bx, y + S(11), S(26), S(22));
            bx += S(26);
            card.BadgeRect = Rectangle.Empty;
            if (desk.IsCurrent)
            {
                bx += S(8);
                card.BadgeRect = new Rectangle(bx, y + S(11), S(42), S(20));
                bx += S(42);
            }
            card.CountRect = new Rectangle(bx + S(12), y + S(11), S(160), S(22));
            card.DeleteRect = new Rectangle(x + availW - S(12) - S(46), y + S(11), S(46), S(22));

            int ry = y + headerH + rowPad;
            int cardH;
            if (desk.Windows.Count > 0)
            {
                foreach (var win in desk.Windows)
                {
                    var rl = new RowLayout { Win = win };
                    var rb = new Rectangle(x + rowPad, ry, availW - rowPad * 2, rowH);
                    rl.Bounds = rb;
                    rl.IconRect = new Rectangle(rb.X + S(10), ry + (rowH - S(22)) / 2, S(22), S(22));
                    int tx = rl.IconRect.Right + S(9);
                    int right = rb.Right - S(64);
                    int tw = Math.Max(S(40), right - tx);
                    rl.TitleRect = new Rectangle(tx, ry + S(4), tw, S(20));
                    rl.ProcRect = new Rectangle(tx, ry + S(23), tw, S(16));
                    rl.MinRect = new Rectangle(rb.Right - S(10) - S(50), ry + (rowH - S(16)) / 2, S(50), S(16));
                    card.Rows.Add(rl);
                    ry += rowH + rowGap;
                }
                cardH = headerH + rowPad + desk.Windows.Count * rowH + (desk.Windows.Count - 1) * rowGap + rowPad;
            }
            else
            {
                card.EmptyRect = new Rectangle(x + S(14), y + headerH + S(8), availW - S(28), S(22));
                cardH = headerH + S(42);
            }

            card.Bounds = new Rectangle(x, y, availW, cardH);
            card.Header = new Rectangle(x + 1, y + 1, availW - 2, headerH - 1);
            list.Add(card);
            y += cardH + gap;
        }

        _layout = list;
    }

    private int CalcContentHeight()
    {
        int top = S(12), gap = S(12);
        int headerH = S(44), rowPad = S(6), rowH = S(44), rowGap = S(4);
        int h = top;
        foreach (var d in _desktops)
        {
            h += d.Windows.Count > 0
                ? headerH + rowPad + d.Windows.Count * rowH + (d.Windows.Count - 1) * rowGap + rowPad
                : headerH + S(42);
            h += gap;
        }
        if (_desktops.Count > 0) h -= gap;
        return Math.Max(0, h + top);
    }

    private void UpdateScroll()
    {
        var want = new Size(0, CalcContentHeight());
        if (AutoScrollMinSize != want) AutoScrollMinSize = want;
    }

    public void SetDesktops(List<DesktopItem> desktops)
    {
        _desktops = desktops;
        if (_editDesk is not null && !_desktops.Contains(_editDesk)) CancelEdit();
        BuildLayout();
        UpdateScroll();
        RepositionEdit();
        Invalidate();
    }

    // ==================================================================
    // 绘制
    // ==================================================================
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Palette.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        if (_layout.Count == 0 && _desktops.Count > 0) BuildLayout();

        foreach (var card in _layout) DrawCard(g, card);

        if (_firstPaint)
        {
            _firstPaint = false;
            StartupTrace.Mark("rows.frame");
            StartupTrace.Mark("contentRendered");
        }
    }

    private void DrawCard(Graphics g, CardLayout card)
    {
        var desk = card.Desk;
        var off = AutoScrollPosition;
        Rectangle R(Rectangle r) => new(r.X + off.X, r.Y + off.Y, r.Width, r.Height);
        var bounds = R(card.Bounds);
        if (bounds.Bottom < 0 || bounds.Top > ClientSize.Height) return;

        using (var p = RoundButton.RoundRect(bounds, S(8)))
        using (var b = new SolidBrush(Palette.CardBg))
            g.FillPath(b, p);

        var header = R(card.Header);
        using (var p = TopRoundRect(header, S(7)))
        using (var b = new SolidBrush(Palette.CardHeadBg))
            g.FillPath(b, p);

        bool hot = _dropDesk is not null && _dropDesk.Id == desk.Id;
        using (var p = RoundButton.RoundRect(bounds, S(8)))
        using (var pen = new Pen(hot ? Palette.Accent : Palette.Border, hot ? S(2) : 1f))
            g.DrawPath(pen, p);

        // ---- 头部 ----
        bool editing = ReferenceEquals(_editDesk, desk);
        if (!editing)
        {
            TextRenderer.DrawText(g, desk.DisplayName, _fName, R(card.NameRect), Palette.Fg, LineFlags);
            DrawSmallButton(g, R(card.EditRect), "✎", _fGlyph,
                _hoverBtnKind == HitKind.EditButton && ReferenceEquals(_hoverBtnDesk, desk), false);

            if (desk.IsCurrent)
            {
                var br = R(card.BadgeRect);
                using (var p = RoundButton.RoundRect(br, S(3)))
                using (var b = new SolidBrush(Palette.AccentDim))
                    g.FillPath(b, p);
                TextRenderer.DrawText(g, "当前", _fTiny, br, Palette.AccentText, CenterFlags);
            }

            TextRenderer.DrawText(g, $"{desk.Windows.Count} 个窗口", _fSmall, R(card.CountRect), Palette.Dim, LineFlags);
        }

        DrawSmallButton(g, R(card.DeleteRect), "删除", _fSmall,
            _hoverBtnKind == HitKind.DeleteButton && ReferenceEquals(_hoverBtnDesk, desk), false);

        // ---- 窗口行 ----
        foreach (var rl in card.Rows)
        {
            var rb = R(rl.Bounds);
            if (rb.Bottom < 0 || rb.Top > ClientSize.Height) continue;

            bool hover = ReferenceEquals(_hoverWin, rl.Win);
            using (var p = RoundButton.RoundRect(rb, S(5)))
            using (var b = new SolidBrush(hover ? Palette.RowHoverBg : Palette.RowBg))
                g.FillPath(b, p);

            var ir = R(rl.IconRect);
            if (rl.Win.Icon is not null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(rl.Win.Icon, ir);
            }
            else
            {
                using var p = RoundButton.RoundRect(ir, S(4));
                using var b = new SolidBrush(Palette.IconBg);
                g.FillPath(b, p);
                TextRenderer.DrawText(g, rl.Win.Initial, _fBold, ir, Palette.Dim, CenterFlags);
            }

            TextRenderer.DrawText(g, rl.Win.Title, _fText, R(rl.TitleRect), Palette.Fg, LineFlags);
            TextRenderer.DrawText(g, rl.Win.ProcessName, _fTiny, R(rl.ProcRect), Palette.Dim, LineFlags);
            if (rl.Win.IsMinimized)
                TextRenderer.DrawText(g, "最小化", _fTiny, R(rl.MinRect), Palette.Warn, CenterFlags);
        }

        if (desk.Windows.Count == 0)
            TextRenderer.DrawText(g, "把窗口拖到这里即可移入此桌面", _fSmall, R(card.EmptyRect), Palette.EmptyFg, LineFlags);
    }

    private void DrawSmallButton(Graphics g, Rectangle r, string text, Font font, bool hover, bool down)
    {
        using (var p = RoundButton.RoundRect(r, S(5)))
        {
            using (var b = new SolidBrush(down ? Palette.BtnDownBg : hover ? Palette.BtnHoverBg : Palette.BtnBg))
                g.FillPath(b, p);
            using (var pen = new Pen(Palette.Border))
                g.DrawPath(pen, p);
        }
        TextRenderer.DrawText(g, text, font, r, Palette.Fg, CenterFlags);
    }

    private static GraphicsPath TopRoundRect(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        if (r.Width <= 0 || r.Height <= 0) return p;
        var d = radius * 2;
        if (d <= 0 || d > r.Width || d > r.Height) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddLine(r.Right, r.Y + radius, r.Right, r.Bottom);
        p.AddLine(r.Right, r.Bottom, r.X, r.Bottom);
        p.AddLine(r.X, r.Bottom, r.X, r.Y + radius);
        p.CloseFigure();
        return p;
    }

    // ==================================================================
    // 命中测试 / 鼠标
    // ==================================================================
    private Point ToContent(Point client) => new(client.X - AutoScrollPosition.X, client.Y - AutoScrollPosition.Y);

    private HitInfo HitTest(Point client)
    {
        var pt = ToContent(client);
        foreach (var card in _layout)
        {
            if (!card.Bounds.Contains(pt)) continue;
            foreach (var rl in card.Rows)
                if (rl.Bounds.Contains(pt)) return new HitInfo(HitKind.Row, card.Desk, rl.Win);
            if (card.EditRect.Contains(pt)) return new HitInfo(HitKind.EditButton, card.Desk, null);
            if (card.DeleteRect.Contains(pt)) return new HitInfo(HitKind.DeleteButton, card.Desk, null);
            if (card.NameRect.Contains(pt)) return new HitInfo(HitKind.Name, card.Desk, null);
            return new HitInfo(HitKind.Card, card.Desk, null);
        }
        return default;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (_editBox is not null && !_editBox.Bounds.Contains(e.Location)) CommitEdit();

        var hit = HitTest(e.Location);
        if (e.Button == MouseButtons.Right)
        {
            if (hit.Kind == HitKind.Row && hit.Win is not null) ShowRowMenu(hit.Win, e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        if (e.Clicks >= 2)
        {
            if (hit.Kind == HitKind.Row && hit.Win is not null) { ActivateRequested?.Invoke(hit.Win); return; }
            if (hit.Kind == HitKind.Name && hit.Desk is not null) { BeginRename(hit.Desk); return; }
            if (hit.Kind == HitKind.EditButton && hit.Desk is not null) { BeginRename(hit.Desk); return; }
            return;
        }

        switch (hit.Kind)
        {
            case HitKind.Row when hit.Win is not null:
                _dragCandidate = hit.Win;
                _dragFrom = hit.Win;
                _dragStart = e.Location;
                break;
            case HitKind.EditButton when hit.Desk is not null:
                BeginRename(hit.Desk);
                break;
            case HitKind.DeleteButton when hit.Desk is not null:
                DeleteRequested?.Invoke(hit.Desk);
                break;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragCandidate = null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (_dragCandidate is not null && e.Button == MouseButtons.Left)
        {
            var dx = Math.Abs(e.X - _dragStart.X);
            var dy = Math.Abs(e.Y - _dragStart.Y);
            if (dx >= SystemInformation.DragSize.Width || dy >= SystemInformation.DragSize.Height)
            {
                var win = _dragCandidate;
                _dragCandidate = null;
                _dragItem = win;
                IsDragging = true;
                try
                {
                    var data = new DataObject("WinDesk.Window", win.Handle.ToInt64().ToString());
                    DoDragDrop(data, DragDropEffects.Move);
                }
                finally
                {
                    IsDragging = false;
                    _dragItem = null;
                    _dragFrom = null;
                    _dropDesk = null;
                    Invalidate();
                    DragFinished?.Invoke();
                }
                return;
            }
        }

        var hit = HitTest(e.Location);
        var hw = hit.Kind == HitKind.Row ? hit.Win : null;
        var hd = hit.Kind is HitKind.EditButton or HitKind.DeleteButton ? hit.Desk : null;
        var hk = hit.Kind is HitKind.EditButton or HitKind.DeleteButton ? hit.Kind : HitKind.None;
        if (!ReferenceEquals(hw, _hoverWin) || !ReferenceEquals(hd, _hoverBtnDesk) || hk != _hoverBtnKind)
        {
            _hoverWin = hw;
            _hoverBtnDesk = hd;
            _hoverBtnKind = hk;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverWin = null;
        _hoverBtnDesk = null;
        _hoverBtnKind = HitKind.None;
        Invalidate();
    }

    private void ShowRowMenu(WindowItem win, Point screenClientPt)
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            BackColor = Palette.CardHeadBg,
            ForeColor = Palette.Fg,
            ShowImageMargin = false,
            Font = _fText,
        };
        ToolStripItem Add(string text, Action act)
        {
            var item = new ToolStripMenuItem(text) { ForeColor = Palette.Fg };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
            return item;
        }
        Add("移到当前桌面", () => MoveToCurrentRequested?.Invoke(win));
        menu.Items.Add(new ToolStripSeparator());
        Add("激活", () => ActivateRequested?.Invoke(win));
        Add("最小化", () => MinimizeRequested?.Invoke(win));
        menu.Items.Add(new ToolStripSeparator());
        Add("关闭窗口", () => CloseWindowRequested?.Invoke(win));
        menu.Show(this, screenClientPt);
    }

    // ==================================================================
    // 拖拽
    // ==================================================================
    private DesktopItem? CardAt(Point client)
    {
        var pt = ToContent(client);
        foreach (var card in _layout)
            if (card.Bounds.Contains(pt)) return card.Desk;
        return null;
    }

    private void SetDropTarget(DesktopItem? desk)
    {
        if (ReferenceEquals(_dropDesk, desk)) return;
        _dropDesk = desk;
        Invalidate();
    }

    private void UpdateDragEffect(DragEventArgs e)
    {
        if (_dragItem is null) { e.Effect = DragDropEffects.None; SetDropTarget(null); return; }
        var client = PointToClient(new Point(e.X, e.Y));
        var desk = CardAt(client);
        if (desk is not null && desk.Id != _dragItem.DesktopId)
        {
            e.Effect = DragDropEffects.Move;
            SetDropTarget(desk);
        }
        else
        {
            e.Effect = DragDropEffects.None;
            SetDropTarget(null);
        }
    }

    protected override void OnDragEnter(DragEventArgs drgevent)
    {
        base.OnDragEnter(drgevent);
        UpdateDragEffect(drgevent);
    }

    protected override void OnDragOver(DragEventArgs drgevent)
    {
        base.OnDragOver(drgevent);
        UpdateDragEffect(drgevent);
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        SetDropTarget(null);
    }

    protected override void OnDragDrop(DragEventArgs drgevent)
    {
        base.OnDragDrop(drgevent);
        var win = _dragItem;
        var client = PointToClient(new Point(drgevent.X, drgevent.Y));
        var desk = CardAt(client);
        SetDropTarget(null);
        if (win is not null && desk is not null && desk.Id != win.DesktopId)
            MoveRequested?.Invoke(win, desk);
    }

    // ==================================================================
    // 滚动
    // ==================================================================
    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        RepositionEdit();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        BuildLayout();
        UpdateScroll();
        RepositionEdit();
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateScale();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateScale();
        BuildLayout();
        UpdateScroll();
        RepositionEdit();
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
    }

    // ==================================================================
    // 改名（内嵌 TextBox）
    // ==================================================================
    public void BeginRename(DesktopItem desk)
    {
        if (_editBox is not null)
        {
            if (ReferenceEquals(_editDesk, desk)) { _editBox.Focus(); _editBox.SelectAll(); return; }
            CommitEdit();
        }
        BuildLayout();
        var card = _layout.FirstOrDefault(c => ReferenceEquals(c.Desk, desk));
        if (card is null) return;

        var r = card.NameRect;
        var box = new TextBox
        {
            Text = desk.Name,
            Bounds = new Rectangle(r.X + AutoScrollPosition.X, r.Y + AutoScrollPosition.Y - S(2), S(170), r.Height + S(4)),
            Font = _fSmall,
            BackColor = Palette.EditBg,
            ForeColor = Palette.Fg,
            BorderStyle = BorderStyle.FixedSingle,
            AutoSize = false,
            MaxLength = 120,
        };
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; e.Handled = true; CommitEdit(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; e.Handled = true; CancelEdit(); }
        };
        box.LostFocus += (_, _) => { if (!_closingEdit) CommitEdit(); };
        _editDesk = desk;
        _editBox = box;
        Controls.Add(box);
        box.BringToFront();
        box.Focus();
        box.SelectAll();
        Invalidate();
    }

    private void RepositionEdit()
    {
        if (_editBox is null || _editDesk is null) return;
        var card = _layout.FirstOrDefault(c => ReferenceEquals(c.Desk, _editDesk));
        if (card is null) return;
        var r = card.NameRect;
        _editBox.Bounds = new Rectangle(r.X + AutoScrollPosition.X, r.Y + AutoScrollPosition.Y - S(2), S(170), r.Height + S(4));
    }

    public void CommitEdit()
    {
        if (_editBox is null) return;
        var box = _editBox;
        var desk = _editDesk;
        var text = box.Text;
        _closingEdit = true;
        try
        {
            Controls.Remove(box);
            box.Dispose();
        }
        finally
        {
            _closingEdit = false;
            _editBox = null;
            _editDesk = null;
        }
        Invalidate();
        if (desk is not null) RenameCommitted?.Invoke(desk, text);
    }

    public void CancelEdit()
    {
        if (_editBox is null) return;
        _closingEdit = true;
        try
        {
            Controls.Remove(_editBox);
            _editBox.Dispose();
        }
        finally
        {
            _closingEdit = false;
            _editBox = null;
            _editDesk = null;
        }
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _fName.Dispose(); _fText.Dispose(); _fSmall.Dispose(); _fTiny.Dispose(); _fGlyph.Dispose(); _fBold.Dispose();
        }
        base.Dispose(disposing);
    }

    // ==================================================================
    // 右键菜单深色渲染
    // ==================================================================
    private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new Table()) { RoundedEdges = false; }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var r = new Rectangle(Point.Empty, e.Item.Size);
            using var b = new SolidBrush(e.Item.Selected ? Palette.BtnHoverBg : Palette.CardHeadBg);
            e.Graphics.FillRectangle(b, r);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Palette.Border);
            var y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 6, y, e.Item.Width - 6, y);
        }

        private sealed class Table : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Palette.CardHeadBg;
            public override Color MenuBorder => Palette.Border;
            public override Color MenuItemBorder => Palette.Border;
            public override Color MenuItemSelected => Palette.BtnHoverBg;
            public override Color ImageMarginGradientBegin => Palette.CardHeadBg;
            public override Color ImageMarginGradientMiddle => Palette.CardHeadBg;
            public override Color ImageMarginGradientEnd => Palette.CardHeadBg;
            public override Color SeparatorDark => Palette.Border;
            public override Color SeparatorLight => Palette.Border;
        }
    }
}
