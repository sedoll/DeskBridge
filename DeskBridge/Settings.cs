// Shared look for DeskBridge windows: one family (Malgun Gothic), weight and size for hierarchy, one accent per role.
static class Ui
{
    public static readonly Color Window = Color.FromArgb(0xF5, 0xF6, 0xF8), Panel = Color.White,
        Ink = Color.FromArgb(0x1D, 0x24, 0x33), Muted = Color.FromArgb(0x69, 0x72, 0x8A), Line = Color.FromArgb(0xDD, 0xE1, 0xE8),
        Self = Color.FromArgb(0x2B, 0x59, 0xC3), Peer = Color.FromArgb(0x3E, 0x8E, 0x7E), Snap = Color.FromArgb(0xE9, 0xA8, 0x3A),
        Select = Color.FromArgb(0xE8, 0xEE, 0xFB), Error = Color.FromArgb(0xB4, 0x3A, 0x2F);
    public const string Family = "Malgun Gothic";
    // the exe's own icon (deskbridge.ico, embedded by ApplicationIcon)
    public static readonly Icon AppIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath) ?? SystemIcons.Application;
    public static readonly Font Body = new(Family, 9.5f), Heading = new(Family, 10.5f, FontStyle.Bold),
        Hint = new(Family, 8.75f), Strong = new(Family, 9.5f, FontStyle.Bold);

    public static Label Title(string text) => new() { Text = text, Font = Heading, ForeColor = Ink, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
    public static Label Note(string text, int width) =>
        new() { Text = text, Font = Hint, ForeColor = Muted, AutoSize = true, MaximumSize = new Size(width, 0), Margin = new Padding(0, 3, 0, 0) };

    public static Button Button(string text, bool primary)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Padding = new Padding(10, 3, 10, 3),
            BackColor = primary ? Self : Panel, ForeColor = primary ? Color.White : Ink, Font = primary ? Strong : Body,
        };
        b.FlatAppearance.BorderColor = primary ? Self : Line;
        b.FlatAppearance.MouseOverBackColor = primary ? ControlPaint.Dark(Self, 0.1f) : Select;
        return b;
    }

    public static System.Drawing.Drawing2D.GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 1) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

// Settings window: paired PCs (add by LAN discovery, remove), password, and drag-to-arrange screen layout. Saves on OK.
sealed class SettingsForm : Form
{
    public SettingsForm(Config cfg)
    {
        Text = "DeskBridge 설정";
        Icon = Ui.AppIcon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = Ui.Body;
        BackColor = Ui.Window;
        ForeColor = Ui.Ink;
        int S(int v) => LogicalToDeviceUnits(v);
        int side = S(330); // right column width

        var removed = new List<string>();
        var peers = new ListBox
        {
            Width = side, Height = S(44) * 3 + 2, BorderStyle = BorderStyle.FixedSingle, DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = S(44), IntegralHeight = false, BackColor = Ui.Panel,
        };
        foreach (var p in cfg.Peers) peers.Items.Add(p);
        peers.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            var p = (Peer)peers.Items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            var g = e.Graphics;
            using (var bg = new SolidBrush(sel ? Ui.Select : Ui.Panel)) g.FillRectangle(bg, e.Bounds);
            if (sel) using (var bar = new SolidBrush(Ui.Self)) g.FillRectangle(bar, e.Bounds.X, e.Bounds.Y, S(3), e.Bounds.Height);
            int x = e.Bounds.X + S(12), h = e.Bounds.Height / 2;
            TextRenderer.DrawText(g, p.Name != "" ? p.Name : "이름 모름", Ui.Strong, new Rectangle(x, e.Bounds.Y + S(4), e.Bounds.Width - x, h),
                Ui.Ink, TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, string.Join(", ", p.Addrs.Take(3)), Ui.Hint, new Rectangle(x, e.Bounds.Y + h + S(1), e.Bounds.Width - x - S(8), h - S(4)),
                Ui.Muted, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis);
        };
        var empty = Ui.Note("아직 연결된 PC가 없습니다. 아래에서 같은 네트워크의 PC를 찾아 추가하세요.", side);
        var peersTitle = Ui.Title("");
        void Count()
        {
            peersTitle.Text = $"연결된 PC ({peers.Items.Count}/{Config.MaxPeers})";
            empty.Visible = peers.Items.Count == 0;
        }
        Count();
        var remove = Ui.Button("연결 해제", false);
        remove.Enabled = false;
        peers.SelectedIndexChanged += (_, _) => remove.Enabled = peers.SelectedItem is Peer;

        var search = Ui.Button("같은 네트워크에서 찾기", false);
        var found = new CheckedListBox { Width = side, Height = S(64), CheckOnClick = true, BorderStyle = BorderStyle.FixedSingle, Visible = false };
        found.Format += (_, e) => { if (e.ListItem is Discovery.Found f) e.Value = $"{f.Name}  ({f.Addr})"; };
        var searchNote = Ui.Note("", side);
        searchNote.Visible = false;
        var manual = new TextBox { Text = cfg.Peer, Width = side, PlaceholderText = "Tailscale IP나 도메인, 쉼표로 여러 개" };

        var key = new TextBox { Text = cfg.Key, Width = side - S(70), UseSystemPasswordChar = true };
        var showKey = new CheckBox { Text = "보기", AutoSize = true, Margin = new Padding(S(8), S(4), 0, 0) };
        showKey.CheckedChanged += (_, _) => key.UseSystemPasswordChar = !showKey.Checked;
        var port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = Math.Clamp(cfg.Port, 1, 65535), Width = S(90) };

        var vs = SystemInformation.VirtualScreen;
        var me = cfg.Me ?? new Screen(cfg.DeviceId, Environment.MachineName, 0, 0, vs.Width, vs.Height);
        var layout = new LayoutBox
        {
            SelfId = cfg.DeviceId,
            Screens = cfg.Screens.Count > 0 ? [.. cfg.Screens.Select(s => s.Id == me.Id ? s with { W = vs.Width, H = vs.Height } : s)] : [me],
            Size = new Size(S(560), S(440)),
            Font = Ui.Strong,
            Margin = new Padding(0, S(8), 0, 0),
        };
        var ok = Ui.Button("저장", true);
        var cancel = Ui.Button("취소", false);
        cancel.DialogResult = DialogResult.Cancel;

        remove.Click += (_, _) =>
        {
            if (peers.SelectedItem is not Peer p) return;
            removed.Add(p.Id);
            peers.Items.Remove(p);
            layout.Remove(p.Id);
            Count();
        };
        search.Click += async (_, _) =>
        {
            search.Enabled = false;
            search.Text = "찾는 중...";
            searchNote.Visible = false;
            var list = await Task.Run(() => Discovery.Find((int)port.Value, cfg.DeviceId, 1500));
            found.Items.Clear();
            foreach (var f in list.Where(f => !peers.Items.OfType<Peer>().Any(p => p.Id == f.Id))) found.Items.Add(f, true);
            found.Visible = found.Items.Count > 0;
            searchNote.Text = found.Items.Count > 0
                ? "추가할 PC를 체크하고 저장하세요."
                : "새로 찾은 PC가 없습니다. 상대 PC에서 DeskBridge가 실행 중인지, 같은 공유기에 있는지, 방화벽에서 허용됐는지 확인하세요.";
            searchNote.ForeColor = found.Items.Count > 0 ? Ui.Muted : Ui.Error;
            searchNote.Visible = true;
            search.Text = "같은 네트워크에서 찾기";
            search.Enabled = true;
        };

        FlowLayoutPanel Stack(int top, params Control[] cs)
        {
            var p = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, top, 0, 0) };
            p.Controls.AddRange(cs);
            return p;
        }
        FlowLayoutPanel Line(params Control[] cs)
        {
            var p = new FlowLayoutPanel { WrapContents = false, AutoSize = true, Margin = new Padding(0, S(6), 0, 0) };
            p.Controls.AddRange(cs);
            return p;
        }
        Label Field(string text) => new() { Text = text, AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(0, S(10), 0, S(2)) };

        var left = Stack(0,
            Ui.Title("화면 배치"),
            Ui.Note("화면을 끌어서 실제 모니터 위치에 맞추세요. 바꾼 배치는 연결된 모든 PC에 적용됩니다.", S(560)),
            layout);
        var right = Stack(0,
            peersTitle, peers, empty, Line(remove),
            Stack(S(22), Ui.Title("PC 추가"), Line(search), found, searchNote,
                Field("다른 네트워크의 PC 주소"), manual,
                Ui.Note("같은 네트워크에서 한 번 연결하면 주소를 기억합니다. 이 칸은 다른 네트워크에서 처음 연결할 때만 필요합니다.", side)),
            Stack(S(22), Ui.Title("비밀번호"), Line(key, showKey),
                Ui.Note("모든 PC에 같은 비밀번호를 넣으세요 (8자 이상).", side),
                Line(new Label { Text = "포트", AutoSize = true, ForeColor = Ui.Muted, Margin = new Padding(0, S(4), S(8), 0) }, port)));
        foreach (Control c in right.Controls) c.Margin = c.Margin with { Left = 0 };
        right.Margin = new Padding(S(28), 0, 0, 0);

        var body = new FlowLayoutPanel { WrapContents = false, AutoSize = true, Padding = new Padding(S(24), S(20), S(24), S(20)), Margin = new Padding(0) };
        body.Controls.AddRange([left, right]);

        var bar = new Panel { Dock = DockStyle.Bottom, Height = S(56), BackColor = Ui.Panel };
        bar.Paint += (_, e) => { using var pen = new Pen(Ui.Line); e.Graphics.DrawLine(pen, 0, 0, bar.Width, 0); };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Right, WrapContents = false };
        buttons.Controls.AddRange([ok, cancel]);
        bar.Padding = new Padding(S(18), S(10), S(18), 0);
        bar.Controls.Add(buttons);

        var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill, Margin = new Padding(0) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, S(56)));
        root.Controls.Add(body, 0, 0);
        root.Controls.Add(bar, 0, 1);
        bar.Dock = DockStyle.Fill;
        bar.Margin = new Padding(0);
        Controls.Add(root);
        AcceptButton = ok;
        CancelButton = cancel;

        ok.Click += (_, _) =>
        {
            var next = Config.Load(); // keep what this window doesn't edit (learned addresses, device id)
            next.Peer = manual.Text.Trim();
            next.Port = (int)port.Value;
            next.Key = key.Text;
            if (layout.Changed) (next.Screens, next.LayoutStamp) = (layout.Screens, DateTime.UtcNow.Ticks);
            foreach (var id in removed) next.RemovePeer(id);
            var add = found.CheckedItems.OfType<Discovery.Found>().Where(f => !next.Peers.Any(p => p.Id == f.Id)).ToList();
            string err = next.Peers.Count + add.Count > Config.MaxPeers ? $"PC는 최대 {Config.MaxPeers}대까지 추가할 수 있습니다." : next.Validate();
            if (err != null) { MessageBox.Show(this, err, "DeskBridge", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            foreach (var f in add)
            {
                next.Forgotten = next.Forgotten.Where(x => x != f.Id).ToList();
                next.AddPeer(f.Id, f.Name, [f.Addr.ToString()]);
                next.EnsureScreen(f.Id, f.Name, 0, 0); // real size arrives on first connection
            }
            try { next.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, "설정을 저장할 수 없습니다: " + ex.Message, "DeskBridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            (cfg.Peer, cfg.Port, cfg.Key, cfg.Peers, cfg.Forgotten, cfg.Screens, cfg.LayoutStamp) =
                (next.Peer, next.Port, next.Key, next.Peers, next.Forgotten, next.Screens, next.LayoutStamp);
            DialogResult = DialogResult.OK;
        };
    }
}

// All PCs' screens drawn to scale by resolution. A dragged screen snaps against the nearest edge of another one.
sealed class LayoutBox : Control
{
    public List<Screen> Screens = [];
    public string SelfId = "";
    public bool Changed;
    int drag = -1;
    Point grab, dragPos;
    RectangleF view; // frozen while dragging so the picture doesn't jump

    public LayoutBox() { DoubleBuffered = true; }

    public void Remove(string id)
    {
        Screens = Screens.Where(s => s.Id != id).ToList();
        Changed = true;
        Invalidate();
    }

    RectangleF View()
    {
        if (drag >= 0) return view;
        var b = Screens.Select(s => new Rectangle(s.X, s.Y, s.W, s.H)).Aggregate(Rectangle.Union);
        int mw = Screens.Max(s => s.W), mh = Screens.Max(s => s.H);
        b.Inflate(mw * 2 / 3, mh * 2 / 3); // room to drag a screen to any side
        return view = b;
    }

    float Zoom => Math.Min(Width / View().Width, Height / View().Height);
    RectangleF ToScreen(Rectangle w)
    {
        var v = View();
        float z = Zoom, ox = (Width - v.Width * z) / 2, oy = (Height - v.Height * z) / 2;
        return new(ox + (w.X - v.X) * z, oy + (w.Y - v.Y) * z, w.Width * z, w.Height * z);
    }
    Point ToWorld(Point p)
    {
        var v = View();
        float z = Zoom, ox = (Width - v.Width * z) / 2, oy = (Height - v.Height * z) / 2;
        return new((int)((p.X - ox) / z + v.X), (int)((p.Y - oy) / z + v.Y));
    }

    Rectangle Rect(int i) => i == drag ? new Rectangle(dragPos, new Size(Screens[i].W, Screens[i].H))
        : new Rectangle(Screens[i].X, Screens[i].Y, Screens[i].W, Screens[i].H);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        var w = ToWorld(e.Location);
        int i = Screens.FindLastIndex(s => s.Contains(w.X, w.Y));
        if (i < 0 || Screens.Count < 2) return;
        View();
        drag = i;
        dragPos = new Point(Screens[i].X, Screens[i].Y);
        grab = new Point(w.X - dragPos.X, w.Y - dragPos.Y);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (drag < 0)
        {
            var h = ToWorld(e.Location);
            Cursor = Screens.Count > 1 && Screens.Any(s => s.Contains(h.X, h.Y)) ? Cursors.SizeAll : Cursors.Default;
            return;
        }
        var w = ToWorld(e.Location);
        dragPos = new Point(w.X - grab.X, w.Y - grab.Y);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (drag < 0) return;
        int i = drag;
        drag = -1;
        if (Snap(i, dragPos) is Point p) { Screens[i] = Screens[i] with { X = p.X, Y = p.Y }; Changed = true; }
        Invalidate();
    }

    // Closest position where the screen touches another one along an edge (sharing at least a tenth of the shorter
    // side) without overlapping any; aligned to start/center/end when close. null = keep the old position.
    Point? Snap(int i, Point at)
    {
        var s = Screens[i];
        Point? best = null;
        double bestDist = double.MaxValue;
        for (int j = 0; j < Screens.Count; j++)
        {
            if (j == i) continue;
            var o = Screens[j];
            int my = Math.Min(s.H, o.H) / 10, mx = Math.Min(s.W, o.W) / 10;
            int y = Align(Math.Clamp(at.Y, o.Y - s.H + my, o.Y + o.H - my), o.Y, o.H, s.H);
            int x = Align(Math.Clamp(at.X, o.X - s.W + mx, o.X + o.W - mx), o.X, o.W, s.W);
            foreach (var c in new[] { new Point(o.X - s.W, y), new Point(o.X + o.W, y), new Point(x, o.Y - s.H), new Point(x, o.Y + o.H) })
            {
                var r = new Rectangle(c, new Size(s.W, s.H));
                if (Screens.Where((_, k) => k != i).Any(q => r.IntersectsWith(new Rectangle(q.X, q.Y, q.W, q.H)))) continue;
                double d = Math.Pow(c.X - at.X, 2) + Math.Pow(c.Y - at.Y, 2);
                if (d < bestDist) (best, bestDist) = (c, d);
            }
        }
        return best;
    }

    static int Align(int v, int start, int len, int size)
    {
        foreach (var t in new[] { start, start + (len - size) / 2, start + len - size })
            if (Math.Abs(v - t) < len / 25) return t;
        return v;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        // the desk mat: a quiet dot grid the screens sit on
        g.Clear(Color.FromArgb(0xE7, 0xEA, 0xEF));
        int step = LogicalToDeviceUnits(16), dot = Math.Max(1, LogicalToDeviceUnits(2));
        using (var dots = new SolidBrush(Color.FromArgb(0xC9, 0xCF, 0xD9)))
            for (int y = step / 2; y < Height; y += step)
                for (int x = step / 2; x < Width; x += step) g.FillRectangle(dots, x, y, dot, dot);
        using (var border = new Pen(Ui.Line)) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        if (Screens.Count == 0) return;
        float radius = LogicalToDeviceUnits(7);
        if (drag >= 0 && Snap(drag, dragPos) is Point at) // where the screen will land on release
        {
            var ghost = ToScreen(new Rectangle(at, new Size(Screens[drag].W, Screens[drag].H)));
            ghost.Inflate(-1, -1);
            using var pen = new Pen(Ui.Snap, LogicalToDeviceUnits(2)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            using var path = Ui.Round(ghost, radius);
            g.DrawPath(pen, path);
        }
        for (int i = 0; i < Screens.Count; i++)
        {
            var s = Screens[i];
            var r = ToScreen(Rect(i));
            r.Inflate(-1.5f, -1.5f); // a hairline gap so touching screens still read as separate monitors
            var fill = s.Id == SelfId ? Ui.Self : Ui.Peer;
            using (var path = Ui.Round(r, radius))
            {
                using var b = new SolidBrush(i == drag ? Color.FromArgb(215, fill) : fill);
                g.FillPath(b, path);
                using var rim = new Pen(ControlPaint.Light(fill, 0.35f));
                g.DrawPath(rim, path);
            }
            var box = Rectangle.Round(r);
            box.Inflate(-LogicalToDeviceUnits(6), 0);
            string name = s.Id == SelfId ? "이 PC" : s.Name, res = $"{s.W} × {s.H}";
            var f = Font;
            // shrink a long PC name until it fits the tile instead of being cut off on both sides
            while (f.Size > 6.5f && TextRenderer.MeasureText(g, name, f).Width > box.Width)
            {
                var smaller = new Font(Font.FontFamily, f.Size - 0.5f, Font.Style);
                if (f != Font) f.Dispose();
                f = smaller;
            }
            using var small = new Font(Ui.Family, Math.Max(6.5f, f.Size - 1.5f));
            int nh = TextRenderer.MeasureText(g, name, f).Height, rh = TextRenderer.MeasureText(g, res, small).Height;
            int top = box.Y + (box.Height - nh - rh) / 2;
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g, name, f, new Rectangle(box.X, top, box.Width, nh), Color.White, flags);
            TextRenderer.DrawText(g, res, small, new Rectangle(box.X, top + nh, box.Width, rh), Color.FromArgb(225, 236, 244), flags);
            if (f != Font) f.Dispose();
        }
    }
}

// Debug window: live state of this PC plus the log file as it grows. "모든 마우스 이동 기록" turns on verbose logging.
sealed class DebugForm : Form
{
    public DebugForm(Func<string> status)
    {
        Text = "DeskBridge 디버그";
        Icon = Ui.AppIcon;
        Size = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Malgun Gothic", 9f);
        var state = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Top, Height = 78, Font = new Font("Consolas", 9f) };
        var log = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9f) };
        var verbose = new CheckBox { Text = "모든 마우스 이동 기록", AutoSize = true, Checked = Log.Verbose };
        verbose.CheckedChanged += (_, _) => Log.Verbose = verbose.Checked;
        var copy = new Button { Text = "로그 복사", AutoSize = true };
        copy.Click += (_, _) => { if (log.TextLength > 0) Clipboard.SetText(log.Text); };
        var folder = new Button { Text = "로그 폴더 열기", AutoSize = true };
        folder.Click += (_, _) => System.Diagnostics.Process.Start("explorer.exe", Config.Dir);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        bar.Controls.AddRange([verbose, copy, folder]);
        Controls.Add(log);
        Controls.Add(state);
        Controls.Add(bar);

        long read = 0;
        var timer = new System.Windows.Forms.Timer { Interval = 300 };
        timer.Tick += (_, _) =>
        {
            state.Text = status();
            try
            {
                using var fs = new FileStream(Log.FilePath, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length < read) { read = 0; log.Clear(); } // log was rotated
                if (fs.Length == read) return;
                fs.Seek(read = Math.Max(read, fs.Length - (256 << 10)), SeekOrigin.Begin); // first open: last 256 KB
                var text = new StreamReader(fs).ReadToEnd();
                read = fs.Length;
                log.AppendText(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
            }
            catch (IOException) { }
        };
        timer.Start();
        FormClosed += (_, _) => timer.Dispose();
    }
}
