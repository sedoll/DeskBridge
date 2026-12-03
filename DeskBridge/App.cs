using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using static Native;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--selftest") return SelfTest.Run();
        Unblock();
        // one DeskBridge per user session: a second launch just opens the running one's settings.
        // After saving settings the app restarts itself (--restarted) and waits for the old process to let go.
        using var single = new Mutex(false, @"Local\DeskBridge-instance");
        bool owned;
        try { owned = single.WaitOne(args.Contains("--restarted") ? 15000 : 0); }
        catch (AbandonedMutexException) { owned = true; } // previous run crashed
        if (!owned)
        {
            AllowSetForegroundWindow(-1); // let the running copy bring its settings window to the front
            try { using var show = EventWaitHandle.OpenExisting(App.ShowEvent); show.Set(); } catch (WaitHandleCannotBeOpenedException) { }
            return 0;
        }
        try { return Run(args); }
        finally { single.ReleaseMutex(); }
    }

    // Downloaded files carry a "from the internet" mark that makes Windows show a security warning on every launch.
    // Removing the mark from our own exe stops that after the first run (the warning on that first run needs a signed exe).
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

    static void Unblock()
    {
        try { File.Delete(Environment.ProcessPath + ":Zone.Identifier"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    static int Run(string[] args)
    {
        ApplicationConfiguration.Initialize();
        ShowCursors(); // undo hidden cursors in case a previous run crashed while controlling another PC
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

// Small tag next to the cursor while files dragged from some PC are being carried: icon + "a.txt 외 2개".
// Click-through and never activated, so it doesn't get in the way of the drop.
sealed class Badge : Form
{
    readonly PictureBox icon = new() { Size = new Size(32, 32), SizeMode = PictureBoxSizeMode.CenterImage, Margin = new Padding(6, 4, 2, 4) };
    readonly Label text = new() { AutoSize = true, ForeColor = Color.White, Font = new Font("Malgun Gothic", 9.5f, FontStyle.Bold), Margin = new Padding(2, 11, 10, 4) };
    string shown;

    public Badge()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(32, 110, 210);
        Opacity = 0.93;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0) };
        row.Controls.AddRange([icon, text]);
        Controls.Add(row);
        SizeChanged += (_, _) =>
        {
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            int r = 12, w = Width, h = Height;
            path.AddArc(0, 0, r, r, 180, 90); path.AddArc(w - r, 0, r, r, 270, 90);
            path.AddArc(w - r, h - r, r, r, 0, 90); path.AddArc(0, h - r, r, r, 90, 90);
            Region = new Region(path); // rounded corners
        };
    }

    // "D|" folder or "F|" file(s), then the text shown.
    public static string Describe(string[] files)
    {
        if (files == null || files.Length == 0) return "F|파일";
        var first = Path.GetFileName(Path.TrimEndingDirectorySeparator(files[0]));
        return (files.Length == 1 && Directory.Exists(files[0]) ? "D|" : "F|") + first + (files.Length > 1 ? $" 외 {files.Length - 1}개" : "");
    }

    public void Set(string label)
    {
        if (label == shown) return;
        shown = label;
        bool folder = label.StartsWith("D|");
        text.Text = label.Length > 2 && label[1] == '|' ? label[2..] : label;
        icon.Image?.Dispose();
        icon.Image = StockIcon(folder ? 3u : 0u); // SIID_FOLDER / SIID_DOCNOASSOC
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80 | 0x08000000 | 0x20 | 0x08; return cp; } // TOOLWINDOW | NOACTIVATE | TRANSPARENT | TOPMOST
    }
}

// The PC whose physical mouse moves is the controller: it tracks the cursor across the whole layout itself and sends
// the PC under it absolute positions. Controlled PCs only inject what they are told.
sealed class App : Form
{
    enum Mode { Local, Controlling, Controlled }

    readonly Config cfg;
    readonly Net net;
    readonly NotifyIcon tray;
    readonly Catcher catcher = new();
    readonly Badge badge = new();
    readonly HookProc mouseProc, keyProc; // kept alive: the hooks call into these delegates
    IntPtr mouseHook, keyHook;

    // UI-thread state
    volatile Mode mode = Mode.Local; // also read and written by the receive thread (Inject)
    readonly object ctl = new();     // guards the controlled-side state below between the UI and receive threads
    Rectangle vs;
    Point center;
    volatile bool capturing;
    string holder;                    // PC holding the files of the drag in progress (may be this one), else null
    volatile string holderLabel;      // what those files are, for the badge next to the cursor ("F|a.txt 외 2개")
    Screen target;                    // controlling: screen under the cursor
    int wx, wy;                       // controlling: cursor in layout coordinates
    bool remoteLeftDown;              // controlling: left button pressed on the target
    bool releasedWhileCapturing;      // the drag's button was let go while we were finding out what is dragged
    (Screen s, int x, int y) pending; // controlling: where the cursor goes once the target reports its drag
    System.Windows.Forms.Timer captureTimeout;
    string controller;                // controlled: who is driving this PC
    int rx, ry;
    bool injLeftDown;
    int movesLogged;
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
        mouseProc = MouseProc;
        keyProc = KeyProc;
        ShowInTaskbar = false;
        net = new Net(cfg)
        {
            ScreenSize = () => (vs.Width, vs.Height),
            Status = Status,
            Notify = Notify,
            OnMessage = OnMessage,
            Disconnected = id =>
            {
                if (rxFile != null) { rxFile.Dispose(); rxFile = null; TryDelete(rxPath); } // drop the partial file
                BeginInvoke(() => OnDisconnected(id));
            },
        };
        var menu = new ContextMenuStrip();
        var toggle = new ToolStripMenuItem("연결 끊기");
        toggle.Click += (_, _) =>
        {
            net.Paused = !net.Paused;
            toggle.Text = net.Paused ? "다시 연결" : "연결 끊기";
        };
        menu.Items.Add(toggle);
        menu.Items.Add("설정", null, (_, _) => OpenSettings());
        menu.Items.Add("디버그 창", null, (_, _) => ShowDebug());
        menu.Items.Add("종료", null, (_, _) => Close());
        tray = new NotifyIcon { Icon = Ui.AppIcon, Visible = true, ContextMenuStrip = menu, Text = "DeskBridge" };
        tray.DoubleClick += (_, _) => OpenSettings();
    }

    bool settingsOpen;
    public const string ShowEvent = @"Local\DeskBridge-show";
    readonly EventWaitHandle showRequest = new(false, EventResetMode.AutoReset, ShowEvent);
    DebugForm debug;

    public void ShowDebug()
    {
        if (debug == null || debug.IsDisposed) debug = new DebugForm(DebugStatus);
        debug.Show();
        debug.Activate();
    }

    string PeerName(string id) => id == null ? "-" : cfg.Peers.Find(p => p.Id == id)?.Name ?? id[..Math.Min(8, id.Length)];

    string DebugStatus() =>
        $"모드: {mode}   커서: {Cursor.Position}   이 화면: {vs}\r\n" +
        $"조종 대상: {target?.Name ?? "-"} ({wx},{wy})   나를 조종하는 PC: {PeerName(controller)}   파일 보유: {PeerName(holder)}\r\n" +
        $"연결: {string.Join(", ", cfg.Peers.Select(p => p.Name + (net.Connected(p.Id) ? " ●" : " ○")))}\r\n" +
        $"배치: {string.Join("  ", cfg.Screens.Select(s => $"{s.Name}@{s.X},{s.Y} {s.W}x{s.H}"))}";

    void OpenSettings()
    {
        if (settingsOpen) return;
        settingsOpen = true;
        using var f = new SettingsForm(Config.Load());
        bool saved = f.ShowDialog() == DialogResult.OK;
        settingsOpen = false;
        if (!saved) return;
        // simplest way to apply new connection settings: start again, keeping --debug
        var again = Environment.GetCommandLineArgs().Skip(1).Where(a => a != "--restarted").Append("--restarted");
        System.Diagnostics.Process.Start(Environment.ProcessPath, again);
        Application.Exit();
    }

    protected override void SetVisibleCore(bool value)
    {
        if (!IsHandleCreated) CreateHandle();
        base.SetVisibleCore(false); // hidden window: only for messages, clipboard and BeginInvoke
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateScreen();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => BeginInvoke(UpdateScreen);
        AddClipboardFormatListener(Handle);
        var mod = GetModuleHandle(null);
        mouseHook = SetWindowsHookEx(WH_MOUSE_LL, mouseProc, mod, 0);
        keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, keyProc, mod, 0);
        net.Start();
        // "carrying files" badge: shown on whichever PC the cursor is on while files from a drag are held
        var badgeTimer = new System.Windows.Forms.Timer { Interval = 30 };
        badgeTimer.Tick += (_, _) =>
        {
            if (holder == null || mode == Mode.Controlling) { if (badge.Visible) badge.Hide(); return; }
            badge.Set(holderLabel ?? "F|파일");
            var p = Cursor.Position;
            badge.Location = new Point(p.X + 18, p.Y + 22); // off the hotspot, so it never sits under the drop point
            if (!badge.Visible) badge.Show();
        };
        badgeTimer.Start();
        Log.Write($"start {Environment.MachineName} id {cfg.DeviceId[..8]} screen {vs} config {Config.FilePath}");
        if (Environment.GetCommandLineArgs().Contains("--debug")) { Log.Verbose = true; ShowDebug(); }
        new Thread(() => { while (showRequest.WaitOne()) BeginInvoke(OpenSettings); }) { IsBackground = true, Name = "show" }.Start();
    }

    void UpdateScreen()
    {
        vs = SystemInformation.VirtualScreen;
        lock (cfg) cfg.EnsureScreen(cfg.DeviceId, Environment.MachineName, vs.Width, vs.Height);
        try { cfg.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        net.AnnounceSize();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        UnhookWindowsHookEx(mouseHook);
        UnhookWindowsHookEx(keyHook);
        tray.Visible = false;
        net.Paused = true;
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

    bool Usable(Screen s) => s.Id == cfg.DeviceId || net.Connected(s.Id);

    static void TryDelete(string p) { try { File.Delete(p); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    void OnDisconnected(string id)
    {
        if (mode == Mode.Controlling && target?.Id == id) BackToLocal(center);
        if (mode == Mode.Controlled && controller == id) StopControlled();
        if (holder == id) holder = null;
        Notify("연결이 끊겼습니다: " + (cfg.Peers.Find(p => p.Id == id)?.Name ?? id));
    }

    // ---------------- messages ----------------

    // receive thread
    void OnMessage(string from, byte t, byte[] b)
    {
        switch (t)
        {
            case Msg.FileStart: case Msg.FileChunk: case Msg.FilesEnd: FileRecv(t, b); return;
            case Msg.DropRequest: SendHeldFiles(net.Get(from)); return;
        }
        // Input from the controller is injected right here, not on the UI thread: that thread can sit in a modal loop
        // that only ends with the mouse-up we are about to inject (pressing our own window's close button does that),
        // and the mouse would freeze.
        if (Inject(from, t, b)) return;
        BeginInvoke(() => OnUiMessage(from, t, b));
    }

    // Controlled-side input. Any thread; state shared with the UI thread is guarded by ctl. false = needs the UI thread.
    bool Inject(string from, byte t, byte[] b)
    {
        var r = new BinaryReader(new MemoryStream(b));
        lock (ctl)
        {
            bool fromController = mode == Mode.Controlled && from == controller;
            switch (t)
            {
                case Msg.Enter:
                    if (mode == Mode.Controlling) return false; // another PC's mouse took over: controller state is UI-thread only
                    EnterControlled(from, r);
                    return true;
                case Msg.Move:
                    {
                        int x = r.ReadInt32(), y = r.ReadInt32();
                        if (!fromController || capturing) return true;
                        (rx, ry) = (vs.Left + x, vs.Top + y);
                        var err = MoveAbs(rx, ry, vs);
                        // requested vs actual position: the first few after each entry, failures, or everything in verbose mode
                        if (Log.Verbose || movesLogged < 5 || (err != null && movesLogged < 30))
                            Log.Write($"move to ({rx},{ry}) -> cursor {Cursor.Position}" + (err != null ? " FAILED " + err : ""));
                        movesLogged++;
                        return true;
                    }
                case Msg.Button:
                    {
                        int btn = r.ReadByte();
                        bool down = r.ReadBoolean();
                        if (!fromController) return true;
                        if (btn == 0 && !down && holder != null) { var h = holder; holder = null; RequestDrop(new Point(rx, ry), h); return true; }
                        Native.Button(btn, down);
                        if (btn == 0) injLeftDown = down;
                        return true;
                    }
                case Msg.Wheel:
                    {
                        short d = r.ReadInt16();
                        bool h = r.ReadBoolean();
                        if (fromController) Wheel(d, h);
                        return true;
                    }
                case Msg.Key:
                    {
                        ushort vk = r.ReadUInt16(), scan = r.ReadUInt16();
                        bool ext = r.ReadBoolean(), up = r.ReadBoolean();
                        if (!fromController) return true;
                        Native.Key(vk, scan, ext, up);
                        if (up) injKeys.Remove((vk, scan, ext)); else injKeys.Add((vk, scan, ext));
                        return true;
                    }
                case Msg.Leave:
                    {
                        bool capture = r.ReadBoolean();
                        if (!fromController) return true;
                        if (capture && injLeftDown) return false; // mid-drag: finding out what is dragged needs the UI thread
                        StopControlled();
                        if (capture) net.Get(from)?.Send(Msg.Return, Bytes(w => w.Write(false)));
                        return true;
                    }
            }
        }
        return false;
    }

    void EnterControlled(string from, BinaryReader r)
    {
        int x = r.ReadInt32(), y = r.ReadInt32();
        var h = r.ReadString();
        holderLabel = r.BaseStream.Position < r.BaseStream.Length ? r.ReadString() : null; // absent from older versions
        if (mode == Mode.Controlled && controller != from) ReleaseInjected();
        holder = h == "" ? null : h;
        controller = from;
        mode = Mode.Controlled;
        (rx, ry) = (vs.Left + x, vs.Top + y);
        var err = MoveAbs(rx, ry, vs);
        ForceCursorVisible();
        movesLogged = 0;
        Log.Write($"enter from {PeerName(from)}: ({x},{y}) on screen {vs} -> cursor {Cursor.Position}" + (err != null ? " FAILED " + err : ""));
    }

    // UI thread: what Inject left over, plus everything that isn't controlled-side input.
    void OnUiMessage(string from, byte t, byte[] b)
    {
        var r = new BinaryReader(new MemoryStream(b));
        switch (t)
        {
            case Msg.Enter:
                if (mode == Mode.Controlling) BackToLocal(center);
                lock (ctl) EnterControlled(from, r);
                break;
            case Msg.Leave:
                {
                    if (!r.ReadBoolean() || mode != Mode.Controlled || from != controller) break;
                    if (!injLeftDown) { StopControlled(); net.Get(from)?.Send(Msg.Return, Bytes(w => w.Write(false))); break; }
                    capturing = true; // the cursor leaves mid-drag: find out what is being dragged here
                    CaptureDrag(new Point(rx, ry), files =>
                    {
                        capturing = false;
                        if (files != null) { heldFiles = files; injLeftDown = false; }
                        StopControlled();
                        net.Get(from)?.Send(Msg.Return, Bytes(w => { w.Write(files != null); w.Write(Badge.Describe(files)); }));
                    });
                    break;
                }
            case Msg.Return: // drag report from the PC we are leaving
                {
                    bool holds = r.ReadBoolean();
                    if (!capturing || mode != Mode.Controlling || target?.Id != from) break;
                    captureTimeout?.Dispose();
                    capturing = false;
                    if (holds) (holder, holderLabel) = (from, r.BaseStream.Position < r.BaseStream.Length ? r.ReadString() : null);
                    FinishCapture();
                    break;
                }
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

    void StopControlled()
    {
        lock (ctl)
        {
            ReleaseInjected();
            mode = Mode.Local;
            controller = null;
            holder = null; // the drag goes on with the cursor (the controller keeps track of it); hides the badge here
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
        var pt = new Point(m.pt.X, m.pt.Y);
        if (mode == Mode.Controlling)
        {
            var l = net.Get(target?.Id);
            if (l == null) return true; // link just dropped; OnDisconnected brings the cursor back
            if (capturing) // asking the target what is dragged: hold the release back, it is replayed where the cursor lands
            {
                if (msg == WM_LBUTTONUP) releasedWhileCapturing = true;
                return true;
            }
            switch (msg)
            {
                case WM_MOUSEMOVE:
                    // delta from where the (parked, hidden) cursor really is, not from where we meant to park it
                    var cur = Cursor.Position;
                    int dx = pt.X - cur.X, dy = pt.Y - cur.Y;
                    if ((dx != 0 || dy != 0) && !capturing) MoveVirtual(dx, dy);
                    break;
                case WM_LBUTTONDOWN: case WM_LBUTTONUP:
                    remoteLeftDown = msg == WM_LBUTTONDOWN;
                    SendButton(l, 0, remoteLeftDown);
                    if (!remoteLeftDown) holder = null; // carried files were dropped on the target
                    break;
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
        if (mode == Mode.Local && capturing && msg == WM_LBUTTONUP)
        {
            // let go while we check what is dragged: swallow it, or Explorer would drop (even move) the files right
            // here at the edge; CaptureDrag ends the drag safely and the drop is replayed on the other PC
            releasedWhileCapturing = true;
            return true;
        }
        if (mode == Mode.Local && net.Count > 0)
        {
            if (msg == WM_MOUSEMOVE && !capturing && cfg.Me is Screen me
                && World.Exit(cfg.Screens, me, pt.X - vs.Left, pt.Y - vs.Top, Usable) is { } exit)
            {
                StartSwitchOut(pt, exit.s, exit.x, exit.y);
                return true; // swallow it: passed on, this move would put the cursor back on the edge after we park it
            }
            if (msg == WM_LBUTTONUP && holder != null) { var hd = holder; holder = null; RequestDrop(pt, hd); }
        }
        return false;
    }

    static void SendButton(Link l, byte btn, bool down) => l.Send(Msg.Button, Bytes(w => { w.Write(btn); w.Write(down); }));

    IntPtr KeyProc(int code, IntPtr wParam, IntPtr lParam)
    {
        var l = mode == Mode.Controlling ? net.Get(target?.Id) : null;
        if (code >= 0 && l != null)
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
        net.Get(target?.Id)?.Send(Msg.Leave, Bytes(w => w.Write(false)));
        BackToLocal(center);
    }

    void BackToLocal(Point p)
    {
        target = null;
        capturing = false;
        mode = Mode.Local;
        BeginInvoke(ShowCursors); // may be called from inside the hook: keep slow calls out of it
        SetCursorPos(p.X, p.Y);
    }

    // Cursor hit an edge of this screen that touches another PC's screen. If a drag is in progress, first learn
    // which files are being dragged.
    void StartSwitchOut(Point pt, Screen u, int x, int y)
    {
        if (LeftDown() && holder == null)
        {
            capturing = true;
            releasedWhileCapturing = false;
            BeginInvoke(() => CaptureDrag(pt, files =>
            {
                capturing = false;
                if (files != null) { heldFiles = files; holder = cfg.DeviceId; holderLabel = Badge.Describe(files); }
                SwitchOut(u, x, y);
                if (releasedWhileCapturing) { releasedWhileCapturing = false; DropNow(); }
            }));
        }
        else SwitchOut(u, x, y);
    }

    void SwitchOut(Screen u, int x, int y)
    {
        if (net.Get(u.Id) == null) return;
        if (LeftDown()) LeftUp(); // a non-file drag (e.g. selecting text) ends here instead of sticking
        var ps = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        center = new Point(ps.X + ps.Width / 2, ps.Y + ps.Height / 2);
        mode = Mode.Controlling;
        target = null;
        BeginInvoke(HideCursors); // the parked cursor would sit visibly in the middle of this screen
        SetCursorPos(center.X, center.Y);
        SwitchTo(u, x, y);
    }

    void MoveVirtual(int dx, int dy)
    {
        var (u, nx, ny) = World.Step(cfg.Screens, target, wx, wy, dx, dy, Usable);
        if (u.Id == target.Id)
        {
            (wx, wy) = (nx, ny);
            net.Get(u.Id)?.Send(Msg.Move, Bytes(w => { w.Write(nx - u.X); w.Write(ny - u.Y); }));
            if (Log.Verbose) Log.Write($"send move {u.Name} ({nx - u.X},{ny - u.Y}) delta ({dx},{dy})");
            return;
        }
        if (remoteLeftDown && holder == null) // a drag started on the target: ask it what is being dragged first
        {
            capturing = true;
            releasedWhileCapturing = false;
            pending = (u, nx, ny);
            net.Get(target.Id)?.Send(Msg.Leave, Bytes(w => w.Write(true)));
            captureTimeout?.Dispose();
            var t = captureTimeout = new System.Windows.Forms.Timer { Interval = 4000 };
            t.Tick += (_, _) =>
            {
                t.Dispose();
                if (!capturing || mode != Mode.Controlling) return;
                capturing = false;
                FinishCapture();
            };
            t.Start();
            return;
        }
        SwitchTo(u, nx, ny);
    }

    void FinishCapture()
    {
        SwitchTo(pending.s, pending.x, pending.y);
        if (releasedWhileCapturing) { releasedWhileCapturing = false; DropNow(); }
    }

    // The button was let go while we were finding out what is dragged: drop where the cursor ended up.
    void DropNow()
    {
        if (holder == null) return;
        if (mode == Mode.Controlling)
        {
            if (net.Get(target?.Id) is Link l) SendButton(l, 0, false); // the target got the holder with Enter: it drops
            holder = null;
        }
        else { var h = holder; holder = null; RequestDrop(Cursor.Position, h); }
    }

    // Moves control to screen u at layout point (x, y): another PC, or back to this one.
    void SwitchTo(Screen u, int x, int y)
    {
        if (target != null) net.Get(target.Id)?.Send(Msg.Leave, Bytes(w => w.Write(false)));
        remoteLeftDown = false;
        (wx, wy) = (x, y);
        if (u.Id == cfg.DeviceId) { BackToLocal(new Point(vs.Left + x - u.X, vs.Top + y - u.Y)); return; }
        var l = net.Get(u.Id);
        if (l == null) { BackToLocal(center); return; }
        target = u;
        Log.Write($"control -> {u.Name} at ({x - u.X},{y - u.Y}) of {u.W}x{u.H}");
        l.Send(Msg.Enter, Bytes(w => { w.Write(x - u.X); w.Write(y - u.Y); w.Write(holder ?? ""); w.Write(holderLabel ?? ""); }));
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
            // Explorer starts its drag only after the cursor has moved a little and a short delay: grabbing a file and
            // flicking to the edge at once used to finish this check before the drag existed, and the files were lost
            if (got == null && ticks < 30) { MoveAbs(pt.X - (ticks % 2), pt.Y, vs); return; }
            t.Dispose();
            if (got != null) LeftUp();
            var hide = new System.Windows.Forms.Timer { Interval = 150 };
            hide.Tick += (_, _) => { hide.Dispose(); catcher.Hide(); done(got); };
            hide.Start();
        };
        t.Start();
    }

    // ---------------- file transfer ----------------

    // The drag was released on this PC's screen: remember the folder under the cursor and ask the holder for the files.
    void RequestDrop(Point pt, string from)
    {
        if (from == cfg.DeviceId) return; // dropped back where it came from
        var h = RootWindowAt(pt); // capture now; resolving the folder (COM) happens outside the hook
        BeginInvoke(() =>
        {
            dropFolder = Files.FolderOf(h) ?? Files.Desktop;
            net.Get(from)?.Send(Msg.DropRequest, []);
        });
    }

    void SendHeldFiles(Link l)
    {
        var files = Interlocked.Exchange(ref heldFiles, null);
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

    // receive thread. shortcut: one transfer at a time across all peers; fine while only one drag can be in progress.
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
        if (net.Count == 0 || DateTime.UtcNow < clipIgnoreUntil) return; // ignore the change we just made ourselves
        try
        {
            if (Clipboard.ContainsText())
                net.SendAll(Msg.ClipText, Encoding.UTF8.GetBytes(Clipboard.GetText()));
            else if (Clipboard.ContainsImage())
            {
                using var img = Clipboard.GetImage();
                var ms = new MemoryStream();
                img.Save(ms, ImageFormat.Png);
                net.SendAll(Msg.ClipImage, ms.ToArray()); // silently skipped above Link.MaxBody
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

        // layout: [A 1920x1080][B 2560x1440 raised by 200], C (1920x1080) below A
        var a = new Screen("a", "A", 0, 0, 1920, 1080);
        var b = new Screen("b", "B", 1920, -200, 2560, 1440);
        var c = new Screen("c", "C", 0, 1080, 1920, 1080);
        Screen[] all = [a, b, c];
        static bool any(Screen s) => true;
        Check(World.Exit(all, a, 1919, 500, any) is { } e1 && e1.s == b && (e1.x, e1.y) == (1920, 500), "exit right into B");
        Check(World.Exit(all, a, 900, 1079, any) is { } e2 && e2.s == c, "exit bottom into C");
        Check(World.Exit(all, a, 0, 500, any) == null, "no screen on the left");
        Check(World.Exit(all, a, 1919, 500, s => s != b) == null, "disconnected screen blocks");
        var s1 = World.Step(all, b, 1925, 100, -10, 0, any);
        Check(s1.s == a && (s1.x, s1.y) == (1915, 100), "step from B back to A");
        var s2 = World.Step(all, b, 1925, -100, -10, 0, any);
        Check(s2.s == b && (s2.x, s2.y) == (1920, -100), "slide where nothing is beside B");
        Check(World.Step(all, b, 1925, 1200, -10, 0, any).s == c, "B's lower left edge touches C");
        var s3 = World.Step(all, a, 100, 1075, 0, 10, any);
        Check(s3.s == c && s3.y == 1085, "step down into C");
        var cfg = new Config { DeviceId = "a" };
        cfg.EnsureScreen("a", "A", 1920, 1080);
        cfg.EnsureScreen("b", "B", 2560, 1440);
        Check(cfg.Screens[1].X == 1920 && cfg.Screens[1].W == 2560, "new screen placed to the right");
        cfg.AddPeer("b", "B", ["10.0.0.2"]);
        cfg.RemovePeer("b");
        Check(cfg.Peers.Count == 0 && cfg.Screens.Count == 1 && cfg.Forgotten.Contains("b"), "remove peer");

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
