// Settings window: paired PCs (add by LAN discovery, remove), password, and drag-to-arrange screen layout. Saves on OK.
sealed class SettingsForm : Form
{
    public SettingsForm(Config cfg)
    {
        Text = "DeskBridge 설정";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new Font("Malgun Gothic", 9.5f);

        var removed = new List<string>();
        var peers = new ListBox { Width = 300, Height = 70, FormattingEnabled = true };
        foreach (var p in cfg.Peers) peers.Items.Add(p);
        peers.Format += (_, e) => { if (e.ListItem is Peer p) e.Value = $"{(p.Name != "" ? p.Name : "?")}  ({string.Join(", ", p.Addrs.Take(2))})"; };
        var remove = new Button { Text = "연결 해제", AutoSize = true };
        var found = new CheckedListBox { Width = 300, Height = 70, CheckOnClick = true };
        found.Format += (_, e) => { if (e.ListItem is Discovery.Found f) e.Value = $"{f.Name}  ({f.Addr})"; };
        var search = new Button { Text = "같은 네트워크에서 찾기", AutoSize = true };
        var manual = new TextBox { Text = cfg.Peer, Width = 300, PlaceholderText = "선택: Tailscale IP / 도메인, 쉼표로 여러 개" };
        var port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = Math.Clamp(cfg.Port, 1, 65535), Width = 100 };
        var key = new TextBox { Text = cfg.Key, Width = 300, UseSystemPasswordChar = true };
        var showKey = new CheckBox { Text = "보기", AutoSize = true };
        showKey.CheckedChanged += (_, _) => key.UseSystemPasswordChar = !showKey.Checked;
        var vs = SystemInformation.VirtualScreen;
        var me = cfg.Me ?? new Screen(cfg.DeviceId, Environment.MachineName, 0, 0, vs.Width, vs.Height);
        var layout = new LayoutBox
        {
            SelfId = cfg.DeviceId,
            Screens = cfg.Screens.Count > 0 ? [.. cfg.Screens.Select(s => s.Id == me.Id ? s with { W = vs.Width, H = vs.Height } : s)] : [me],
            Size = new Size(460, 260),
        };
        var ok = new Button { Text = "저장", AutoSize = true };
        var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };

        remove.Click += (_, _) =>
        {
            if (peers.SelectedItem is not Peer p) return;
            removed.Add(p.Id);
            peers.Items.Remove(p);
            layout.Remove(p.Id);
        };
        search.Click += async (_, _) =>
        {
            search.Enabled = false;
            search.Text = "찾는 중...";
            var list = await Task.Run(() => Discovery.Find((int)port.Value, cfg.DeviceId, 1500));
            found.Items.Clear();
            foreach (var f in list.Where(f => !peers.Items.OfType<Peer>().Any(p => p.Id == f.Id))) found.Items.Add(f, true);
            if (found.Items.Count == 0)
                MessageBox.Show(this, "새로 찾은 PC가 없습니다. 상대 PC에서 DeskBridge가 실행 중인지, 같은 네트워크(공유기)인지, 방화벽에서 허용됐는지 확인하세요.", "DeskBridge");
            search.Text = "같은 네트워크에서 찾기";
            search.Enabled = true;
        };

        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(14), Dock = DockStyle.Fill };
        void Row(string label, Control c)
        {
            t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(3, 8, 12, 3) });
            t.Controls.Add(c);
        }
        void Span(Control c) { t.Controls.Add(c); t.SetColumnSpan(c, 2); }
        Control Flow(params Control[] cs)
        {
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            p.Controls.AddRange(cs);
            return p;
        }
        Row($"연결된 PC (최대 {Config.MaxPeers}대)", Flow(peers, remove));
        Row("새로 추가", Flow(found, search));
        Row("추가 주소", manual);
        Row("비밀번호", Flow(key, showKey));
        Row("포트", port);
        Span(new Label { Text = "화면 배치 (화면을 끌어서 실제 모니터 위치에 맞추세요)", AutoSize = true, Margin = new Padding(3, 12, 3, 3) });
        Span(layout);
        Span(new Label
        {
            Text = "처음 연결은 같은 네트워크에서 '찾기'로 고르세요. 비밀번호는 모든 PC가 같아야 합니다.\n" +
                   "한 PC가 여러 PC와 연결되면 나머지 PC끼리도 자동으로 연결됩니다.\n" +
                   "연결된 뒤에는 주소를 기억해 두었다가 네트워크가 바뀌어도 자동으로 다시 연결합니다.\n" +
                   "다른 네트워크끼리는 Tailscale 같은 VPN, IPv6, 포트포워딩 중 하나로 서로 닿을 수 있어야 합니다.",
            AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 10, 3, 6)
        });
        var buttons = Flow(ok, cancel);
        buttons.Anchor = AnchorStyles.Right;
        Span(buttons);
        Controls.Add(t);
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

    public LayoutBox() { DoubleBuffered = true; Cursor = Cursors.Hand; }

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
        if (drag < 0) return;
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
        g.Clear(SystemColors.ControlLight);
        if (Screens.Count == 0) return;
        for (int i = 0; i < Screens.Count; i++)
        {
            var s = Screens[i];
            var r = ToScreen(Rect(i));
            using var b = new SolidBrush(s.Id == SelfId ? Color.SteelBlue : Color.SeaGreen);
            g.FillRectangle(b, r);
            g.DrawRectangle(SystemPens.ControlDarkDark, r.X, r.Y, r.Width, r.Height);
            var label = $"{(s.Id == SelfId ? "이 PC" : s.Name)}\n{s.W}×{s.H}";
            var box = Rectangle.Round(r);
            var f = Font;
            // shrink the text until a long PC name fits the tile instead of being cut off on both sides
            while (f.Size > 6 && TextRenderer.MeasureText(g, label, f).Width > box.Width - 4)
            {
                var smaller = new Font(Font.FontFamily, f.Size - 0.5f);
                if (f != Font) f.Dispose();
                f = smaller;
            }
            TextRenderer.DrawText(g, label, f, box, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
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
