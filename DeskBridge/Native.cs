using System.Runtime.InteropServices;
using System.Text;

static class Native
{
    public const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14, WM_CLIPBOARDUPDATE = 0x031D;
    public const int WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204,
        WM_RBUTTONUP = 0x205, WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_MOUSEWHEEL = 0x20A, WM_MOUSEHWHEEL = 0x20E;
    public const int VK_LBUTTON = 0x01, VK_PAUSE = 0x13;
    public const uint LLMHF_INJECTED = 0x01, LLKHF_EXTENDED = 0x01, LLKHF_INJECTED = 0x10, LLKHF_UP = 0x80;

    public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint tid);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool AddClipboardFormatListener(IntPtr h);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }

    static uint Mouse(int dx, int dy, uint data, uint flags) =>
        SendInput(1, [new INPUT { type = 0, u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } } }], Marshal.SizeOf<INPUT>());

    // Absolute move over the whole virtual desktop (all monitors).
    // SetCursorPos moves the pointer even when SendInput's absolute move is ignored (seen on laptops whose pointer is a
    // touchpad/touchscreen); SendInput still follows so apps get real mouse-move input (hover, drag and drop).
    // null when both worked, else what failed (SendInput is refused e.g. while an admin window has focus).
    public static string MoveAbs(int x, int y, Rectangle vs)
    {
        bool set = SetCursorPos(x, y);
        int setErr = Marshal.GetLastWin32Error();
        uint sent = MoveAbsInput(x, y, vs);
        return set && sent == 1 ? null : $"SetCursorPos={set}(err {setErr}) SendInput={sent}(err {Marshal.GetLastWin32Error()})";
    }

    static uint MoveAbsInput(int x, int y, Rectangle vs) =>
        Mouse((int)((x - vs.Left) * 65535L / Math.Max(1, vs.Width - 1)), (int)((y - vs.Top) * 65535L / Math.Max(1, vs.Height - 1)), 0, 0x0001 | 0x8000 | 0x4000);

    // btn: 0 left, 1 right, 2 middle
    public static void Button(int btn, bool down) =>
        Mouse(0, 0, 0, btn switch { 0 => down ? 0x02u : 0x04u, 1 => down ? 0x08u : 0x10u, _ => down ? 0x20u : 0x40u });

    public static void LeftUp() => Button(0, false);

    public static void Wheel(short delta, bool horizontal) => Mouse(0, 0, (uint)delta, horizontal ? 0x1000u : 0x0800u);

    // vk == 0: scancode-only key (sent by the Linux port, which has no virtual-key codes)
    public static void Key(ushort vk, ushort scan, bool extended, bool up) =>
        SendInput(1, [new INPUT { type = 1, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan,
            dwFlags = (up ? 0x2u : 0) | (extended ? 0x1u : 0) | (vk == 0 ? 0x8u : 0) } } }], Marshal.SizeOf<INPUT>());

    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO ci);
    [DllImport("user32.dll")] static extern IntPtr CreateCursor(IntPtr inst, int x, int y, int w, int h, byte[] and, byte[] xor);
    [DllImport("user32.dll")] static extern bool SetSystemCursor(IntPtr cursor, uint id);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, IntPtr v, uint winIni);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, ref MOUSEKEYS v, uint winIni);
    [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT pt; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEKEYS { public uint cbSize, dwFlags, iMaxSpeed, iTimeToMaxSpeed, iCtrlSpeed, r1, r2; }
    const uint SPI_GETMOUSEKEYS = 0x36, SPI_SETMOUSEKEYS = 0x37, SPI_SETCURSORS = 0x57;
    static readonly uint[] CursorIds = [32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651];
    static MOUSEKEYS? savedMouseKeys;

    // While this PC controls the peer: swap every system cursor for a blank one (SetSystemCursor consumes each handle).
    public static void HideCursors()
    {
        byte[] and = Enumerable.Repeat((byte)0xFF, 128).ToArray(), xor = new byte[128];
        foreach (var id in CursorIds) SetSystemCursor(CreateCursor(GetModuleHandle(null), 0, 0, 32, 32, and, xor), id);
    }

    // Reloads the user's cursor scheme.
    public static void ShowCursors() => SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, 0);

    // Windows hides the pointer on PCs with no mouse attached (or after touch input), so injected moves are invisible.
    // Same workaround as Synergy: turn on Mouse Keys while being controlled, which forces the cursor to show.
    public static void ForceCursorVisible()
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (savedMouseKeys != null || !GetCursorInfo(ref ci) || (ci.flags & 1) != 0) return; // CURSOR_SHOWING: nothing to do
        var mk = new MOUSEKEYS { cbSize = (uint)Marshal.SizeOf<MOUSEKEYS>() };
        if (!SystemParametersInfo(SPI_GETMOUSEKEYS, mk.cbSize, ref mk, 0) || (mk.dwFlags & 1) != 0) return;
        savedMouseKeys = mk;
        var on = mk;
        on.dwFlags |= 0x3; // MKF_MOUSEKEYSON | MKF_AVAILABLE
        SystemParametersInfo(SPI_SETMOUSEKEYS, on.cbSize, ref on, 0);
    }

    public static void RestoreMouseKeys()
    {
        if (savedMouseKeys is not MOUSEKEYS mk) return;
        SystemParametersInfo(SPI_SETMOUSEKEYS, mk.cbSize, ref mk, 0);
        savedMouseKeys = null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHSTOCKICONINFO { public uint cbSize; public IntPtr hIcon; public int iSysImageIndex, iIcon; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath; }
    [DllImport("shell32.dll")] static extern int SHGetStockIconInfo(uint siid, uint flags, ref SHSTOCKICONINFO info);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    // Windows' own 32px icon for a stock item (file, folder, ...); null if unavailable.
    public static Bitmap StockIcon(uint siid)
    {
        var info = new SHSTOCKICONINFO { cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>() };
        if (SHGetStockIconInfo(siid, 0x100, ref info) != 0) return null; // SHGSI_ICON
        using (var ic = Icon.FromHandle(info.hIcon))
        {
            var bmp = ic.ToBitmap();
            DestroyIcon(info.hIcon);
            return bmp;
        }
    }

    public static bool LeftDown() => (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

    public static IntPtr RootWindowAt(Point p) => GetAncestor(WindowFromPoint(new POINT { X = p.X, Y = p.Y }), 2);

    public static string ClassName(IntPtr h)
    {
        var sb = new StringBuilder(256);
        GetClassName(h, sb, sb.Capacity);
        return sb.ToString();
    }
}

static class Files
{
    public static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    // Folder shown by the Explorer window (or desktop) whose top-level handle is h; null if it is something else.
    public static string FolderOf(IntPtr h)
    {
        if (Native.ClassName(h) is "Progman" or "WorkerW") return Desktop;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
        // shortcut: with several Win11 Explorer tabs in one window this takes the first matching tab; add active-tab detection if that bites.
        foreach (dynamic w in shell.Windows())
        {
            try
            {
                if ((long)w.HWND == h.ToInt64())
                {
                    string path = w.Document.Folder.Self.Path;
                    return Directory.Exists(path) ? path : null; // virtual folders like "This PC" have no path
                }
            }
            catch (Exception) { } // non-Explorer shell windows (e.g. IE-hosted) lack these members
        }
        return null;
    }

    // Validates a peer-supplied relative path and maps it under root. Top-level names that already exist get " (n)".
    public static string SafeTarget(string root, string rel, Dictionary<string, string> topMap)
    {
        var parts = rel.Split('\\', '/');
        if (Path.IsPathRooted(rel) || parts.Any(p => p is "" or "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("unsafe path: " + rel);
        if (!topMap.TryGetValue(parts[0], out var top)) topMap[parts[0]] = top = UniqueName(root, parts[0]);
        parts[0] = top;
        var full = Path.GetFullPath(Path.Combine([root, .. parts]));
        if (!full.StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("unsafe path: " + rel);
        return full;
    }

    public static string UniqueName(string dir, string name)
    {
        string b = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name), cand = name;
        for (int n = 2; File.Exists(Path.Combine(dir, cand)) || Directory.Exists(Path.Combine(dir, cand)); n++) cand = $"{b} ({n}){ext}";
        return cand;
    }
}

static class Firewall
{
    const string Rule = "DeskBridge";

    // Windows blocks inbound traffic on "Public" networks unless a rule allows it, so pairing finds nothing.
    // Adds an inbound allow rule for this exe (all profiles) once, asking for admin rights via UAC.
    public static void EnsureRule()
    {
        if (Exists()) return;
        var ask = MessageBox.Show("다른 PC가 이 PC를 찾고 연결하려면 Windows 방화벽에서 DeskBridge를 허용해야 합니다.\n" +
            "지금 허용할까요? (관리자 권한 확인 창이 뜹니다)", "DeskBridge", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (ask != DialogResult.Yes) return;
        var exe = Environment.ProcessPath;
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("netsh",
                $"advfirewall firewall add rule name=\"{Rule}\" dir=in action=allow program=\"{exe}\" enable=yes profile=any")
            { UseShellExecute = true, Verb = "runas", WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden });
            p.WaitForExit();
        }
        catch (System.ComponentModel.Win32Exception) { } // UAC declined
    }

    static bool Exists()
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("netsh", $"advfirewall firewall show rule name=\"{Rule}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0; // non-zero: no rule with that name
        }
        catch (System.ComponentModel.Win32Exception) { return true; } // can't check: don't nag
    }
}
