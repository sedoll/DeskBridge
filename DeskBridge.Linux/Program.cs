// DeskBridge for Linux (X11/Xorg sessions). Mouse, keyboard and text clipboard; the screen layout is edited on Windows
// (or placed here during setup) and shared between all PCs.
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using static X;

static class Program
{
    static int Main(string[] args)
    {
        if (args is ["--selftest"]) return SelfTest.Run();
        if (args.Contains("--debug")) Log.Verbose = Log.Echo = true; // every event and mouse move, printed here and logged
        var cfg = Config.Load();
        Discovery.StartResponder(cfg);
        var dpy = XOpenDisplay(null);
        if (dpy == 0) { Console.Error.WriteLine("X 디스플레이를 열 수 없습니다. Xorg 세션에서 실행하세요 (Wayland는 지원하지 않습니다)."); return 1; }
        int s = XDefaultScreen(dpy);
        cfg.EnsureScreen(cfg.DeviceId, Environment.MachineName, XDisplayWidth(dpy, s), XDisplayHeight(dpy, s));
        if (args.Contains("setup") || cfg.Validate() != null) Setup.Run(cfg);
        if (cfg.Validate() is string err) { Console.Error.WriteLine(err); return 1; }
        cfg.Save();
        new LinuxApp(cfg, dpy).Run();
        return 0;
    }
}

static class Setup
{
    public static void Run(Config cfg)
    {
        Console.WriteLine("DeskBridge 설정 (Enter = 현재 값 유지)");
        Console.Write("비밀번호 (모든 PC가 같게, 8자 이상): ");
        var key = ReadHidden();
        if (key != "") cfg.Key = key;

        foreach (var p in cfg.Peers.ToList())
        {
            Console.Write($"연결된 PC {p.Name} — 연결 해제할까요? (y/N): ");
            if ((Console.ReadLine() ?? "").Trim() == "y") cfg.RemovePeer(p.Id);
        }

        Console.WriteLine("같은 네트워크에서 PC를 찾는 중...");
        var list = Discovery.Find(cfg.Port, cfg.DeviceId, 1500).Where(f => !cfg.Peers.Any(p => p.Id == f.Id)).ToList();
        for (int i = 0; i < list.Count; i++) Console.WriteLine($"  {i + 1}. {list[i].Name} ({list[i].Addr})");
        if (list.Count == 0) { Console.WriteLine("  새로 찾은 PC 없음 (다른 PC에서 이 PC를 추가해도 됩니다)."); }
        else
        {
            Console.Write($"추가할 번호, 쉼표로 여러 개 (최대 {Config.MaxPeers}대, Enter = 건너뛰기): ");
            foreach (var part in (Console.ReadLine() ?? "").Split(',', StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(part, out var n) || n < 1 || n > list.Count || cfg.Peers.Count >= Config.MaxPeers) continue;
                var f = list[n - 1];
                cfg.Forgotten = cfg.Forgotten.Where(x => x != f.Id).ToList();
                cfg.AddPeer(f.Id, f.Name, [f.Addr.ToString()]);
                Console.Write($"  {f.Name} 화면 위치: l=왼쪽 r=오른쪽 t=위 b=아래 (Enter = 오른쪽): ");
                Place(cfg, f.Id, f.Name, (Console.ReadLine() ?? "").Trim());
            }
        }
        cfg.Save();
        Console.WriteLine("저장했습니다: " + Config.FilePath + "\n화면 배치는 Windows PC의 설정 창에서 끌어서 바꿀 수 있습니다.");
    }

    // Puts a new PC's screen against one side of ours (size is corrected when it first connects).
    static void Place(Config cfg, string id, string name, string side)
    {
        var me = cfg.Me;
        cfg.Screens = cfg.Screens.Where(s => s.Id != id).ToList();
        const int w = 1920, h = 1080;
        var (x, y) = side switch
        {
            "l" => (me.X - w, me.Y),
            "t" => (me.X, me.Y - h),
            "b" => (me.X, me.Y + me.H),
            _ => (me.X + me.W, me.Y),
        };
        cfg.Screens = [.. cfg.Screens, new Screen(id, name, x, y, w, h)];
        cfg.LayoutStamp = DateTime.UtcNow.Ticks;
    }

    static string ReadHidden()
    {
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var sb = new StringBuilder();
        for (ConsoleKeyInfo k; (k = Console.ReadKey(true)).Key != ConsoleKey.Enter;)
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        Console.WriteLine();
        return sb.ToString();
    }
}

// Windows sends (virtual key, set-1 scancode, extended); X wants evdev code + 8. Linux sends vk 0 + scancode,
// which the Windows side injects as a scancode (Hangul/Hanja go by virtual key: they have no stable scancode).
static class Keys
{
    const ushort VK_HANGUL = 0x15, VK_HANJA = 0x19;
    const int KEY_HANGEUL = 122, KEY_HANJA = 123;
    public const int KEY_PAUSE = 119;
    static readonly Dictionary<int, int> ExtToEvdev = new()
    {
        [0x1C] = 96, [0x1D] = 97, [0x35] = 98, [0x37] = 99, [0x38] = 100, [0x45] = 69, [0x47] = 102, [0x48] = 103,
        [0x49] = 104, [0x4B] = 105, [0x4D] = 106, [0x4F] = 107, [0x50] = 108, [0x51] = 109, [0x52] = 110, [0x53] = 111,
        [0x5B] = 125, [0x5C] = 126, [0x5D] = 127,
    };
    static readonly Dictionary<int, int> EvdevToExt = ExtToEvdev.ToDictionary(p => p.Value, p => p.Key);

    // 0 = no mapping
    public static int ToEvdev(ushort vk, ushort scan, bool ext) =>
        vk == VK_HANGUL ? KEY_HANGEUL : vk == VK_HANJA ? KEY_HANJA
        : ext ? ExtToEvdev.GetValueOrDefault(scan)
        : scan is >= 1 and <= 88 ? scan : 0; // evdev codes 1..88 equal the set-1 scancodes

    public static (ushort vk, ushort scan, bool ext)? FromEvdev(int code) =>
        code == KEY_HANGEUL ? (VK_HANGUL, 0, false) : code == KEY_HANJA ? (VK_HANJA, 0, false)
        : code is >= 1 and <= 88 ? ((ushort)0, (ushort)code, false)
        : EvdevToExt.TryGetValue(code, out var s) ? ((ushort)0, (ushort)s, true) : null;
}


// Same model as Windows: the PC whose physical mouse moves tracks the cursor across the layout and sends the PC
// under it absolute positions.
sealed class LinuxApp
{
    enum Mode { Local, Controlling, Controlled }
    const byte Gone = 255; // inbox marker: that peer's link dropped

    readonly Config cfg;
    readonly Net net;
    readonly nint dpy;
    readonly nuint root;
    int w, h, cx, cy;
    readonly BlockingCollection<(string from, byte t, byte[] b)> inbox = new();
    readonly HashSet<uint> injKeys = [], injButtons = [];
    Mode mode = Mode.Local;
    Screen target;     // controlling: screen under the cursor
    int wx, wy;        // controlling: cursor in layout coordinates
    string controller; // controlled: who is driving this PC
    string lastClip, lastStatus;
    bool clipOk = true;

    public LinuxApp(Config cfg, nint dpy)
    {
        this.cfg = cfg;
        this.dpy = dpy;
        root = XDefaultRootWindow(dpy);
        int s = XDefaultScreen(dpy);
        (w, h) = (XDisplayWidth(dpy, s), XDisplayHeight(dpy, s));
        (cx, cy) = (w / 2, h / 2);
        net = new Net(cfg)
        {
            ScreenSize = () => (w, h),
            Status = s => { if (s != lastStatus) Console.WriteLine(lastStatus = s); },
            Notify = Console.WriteLine,
            OnMessage = (from, t, b) => inbox.Add((from, t, b)),
            Disconnected = from => inbox.Add((from, Gone, [])),
        };
    }

    public void Run()
    {
        net.Start();
        var ev = Marshal.AllocHGlobal(192); // sizeof(XEvent) on 64-bit
        long nextClip = 0;
        // all X calls stay on this thread; network threads only fill the inbox
        while (true)
        {
            if (inbox.TryTake(out var m, mode == Mode.Controlling ? 1 : 8))
                do OnMessage(m.from, m.t, m.b); while (inbox.TryTake(out m));
            if (mode == Mode.Controlling) PumpGrabbed(ev);
            else if (mode == Mode.Local && net.Count > 0) PollEdge();
            if (Environment.TickCount64 >= nextClip) { nextClip = Environment.TickCount64 + 1000; PollClipboard(); PollResolution(); }
        }
    }

    // Resolution can change while running (xrandr, display settings, NoMachine resizing the screen to its window).
    void PollResolution()
    {
        // XDisplayWidth is cached at connect; the root window's geometry is the live size
        if (XGetGeometry(dpy, root, out _, out _, out _, out uint nw, out uint nh, out _, out _) == 0 || (nw == w && nh == h) || nw == 0) return;
        Log.Write($"resolution {w}x{h} -> {nw}x{nh}");
        (w, h) = ((int)nw, (int)nh);
        (cx, cy) = (w / 2, h / 2);
        lock (cfg)
        {
            cfg.EnsureScreen(cfg.DeviceId, Environment.MachineName, w, h);
            try { cfg.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        net.AnnounceSize();
    }

    bool Usable(Screen s) => s.Id == cfg.DeviceId || net.Connected(s.Id);

    // ---------------- this PC's mouse goes to another PC ----------------

    void PollEdge()
    {
        if (!XQueryPointer(dpy, root, out _, out _, out int x, out int y, out _, out _, out uint mask)) return;
        // shortcut: no crossing while a button is held (drag-and-drop across PCs is Windows-only)
        if ((mask & 0x1F00) != 0 || cfg.Me is not Screen me) return;
        if (World.Exit(cfg.Screens, me, x, y, Usable) is not { } exit) return;
        const uint masks = (1 << 2) | (1 << 3) | (1 << 6); // ButtonPress | ButtonRelease | PointerMotion
        if (XGrabPointer(dpy, root, false, masks, 1, 1, 0, 0, 0) != 0) return; // someone else holds a grab
        if (XGrabKeyboard(dpy, root, false, 1, 1, 0) != 0) { XUngrabPointer(dpy, 0); return; }
        XWarpPointer(dpy, 0, root, 0, 0, 0, 0, cx, cy);
        XSync(dpy, true);
        mode = Mode.Controlling;
        target = null;
        SwitchTo(exit.s, exit.x, exit.y);
    }

    static int I(nint ev, int off) => Marshal.ReadInt32(ev, off);

    void PumpGrabbed(nint ev)
    {
        var l = net.Get(target?.Id);
        if (l == null) { BackToLocal(cx, cy); return; }
        int lastX = int.MinValue, lastY = 0;
        while (mode == Mode.Controlling && XPending(dpy) > 0)
        {
            XNextEvent(dpy, ev);
            switch (I(ev, 0))
            {
                case 6: (lastX, lastY) = (I(ev, 72), I(ev, 76)); break; // MotionNotify x_root, y_root
                case 4: case 5: Button((uint)I(ev, 84), I(ev, 0) == 4, l); break;
                case 2: case 3:
                    {
                        int code = I(ev, 84) - 8;
                        bool up = I(ev, 0) == 3;
                        if (code == Keys.KEY_PAUSE) { if (!up) ForceLocal(); break; } // emergency: take the mouse back
                        if (Keys.FromEvdev(code) is var (vk, scan, ext))
                            l.Send(Msg.Key, Bytes(wr => { wr.Write(vk); wr.Write(scan); wr.Write(ext); wr.Write(up); }));
                        break;
                    }
            }
        }
        // only the final position counts: every queued motion is relative to the same warp to center
        if (mode == Mode.Controlling && lastX != int.MinValue && (lastX != cx || lastY != cy))
        {
            XWarpPointer(dpy, 0, root, 0, 0, 0, 0, cx, cy);
            XFlush(dpy);
            MoveVirtual(lastX - cx, lastY - cy);
        }
    }

    void MoveVirtual(int dx, int dy)
    {
        var (u, nx, ny) = World.Step(cfg.Screens, target, wx, wy, dx, dy, Usable);
        if (u.Id != target.Id) { SwitchTo(u, nx, ny); return; }
        (wx, wy) = (nx, ny);
        net.Get(u.Id)?.Send(Msg.Move, Bytes(wr => { wr.Write(nx - u.X); wr.Write(ny - u.Y); }));
    }

    // Moves control to screen u at layout point (x, y): another PC, or back to this one.
    void SwitchTo(Screen u, int x, int y)
    {
        if (target != null) net.Get(target.Id)?.Send(Msg.Leave, Bytes(wr => wr.Write(false)));
        (wx, wy) = (x, y);
        var l = net.Get(u.Id);
        if (u.Id == cfg.DeviceId) { BackToLocal(x - u.X, y - u.Y); return; }
        if (l == null) { BackToLocal(cx, cy); return; }
        target = u;
        Log.Write($"control -> {u.Name} at ({x - u.X},{y - u.Y}) of {u.W}x{u.H}");
        l.Send(Msg.Enter, Bytes(wr => { wr.Write(x - u.X); wr.Write(y - u.Y); wr.Write(""); }));
    }

    static void Button(uint b, bool down, Link l)
    {
        if (b is 1 or 2 or 3)
        {
            byte btn = b switch { 1 => 0, 3 => 1, _ => 2 };
            l.Send(Msg.Button, Bytes(wr => { wr.Write(btn); wr.Write(down); }));
        }
        else if (down && b is >= 4 and <= 7)
        {
            short d = b is 4 or 7 ? (short)120 : (short)-120; // 4 up, 5 down, 6 left, 7 right
            bool hz = b >= 6;
            l.Send(Msg.Wheel, Bytes(wr => { wr.Write(d); wr.Write(hz); }));
        }
    }

    void BackToLocal(int x, int y)
    {
        if (mode == Mode.Controlling)
        {
            XUngrabKeyboard(dpy, 0);
            XUngrabPointer(dpy, 0);
        }
        XWarpPointer(dpy, 0, root, 0, 0, 0, 0, x, y);
        XFlush(dpy);
        mode = Mode.Local;
        target = null;
    }

    void ForceLocal()
    {
        net.Get(target?.Id)?.Send(Msg.Leave, Bytes(wr => wr.Write(false)));
        BackToLocal(cx, cy);
    }

    // ---------------- another PC's mouse comes to this one ----------------

    void OnMessage(string from, byte t, byte[] b)
    {
        var r = new BinaryReader(new MemoryStream(b));
        bool fromController = mode == Mode.Controlled && from == controller;
        switch (t)
        {
            case Msg.Enter:
                {
                    int x = r.ReadInt32(), y = r.ReadInt32();
                    if (mode == Mode.Controlling) BackToLocal(cx, cy); // another PC's mouse took over
                    if (mode == Mode.Controlled && controller != from) ReleaseInjected();
                    controller = from;
                    mode = Mode.Controlled;
                    XTestFakeMotionEvent(dpy, -1, x, y, 0);
                    Log.Write($"enter from {from[..Math.Min(8, from.Length)]}: ({x},{y}) on {w}x{h}");
                    break;
                }
            case Msg.Move:
                {
                    int x = r.ReadInt32(), y = r.ReadInt32();
                    if (!fromController) break;
                    XTestFakeMotionEvent(dpy, -1, Math.Clamp(x, 0, w - 1), Math.Clamp(y, 0, h - 1), 0);
                    if (Log.Verbose) Log.Write($"move to ({x},{y})");
                    break;
                }
            case Msg.Button:
                {
                    uint b2 = r.ReadByte() switch { 0 => 1u, 1 => 3u, _ => 2u };
                    bool down = r.ReadBoolean();
                    if (!fromController) break;
                    XTestFakeButtonEvent(dpy, b2, down, 0);
                    if (down) injButtons.Add(b2); else injButtons.Remove(b2);
                    break;
                }
            case Msg.Wheel:
                {
                    short d = r.ReadInt16();
                    bool hz = r.ReadBoolean();
                    if (!fromController || d == 0) break;
                    uint btn = hz ? (d > 0 ? 7u : 6u) : (d > 0 ? 4u : 5u);
                    for (int i = Math.Max(1, Math.Abs(d) / 120); i > 0; i--) { XTestFakeButtonEvent(dpy, btn, true, 0); XTestFakeButtonEvent(dpy, btn, false, 0); }
                    break;
                }
            case Msg.Key:
                {
                    ushort vk = r.ReadUInt16(), scan = r.ReadUInt16();
                    bool ext = r.ReadBoolean(), up = r.ReadBoolean();
                    int code = Keys.ToEvdev(vk, scan, ext);
                    if (!fromController || code == 0) break;
                    uint kc = (uint)code + 8;
                    XTestFakeKeyEvent(dpy, kc, !up, 0);
                    if (up) injKeys.Remove(kc); else injKeys.Add(kc);
                    break;
                }
            case Msg.Leave:
                {
                    bool capture = r.ReadBoolean();
                    if (!fromController) break;
                    StopControlled();
                    if (capture) net.Get(from)?.Send(Msg.Return, Bytes(wr => wr.Write(false))); // no file drags on Linux
                    break;
                }
            case Msg.ClipText:
                SetClipboard(Encoding.UTF8.GetString(b));
                break;
            case Gone:
                if (mode == Mode.Controlling && target?.Id == from) BackToLocal(cx, cy);
                if (mode == Mode.Controlled && controller == from) StopControlled();
                break;
            // ClipImage and file transfer are Windows-only; Linux never asks for files, so none arrive
        }
        XFlush(dpy);
    }

    void StopControlled()
    {
        ReleaseInjected();
        mode = Mode.Local;
        controller = null;
    }

    void ReleaseInjected()
    {
        foreach (var k in injKeys) XTestFakeKeyEvent(dpy, k, false, 0);
        foreach (var b in injButtons) XTestFakeButtonEvent(dpy, b, false, 0);
        injKeys.Clear();
        injButtons.Clear();
    }

    static byte[] Bytes(Action<BinaryWriter> f)
    {
        var ms = new MemoryStream();
        using (var wr = new BinaryWriter(ms)) f(wr);
        return ms.ToArray();
    }

    // ---------------- clipboard (text, via xclip) ----------------

    // shortcut: polls xclip once a second; switch to X selection events if the delay or process spawning matters.
    void PollClipboard()
    {
        if (net.Count == 0 || !clipOk) return;
        var s = Xclip("-o", null);
        if (s == null || s == lastClip) return;
        lastClip = s;
        if (s.Length > 0) net.SendAll(Msg.ClipText, Encoding.UTF8.GetBytes(s));
    }

    void SetClipboard(string s)
    {
        if (s.Length == 0 || !clipOk) return;
        lastClip = s; // so the next poll doesn't echo it back
        Xclip("-i", s);
    }

    string Xclip(string mode, string input)
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("xclip", ["-selection", "clipboard", mode])
            {
                RedirectStandardInput = input != null, RedirectStandardOutput = input == null, RedirectStandardError = true,
                StandardOutputEncoding = input == null ? Encoding.UTF8 : null,
            });
            if (input != null) { p.StandardInput.Write(input); p.StandardInput.Close(); return null; } // xclip stays to serve the selection
            var outTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(500)) { p.Kill(); return null; }
            return p.ExitCode == 0 ? outTask.Result : null; // non-zero: clipboard empty or not text
        }
        catch (Win32Exception)
        {
            clipOk = false;
            Console.WriteLine("xclip이 없어 클립보드 공유를 끕니다 (sudo apt install xclip).");
            return null;
        }
    }
}

static class X
{
    const string L = "libX11.so.6", T = "libXtst.so.6";
    [DllImport(L)] public static extern nint XOpenDisplay(string name);
    [DllImport(L)] public static extern nuint XDefaultRootWindow(nint d);
    [DllImport(L)] public static extern int XDefaultScreen(nint d);
    [DllImport(L)] public static extern int XDisplayWidth(nint d, int screen);
    [DllImport(L)] public static extern int XDisplayHeight(nint d, int screen);
    [DllImport(L)] public static extern int XGetGeometry(nint d, nuint drawable, out nuint root, out int x, out int y, out uint w, out uint h, out uint border, out uint depth);
    [DllImport(L)] public static extern bool XQueryPointer(nint d, nuint w, out nuint root, out nuint child, out int rootX, out int rootY, out int winX, out int winY, out uint mask);
    [DllImport(L)] public static extern int XGrabPointer(nint d, nuint w, bool ownerEvents, uint mask, int pointerMode, int keyboardMode, nuint confine, nuint cursor, nuint time);
    [DllImport(L)] public static extern int XUngrabPointer(nint d, nuint time);
    [DllImport(L)] public static extern int XGrabKeyboard(nint d, nuint w, bool ownerEvents, int pointerMode, int keyboardMode, nuint time);
    [DllImport(L)] public static extern int XUngrabKeyboard(nint d, nuint time);
    [DllImport(L)] public static extern int XWarpPointer(nint d, nuint src, nuint dst, int sx, int sy, uint sw, uint sh, int dx, int dy);
    [DllImport(L)] public static extern int XPending(nint d);
    [DllImport(L)] public static extern int XNextEvent(nint d, nint ev);
    [DllImport(L)] public static extern int XFlush(nint d);
    [DllImport(L)] public static extern int XSync(nint d, bool discard);
    [DllImport(T)] public static extern int XTestFakeMotionEvent(nint d, int screen, int x, int y, nuint delay);
    [DllImport(T)] public static extern int XTestFakeButtonEvent(nint d, uint button, bool press, nuint delay);
    [DllImport(T)] public static extern int XTestFakeKeyEvent(nint d, uint keycode, bool press, nuint delay);
}

static class SelfTest
{
    public static int Run()
    {
        bool ok = true;
        void Check(bool c, string name) { Console.WriteLine((c ? "PASS " : "FAIL ") + name); ok &= c; }
        Check(Keys.ToEvdev(0x41, 0x1E, false) == 30, "A key");
        Check(Keys.ToEvdev(0x26, 0x48, true) == 103, "Up arrow (extended)");
        Check(Keys.ToEvdev(0x15, 0x72, false) == 122, "Hangul by vk");
        Check(Keys.ToEvdev(0, 0x48, false) == 72, "keypad 8 (not extended)");
        bool round = true;
        foreach (var code in Enumerable.Range(1, 127))
            if (Keys.FromEvdev(code) is var (vk, scan, ext)) round &= Keys.ToEvdev(vk, scan, ext) == code;
        Check(round, "evdev -> windows -> evdev round trip");
        Check(Keys.FromEvdev(Keys.KEY_PAUSE) == null, "pause not forwarded");
        return ok ? 0 : 1;
    }
}
