using System.Diagnostics;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static Native;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--selftest") return SelfTest.Run();
        ApplicationConfiguration.Initialize();
        ShowCursors(); // undo hidden cursors in case a previous run crashed while controlling the peer
        var cfg = Config.Load();
        Firewall.EnsureRule();
        Discovery.StartResponder(cfg);
        if (cfg.Validate() != null)
        {
            using var f = new SettingsForm(cfg);
            if (f.ShowDialog() != DialogResult.OK) return 1;
        }
        Application.Run(new App(cfg));
        return 0;
    }
}

// Drop target that only reads which files are being dragged. Always reports Copy so the source never deletes anything.
sealed class Catcher : Form
{
    public string[] Files;

    public Catcher()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(48, 48);
        Opacity = 0.01;
        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] f) { Files = f; e.Effect = DragDropEffects.Copy; }
        };
        DragOver += (_, e) => { if (Files != null) e.Effect = DragDropEffects.Copy; };
        DragDrop += (_, e) => e.Effect = DragDropEffects.Copy;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000; return cp; } // TOOLWINDOW | NOACTIVATE
    }
}

sealed class App : Form
{
    enum Mode { Local, Controlling, Controlled }

    readonly Config cfg;
    readonly Net net;
    readonly NotifyIcon tray;
    readonly Catcher catcher = new();
    readonly HookProc mouseProc, keyProc; // kept alive: the hooks call into these delegates
    IntPtr mouseHook, keyHook;
    Link link => net.Link;

    // UI-thread state
    Mode mode = Mode.Local;
    Rectangle vs;
    Point center;
    bool capturing, peerHoldsFiles, injLeftDown;
    int rx, ry;
    readonly HashSet<(ushort vk, ushort scan, bool ext)> injKeys = [];
    DateTime clipIgnoreUntil;

    // shared with network threads
    string[] heldFiles;
    volatile string dropFolder;

    // receive-thread state
    FileStream rxFile;
    string rxPath;
    int rxCount;
    readonly Dictionary<string, string> rxTopMap = new(StringComparer.OrdinalIgnoreCase);

    public App(Config cfg)
    {
        this.cfg = cfg;
        net = new Net(cfg)
        {
            ScreenSize = () => (vs.Width, vs.Height),
            Status = Status,
            Notify = Notify,
            OnMessage = OnMessage,
            Disconnected = () =>
            {
                if (rxFile != null) { rxFile.Dispose(); rxFile = null; TryDelete(rxPath); } // drop the partial file
                BeginInvoke(OnDisconnected);
            },
        };
        mouseProc = MouseProc;
        keyProc = KeyProc;
        ShowInTaskbar = false;
        var menu = new ContextMenuStrip();
        var toggle = new ToolStripMenuItem("연결 끊기");
        toggle.Click += (_, _) =>
        {
            net.Paused = !net.Paused;
            toggle.Text = net.Paused ? "다시 연결" : "연결 끊기";
        };
        menu.Items.Add(toggle);
        menu.Items.Add("설정", null, (_, _) => OpenSettings());
        menu.Items.Add("종료", null, (_, _) => Close());
        tray = new NotifyIcon { Icon = SystemIcons.Application, Visible = true, ContextMenuStrip = menu, Text = "DeskBridge: 연결 대기" };
        tray.DoubleClick += (_, _) => OpenSettings();
    }

    bool settingsOpen;

    void OpenSettings()
    {
        if (settingsOpen) return;
        settingsOpen = true;
        using var f = new SettingsForm(Config.Load());
        bool saved = f.ShowDialog() == DialogResult.OK;
        settingsOpen = false;
        if (saved) Application.Restart(); // simplest way to apply new connection settings
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!IsHandleCreated) CreateHandle();
        base.SetVisibleCore(false); // hidden window: only for messages, clipboard and BeginInvoke
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        vs = SystemInformation.VirtualScreen;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => BeginInvoke(() => vs = SystemInformation.VirtualScreen);
        AddClipboardFormatListener(Handle);
        var mod = GetModuleHandle(null);
        mouseHook = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, mod, 0);
        keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, keyProc, mod, 0);
        net.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        UnhookWindowsHookEx(mouseHook);
        UnhookWindowsHookEx(keyHook);
        tray.Visible = false;
        link?.Close();
        ShowCursors();
        RestoreMouseKeys();
        base.OnFormClosed(e);
    }

    void Status(string s) => BeginInvoke(() => tray.Text = s.Length > 63 ? s[..63] : s);
    void Notify(string s) => BeginInvoke(() => tray.ShowBalloonTip(3000, "DeskBridge", s, ToolTipIcon.Info));

    static byte[] Bytes(Action<BinaryWriter> f)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms)) f(w);
        return ms.ToArray();
    }

    // Position along the peer's side (peer coordinates) if pt is where the cursor crosses over; else null.
    int? CrossAt(Point pt) => Edge.Cross(cfg.PeerSide, cfg.PeerOffset, Edge.Vertical(cfg.PeerSide) ? cfg.PeerH : cfg.PeerW,
        pt.X - vs.Left, pt.Y - vs.Top, vs.Width, vs.Height);

    Point EntryPoint(int a)
    {
        var (x, y) = Edge.Entry(cfg.PeerSide, a, vs.Width, vs.Height);
        return new Point(vs.Left + x, vs.Top + y);
    }

    // ---------------- network ----------------

    static void TryDelete(string p) { try { File.Delete(p); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    void OnDisconnected()
    {
        if (mode == Mode.Controlled) ReleaseInjected();
        if (mode == Mode.Controlling) ShowCursors();
        mode = Mode.Local;
        capturing = peerHoldsFiles = false;
        heldFiles = null;
        Notify("연결이 끊겼습니다.");
    }

    // receive thread
    void OnMessage(byte t, byte[] b)
    {
        switch (t)
        {
            case Msg.FileStart: case Msg.FileChunk: case Msg.FilesEnd: FileRecv(t, b); return;
            case Msg.DropRequest: SendHeldFiles(); return;
        }
        BeginInvoke(() => OnUiMessage(t, b));
    }

    void OnUiMessage(byte t, byte[] b)
    {
        var r = new BinaryReader(new MemoryStream(b));
        switch (t)
        {
            case Msg.Enter:
                {
                    var p = EntryPoint(r.ReadInt32());
                    peerHoldsFiles = r.ReadBoolean();
                    mode = Mode.Controlled;
                    (rx, ry) = (p.X, p.Y);
                    MoveAbs(rx, ry, vs);
                    ForceCursorVisible();
                    break;
                }
            case Msg.Move:
                {
                    int dx = r.ReadInt32(), dy = r.ReadInt32();
                    if (mode != Mode.Controlled || capturing) break;
                    rx = Math.Clamp(rx + dx, vs.Left, vs.Right - 1);
                    ry = Math.Clamp(ry + dy, vs.Top, vs.Bottom - 1);
                    MoveAbs(rx, ry, vs);
                    if (Edge.Toward(cfg.PeerSide, dx, dy) && CrossAt(new Point(rx, ry)) is int a) ReturnToPeer(a);
                    break;
                }
            case Msg.Button:
                {
                    int btn = r.ReadByte();
                    bool down = r.ReadBoolean();
                    if (mode != Mode.Controlled) break;
                    if (btn == 0 && !down && peerHoldsFiles) { peerHoldsFiles = false; RequestDrop(new Point(rx, ry)); break; }
                    Native.Button(btn, down);
                    if (btn == 0) injLeftDown = down;
                    break;
                }
            case Msg.Wheel:
                {
                    short d = r.ReadInt16();
                    bool h = r.ReadBoolean();
                    if (mode == Mode.Controlled) Wheel(d, h);
                    break;
                }
            case Msg.Key:
                {
                    ushort vk = r.ReadUInt16(), scan = r.ReadUInt16();
                    bool ext = r.ReadBoolean(), up = r.ReadBoolean();
                    if (mode != Mode.Controlled) break;
                    Native.Key(vk, scan, ext, up);
                    if (up) injKeys.Remove((vk, scan, ext)); else injKeys.Add((vk, scan, ext));
                    break;
                }
            case Msg.Return:
                {
                    var p = EntryPoint(r.ReadInt32());
                    bool holds = r.ReadBoolean();
                    if (mode != Mode.Controlling) break;
                    mode = Mode.Local;
                    peerHoldsFiles = holds;
                    ShowCursors();
                    SetCursorPos(p.X, p.Y);
                    break;
                }
            case Msg.Leave:
                if (mode == Mode.Controlled) { ReleaseInjected(); mode = Mode.Local; }
                break;
            case Msg.ClipText:
                {
                    var s = Encoding.UTF8.GetString(b);
                    if (s.Length > 0) SetClipboard(() => Clipboard.SetText(s));
                    break;
                }
            case Msg.ClipImage:
                {
                    using var img = Image.FromStream(new MemoryStream(b));
                    var bmp = new Bitmap(img);
                    SetClipboard(() => Clipboard.SetImage(bmp));
                    break;
                }
        }
    }

    // ---------------- mouse / keyboard ----------------

    IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if ((m.flags & LLMHF_INJECTED) == 0 && HandleMouse((int)wParam, m)) return 1; // our own SendInput is ignored
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    // Returns true to swallow the event. Runs inside the hook: must stay fast, so network sends only enqueue.
    bool HandleMouse(int msg, MSLLHOOKSTRUCT m)
    {
        var l = link;
        var pt = new Point(m.pt.X, m.pt.Y);
        if (mode == Mode.Controlling && l != null)
        {
            switch (msg)
            {
                case WM_MOUSEMOVE:
                    int dx = pt.X - center.X, dy = pt.Y - center.Y;
                    if (dx != 0 || dy != 0) l.Send(Msg.Move, Bytes(w => { w.Write(dx); w.Write(dy); }));
                    break;
                case WM_LBUTTONDOWN: case WM_LBUTTONUP: SendButton(l, 0, msg == WM_LBUTTONDOWN); break;
                case WM_RBUTTONDOWN: case WM_RBUTTONUP: SendButton(l, 1, msg == WM_RBUTTONDOWN); break;
                case WM_MBUTTONDOWN: case WM_MBUTTONUP: SendButton(l, 2, msg == WM_MBUTTONDOWN); break;
                case WM_MOUSEWHEEL: case WM_MOUSEHWHEEL:
                    short d = (short)(m.mouseData >> 16);
                    bool h = msg == WM_MOUSEHWHEEL;
                    l.Send(Msg.Wheel, Bytes(w => { w.Write(d); w.Write(h); }));
                    break;
            }
            return true; // side buttons (X1/X2) are swallowed but not forwarded
        }
        if (mode == Mode.Local && l != null)
        {
            if (msg == WM_MOUSEMOVE && !capturing && CrossAt(pt) is int a) StartSwitchOut(pt, a);
            if (msg == WM_LBUTTONUP && peerHoldsFiles) { peerHoldsFiles = false; RequestDrop(pt); }
        }
        return false;
    }

    static void SendButton(Link l, byte btn, bool down) => l.Send(Msg.Button, Bytes(w => { w.Write(btn); w.Write(down); }));

    IntPtr KeyProc(int code, IntPtr wParam, IntPtr lParam)
    {
        var l = link;
        if (code >= 0 && mode == Mode.Controlling && l != null)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if ((k.flags & LLKHF_INJECTED) == 0)
            {
                bool up = (k.flags & LLKHF_UP) != 0;
                if (k.vkCode == VK_PAUSE) { BeginInvoke(ForceLocal); return 1; } // emergency: take the mouse back
                l.Send(Msg.Key, Bytes(w => { w.Write((ushort)k.vkCode); w.Write((ushort)k.scanCode); w.Write((k.flags & LLKHF_EXTENDED) != 0); w.Write(up); }));
                if (!up) return 1; // key-ups also reach this PC so keys held while crossing don't stick here
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    void ForceLocal()
    {
        if (mode != Mode.Controlling) return;
        mode = Mode.Local;
        link?.Send(Msg.Leave, []);
        ShowCursors();
        SetCursorPos(center.X, center.Y);
    }

    // Cursor hit the edge toward the peer. If a drag is in progress, first learn which files are being dragged.
    void StartSwitchOut(Point pt, int a)
    {
        if (LeftDown())
        {
            capturing = true;
            BeginInvoke(() => CaptureDrag(pt, files => { capturing = false; SwitchOut(a, files); }));
        }
        else SwitchOut(a, null);
    }

    void SwitchOut(int a, string[] files)
    {
        var l = link;
        if (l == null) return;
        if (LeftDown()) LeftUp(); // a non-file drag (e.g. selecting text) ends here instead of sticking
        Interlocked.Exchange(ref heldFiles, files);
        var ps = Screen.PrimaryScreen.Bounds;
        center = new Point(ps.X + ps.Width / 2, ps.Y + ps.Height / 2);
        mode = Mode.Controlling;
        BeginInvoke(HideCursors); // the parked cursor would sit visibly in the middle of this screen; not inside the hook (slow)
        SetCursorPos(center.X, center.Y);
        l.Send(Msg.Enter, Bytes(w => { w.Write(a); w.Write(files != null); }));
    }

    void ReturnToPeer(int a)
    {
        if (injLeftDown)
        {
            capturing = true;
            CaptureDrag(new Point(rx, ry), files => { capturing = false; if (files != null) injLeftDown = false; Finish(files); });
        }
        else Finish(null);

        void Finish(string[] files)
        {
            Interlocked.Exchange(ref heldFiles, files);
            ReleaseInjected();
            mode = Mode.Local;
            link?.Send(Msg.Return, Bytes(w => { w.Write(a); w.Write(files != null); }));
        }
    }

    void ReleaseInjected()
    {
        foreach (var (vk, scan, ext) in injKeys) Native.Key(vk, scan, ext, true);
        injKeys.Clear();
        RestoreMouseKeys();
        if (injLeftDown) { LeftUp(); injLeftDown = false; }
    }

    // Shows the hidden drop target under the cursor, nudges the cursor so OLE fires DragEnter, then drops onto it
    // (a no-op) to end the drag on this PC. Calls done(files) or done(null) when nothing file-like was dragged.
    void CaptureDrag(Point pt, Action<string[]> done)
    {
        catcher.Files = null;
        catcher.Location = new Point(pt.X - catcher.Width / 2, pt.Y - catcher.Height / 2);
        catcher.Show();
        int ticks = 0;
        var t = new System.Windows.Forms.Timer { Interval = 30 };
        t.Tick += (_, _) =>
        {
            ticks++;
            var got = catcher.Files;
            if (got == null && ticks < 15) { MoveAbs(pt.X - (ticks % 2), pt.Y, vs); return; }
            t.Dispose();
            if (got != null) LeftUp();
            var hide = new System.Windows.Forms.Timer { Interval = 150 };
            hide.Tick += (_, _) => { hide.Dispose(); catcher.Hide(); done(got); };
            hide.Start();
        };
        t.Start();
    }

    // ---------------- file transfer ----------------

    // The drag was released on this PC's screen: remember the folder under the cursor and ask the peer for the files.
    void RequestDrop(Point pt)
    {
        var h = RootWindowAt(pt); // capture now; resolving the folder (COM) happens outside the hook
        BeginInvoke(() =>
        {
            dropFolder = Files.FolderOf(h) ?? Files.Desktop;
            link?.Send(Msg.DropRequest, []);
        });
    }

    void SendHeldFiles()
    {
        var files = Interlocked.Exchange(ref heldFiles, null);
        var l = link;
        if (files == null || l == null) return;
        Task.Run(() =>
        {
            try
            {
                foreach (var p in files)
                {
                    if (File.Exists(p)) SendFile(l, p, Path.GetFileName(p));
                    else if (Directory.Exists(p))
                    {
                        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p));
                        foreach (var f in Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories))
                            SendFile(l, f, Path.GetRelativePath(parent, f));
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify("파일 보내기 실패: " + e.Message); }
            catch (InvalidOperationException) { return; } // link closed
            try { l.SendBulk(Msg.FilesEnd, []); } catch (InvalidOperationException) { }
        });
    }

    static void SendFile(Link l, string path, string rel)
    {
        using var fs = File.OpenRead(path);
        l.SendBulk(Msg.FileStart, Bytes(w => w.Write(rel)));
        var buf = new byte[256 * 1024];
        int n;
        while ((n = fs.Read(buf)) > 0) l.SendBulk(Msg.FileChunk, buf[..n]);
    }

    // receive thread
    void FileRecv(byte t, byte[] b)
    {
        switch (t)
        {
            case Msg.FileStart:
                rxFile?.Dispose();
                rxFile = null;
                try
                {
                    var rel = new BinaryReader(new MemoryStream(b)).ReadString();
                    var path = Files.SafeTarget(dropFolder ?? Files.Desktop, rel, rxTopMap);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    rxFile = new FileStream(path, FileMode.CreateNew);
                    rxPath = path;
                    rxCount++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Notify("파일 받기 실패: " + e.Message); // chunks for this file are ignored
                }
                break;
            case Msg.FileChunk:
                rxFile?.Write(b);
                break;
            case Msg.FilesEnd:
                rxFile?.Dispose();
                rxFile = null;
                rxTopMap.Clear();
                if (rxCount > 0) Notify($"파일 {rxCount}개 받음 → {dropFolder}");
                rxCount = 0;
                break;
        }
    }

    // ---------------- clipboard ----------------

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE) OnClipboardChanged();
        base.WndProc(ref m);
    }

    void OnClipboardChanged()
    {
        var l = link;
        if (l == null || DateTime.UtcNow < clipIgnoreUntil) return; // ignore the change we just made ourselves
        try
        {
            if (Clipboard.ContainsText())
                l.Send(Msg.ClipText, Encoding.UTF8.GetBytes(Clipboard.GetText()));
            else if (Clipboard.ContainsImage())
            {
                using var img = Clipboard.GetImage();
                var ms = new MemoryStream();
                img.Save(ms, ImageFormat.Png);
                l.Send(Msg.ClipImage, ms.ToArray()); // silently skipped above Link.MaxBody
            }
        }
        catch (ExternalException) { } // clipboard held open by another app
    }

    void SetClipboard(Action set)
    {
        for (int i = 0; i < 5; i++)
        {
            try { clipIgnoreUntil = DateTime.UtcNow.AddSeconds(1); set(); return; }
            catch (ExternalException) { Thread.Sleep(50); }
        }
    }
}

static class SelfTest
{
    public static int Run()
    {
        var log = new StringBuilder();
        bool ok = true;
        void Check(bool c, string name) { log.AppendLine((c ? "PASS " : "FAIL ") + name); ok &= c; }
        static bool Throws(Action a) { try { a(); return false; } catch (InvalidDataException) { return true; } }

        var root = Path.Combine(Path.GetTempPath(), "deskbridge-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Check(Throws(() => Files.SafeTarget(root, @"..\x", map)), "reject ..");
        Check(Throws(() => Files.SafeTarget(root, @"C:\x", map)), "reject rooted");
        Check(Throws(() => Files.SafeTarget(root, @"a\..\..\b", map)), "reject nested ..");
        Check(Throws(() => Files.SafeTarget(root, @"\\srv\share\x", map)), "reject UNC");
        Check(Files.SafeTarget(root, @"dir\b.txt", map) == Path.Combine(root, "dir", "b.txt"), "accept nested");
        File.WriteAllText(Path.Combine(root, "a.txt"), "");
        map.Clear();
        Check(Files.SafeTarget(root, "a.txt", map) == Path.Combine(root, "a (2).txt"), "rename on collision");
        Directory.Delete(root, true);

        Check(Edge.Cross("right", 100, 1080, 1919, 50, 1920, 1080) == null, "no cross above shared span");
        Check(Edge.Cross("right", 100, 1080, 1919, 600, 1920, 1080) == 500, "cross maps into peer coords");
        Check(Edge.Cross("right", 0, 1080, 1918, 600, 1920, 1080) == null, "no cross before the edge");
        Check(Edge.Cross("top", -200, 2560, 300, 0, 1920, 1080) == 500, "top side uses x");
        Check(Edge.Entry("left", 500, 1920, 1080) == (2, 500), "entry from left");
        Check(Edge.Entry("bottom", 5000, 1920, 1080) == (1919, 1077), "entry clamps");
        // round trip through the mirrored layout: right/+100 on one PC is left/-100 on the other
        int there = Edge.Cross("right", 100, 1440, 1919, 700, 1920, 1080).Value;
        var back = Edge.Entry(Edge.Opposite("right"), there, 2560, 1440);
        Check(back == (2, 600) && Edge.Cross("left", -100, 1080, 0, back.y, 2560, 1440) == 700, "mirrored layout round trip");

        var dcfg = new Config { DeviceId = "selftest-responder", Port = 24997 };
        Discovery.StartResponder(dcfg);
        Thread.Sleep(200);
        Check(Discovery.Find(dcfg.Port, "selftest-searcher", 1000).Any(f => f.Id == dcfg.DeviceId), "LAN discovery finds responder");
        Check(Discovery.Find(dcfg.Port, "selftest-searcher", 1000).Any(f => f.Id == dcfg.DeviceId), "responder survives a closed searcher");

        var k = Link.DeriveKey("test-key-123");
        Check(RoundTrip(k, k), "link roundtrip (small + 1MB bulk)");
        Check(!RoundTrip(k, Link.DeriveKey("other-key-123")), "wrong key rejected");

        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "selftest.log"), log.ToString());
        return ok ? 0 : 1;
    }

    static bool RoundTrip(byte[] k1, byte[] k2)
    {
        var lis = new TcpListener(IPAddress.Loopback, 0);
        lis.Start();
        int port = ((IPEndPoint)lis.LocalEndpoint).Port;
        var srvTask = Task.Run(() => Link.Establish(lis.AcceptTcpClient(), k1, true));
        try
        {
            var cli = Link.Establish(new TcpClient("127.0.0.1", port), k2, false);
            var srv = srvTask.Result;
            var got = new System.Collections.Concurrent.BlockingCollection<(byte, byte[])>();
            new Thread(() => srv.RunReceive((t, b) => got.Add((t, b)))) { IsBackground = true }.Start();
            var big = RandomNumberGenerator.GetBytes(1 << 20);
            cli.Send(Msg.Move, [1, 2, 3]);
            cli.SendBulk(Msg.FileChunk, big);
            bool ok = got.TryTake(out var a, 5000) && got.TryTake(out var b, 5000)
                && a.Item1 == Msg.Move && a.Item2.SequenceEqual(new byte[] { 1, 2, 3 })
                && b.Item1 == Msg.FileChunk && b.Item2.SequenceEqual(big);
            cli.Close();
            srv.Close();
            return ok;
        }
        catch (Exception) { return false; } // handshake failure (wrong key) lands here
        finally { lis.Stop(); }
    }
}
