// Settings window: pairing (LAN discovery), password, and drag-to-arrange screen layout. Saves on OK.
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

        string pairedText() => cfg.PeerId == "" && cfg.PeerAddrs.Count == 0 ? "아직 없음"
            : $"{(cfg.PeerName != "" ? cfg.PeerName : "?")}  ({string.Join(", ", cfg.PeerAddrs.Take(3))})";
        var paired = new Label { Text = pairedText(), AutoSize = true, Margin = new Padding(3, 8, 3, 3) };
        var found = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
        var search = new Button { Text = "같은 네트워크에서 찾기", AutoSize = true };
        var manual = new TextBox { Text = cfg.Peer, Width = 260, PlaceholderText = "선택: Tailscale IP / 도메인 (다른 네트워크용)" };
        var port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = Math.Clamp(cfg.Port, 1, 65535), Width = 100 };
        var key = new TextBox { Text = cfg.Key, Width = 260, UseSystemPasswordChar = true };
        var showKey = new CheckBox { Text = "보기", AutoSize = true };
        showKey.CheckedChanged += (_, _) => key.UseSystemPasswordChar = !showKey.Checked;
        var vs = SystemInformation.VirtualScreen;
        var layout = new LayoutBox
        {
            Mine = vs.Size,
            Peer = cfg.PeerW > 0 && cfg.PeerH > 0 ? new Size(cfg.PeerW, cfg.PeerH) : new Size(1920, 1080),
            PeerKnown = cfg.PeerW > 0,
            PeerName = cfg.PeerName,
            Side = cfg.PeerSide,
            Offset = cfg.PeerOffset,
            Size = new Size(420, 240),
        };
        var ok = new Button { Text = "저장", AutoSize = true };
        var cancel = new Button { Text = "취소", AutoSize = true, DialogResult = DialogResult.Cancel };

        found.Format += (_, e) => { if (e.ListItem is Discovery.Found f) e.Value = $"{f.Name}  ({f.Addr})"; };
        search.Click += async (_, _) =>
        {
            search.Enabled = false;
            search.Text = "찾는 중...";
            var list = await Task.Run(() => Discovery.Find((int)port.Value, cfg.DeviceId, 1500));
            found.Items.Clear();
            foreach (var f in list) found.Items.Add(f);
            if (list.Count > 0) found.SelectedIndex = 0;
            else MessageBox.Show(this, "찾은 PC가 없습니다. 상대 PC에서 DeskBridge가 실행 중인지, 같은 네트워크(공유기)인지, 방화벽에서 허용됐는지 확인하세요.", "DeskBridge");
            search.Text = "같은 네트워크에서 찾기";
            search.Enabled = true;
        };

        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(14), Dock = DockStyle.Fill };
        void Row(string label, Control c)
        {
            t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 3) });
            t.Controls.Add(c);
        }
        void Span(Control c) { t.Controls.Add(c); t.SetColumnSpan(c, 2); }
        Control Flow(params Control[] cs)
        {
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            p.Controls.AddRange(cs);
            return p;
        }
        Row("연결된 PC", paired);
        Row("새로 연결", Flow(found, search));
        Row("추가 주소", manual);
        Row("비밀번호", Flow(key, showKey));
        Row("포트", port);
        Span(new Label { Text = "화면 배치 (상대 화면을 끌어서 옮기세요)", AutoSize = true, Margin = new Padding(3, 12, 3, 3) });
        Span(layout);
        Span(new Label
        {
            Text = "처음 연결은 두 PC를 같은 네트워크에 두고 '찾기'로 고르세요 (비밀번호는 두 PC가 같아야 합니다).\n" +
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
            var next = Config.Load(); // keep fields this window doesn't edit (learned peer info, device id)
            next.Peer = manual.Text.Trim();
            next.Port = (int)port.Value;
            next.Key = key.Text;
            if (found.SelectedItem is Discovery.Found f && f.Id != next.PeerId)
                (next.PeerId, next.PeerName, next.PeerAddrs, next.PeerW, next.PeerH) = (f.Id, f.Name, [f.Addr.ToString()], 0, 0);
            if (layout.Side != next.PeerSide || layout.Offset != next.PeerOffset)
                (next.PeerSide, next.PeerOffset, next.LayoutStamp) = (layout.Side, layout.Offset, DateTime.UtcNow.Ticks);
            string err = next.Validate();
            if (err != null) { MessageBox.Show(this, err, "DeskBridge", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            try { next.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, "설정을 저장할 수 없습니다: " + ex.Message, "DeskBridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            (cfg.Peer, cfg.Port, cfg.Key, cfg.PeerId, cfg.PeerName, cfg.PeerAddrs, cfg.PeerSide, cfg.PeerOffset, cfg.LayoutStamp) =
                (next.Peer, next.Port, next.Key, next.PeerId, next.PeerName, next.PeerAddrs, next.PeerSide, next.PeerOffset, next.LayoutStamp);
            DialogResult = DialogResult.OK;
        };
    }
}

// Two screens drawn to scale by resolution. The peer screen is dragged around ours and snaps to the nearest side.
sealed class LayoutBox : Control
{
    public Size Mine, Peer;
    public bool PeerKnown;
    public string PeerName = "", Side = "right";
    public int Offset;
    Point grab;
    bool dragging;
    Point dragTopLeft; // world coords while dragging (free movement), snapped on release

    public LayoutBox() { DoubleBuffered = true; Cursor = Cursors.Hand; }

    // World: our screen at (0,0). Room for the peer on any side.
    float Zoom => Math.Min(Width / (float)(Mine.Width + 2 * Peer.Width), Height / (float)(Mine.Height + 2 * Peer.Height)) * 0.95f;
    PointF Origin => new((Width - Mine.Width * Zoom) / 2, (Height - Mine.Height * Zoom) / 2);
    RectangleF ToScreen(Rectangle w) => new(Origin.X + w.X * Zoom, Origin.Y + w.Y * Zoom, w.Width * Zoom, w.Height * Zoom);
    Point ToWorld(Point p) => new((int)((p.X - Origin.X) / Zoom), (int)((p.Y - Origin.Y) / Zoom));

    Rectangle PeerRect() => dragging ? new Rectangle(dragTopLeft, Peer) : Side switch
    {
        "left" => new Rectangle(-Peer.Width, Offset, Peer.Width, Peer.Height),
        "top" => new Rectangle(Offset, -Peer.Height, Peer.Width, Peer.Height),
        "bottom" => new Rectangle(Offset, Mine.Height, Peer.Width, Peer.Height),
        _ => new Rectangle(Mine.Width, Offset, Peer.Width, Peer.Height),
    };

    protected override void OnMouseDown(MouseEventArgs e)
    {
        var r = PeerRect();
        var w = ToWorld(e.Location);
        if (!r.Contains(w)) return;
        dragging = true;
        dragTopLeft = r.Location;
        grab = new Point(w.X - r.X, w.Y - r.Y);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!dragging) return;
        var w = ToWorld(e.Location);
        dragTopLeft = new Point(w.X - grab.X, w.Y - grab.Y);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        Snap(dragTopLeft);
        Invalidate();
    }

    // Side = direction of the peer's center from ours (normalized by combined size); offset clamped so the screens
    // share at least a tenth of the shorter edge, and snapped to start/center/end alignment when close.
    void Snap(Point tl)
    {
        float dx = (tl.X + Peer.Width / 2f - Mine.Width / 2f) / (Mine.Width + Peer.Width);
        float dy = (tl.Y + Peer.Height / 2f - Mine.Height / 2f) / (Mine.Height + Peer.Height);
        Side = Math.Abs(dx) > Math.Abs(dy) ? (dx > 0 ? "right" : "left") : (dy > 0 ? "bottom" : "top");
        bool v = Edge.Vertical(Side);
        int mineLen = v ? Mine.Height : Mine.Width, peerLen = v ? Peer.Height : Peer.Width;
        int off = v ? tl.Y : tl.X;
        foreach (var target in new[] { 0, (mineLen - peerLen) / 2, mineLen - peerLen })
            if (Math.Abs(off - target) < mineLen / 25) { off = target; break; }
        int m = Math.Min(mineLen, peerLen) / 10;
        Offset = Math.Clamp(off, -peerLen + m, mineLen - m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(SystemColors.ControlLight);
        void Screen(Rectangle w, string label, Color fill)
        {
            var r = ToScreen(w);
            using var b = new SolidBrush(fill);
            g.FillRectangle(b, r);
            g.DrawRectangle(SystemPens.ControlDarkDark, r.X, r.Y, r.Width, r.Height);
            TextRenderer.DrawText(g, label, Font, Rectangle.Round(r), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
        Screen(new Rectangle(Point.Empty, Mine), $"이 PC\n{Mine.Width}×{Mine.Height}", Color.SteelBlue);
        Screen(PeerRect(), $"{(PeerName != "" ? PeerName : "상대 PC")}\n{Peer.Width}×{Peer.Height}" + (PeerKnown ? "" : "\n(연결 후 실제 크기)"),
            dragging ? Color.FromArgb(200, Color.SeaGreen) : Color.SeaGreen);
    }
}
