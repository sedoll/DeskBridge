// Platform-neutral parts shared by the Windows app and the Linux port: config, screen layout, discovery, connections.
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

sealed record Peer(string Id, string Name, List<string> Addrs);

// One PC's screen placed in the shared layout ("world" pixel coordinates). Lists of these are replaced, never mutated,
// so other threads can read them without locks.
sealed record Screen(string Id, string Name, int X, int Y, int W, int H)
{
    public bool Contains(int x, int y) => x >= X && x < X + W && y >= Y && y < Y + H;
}

sealed class Config
{
    public const int MaxPeers = 3; // 4 PCs in total

    public string DeviceId { get; set; } = "";
    public int Port { get; set; } = 24850;
    public string Key { get; set; } = "";
    public string Peer { get; set; } = "";                 // optional manual addresses, comma separated (Tailscale IP, DDNS, ...)
    public List<Peer> Peers { get; set; } = [];
    public List<string> Forgotten { get; set; } = [];      // removed by the user: not re-added when another PC mentions them
    public List<Screen> Screens { get; set; } = [];
    public long LayoutStamp { get; set; }                  // newer layout wins when PCs disagree

    // One config per user, not per exe copy: every copy of the exe used to get its own id and show up as another PC.
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskBridge");
    public static string FilePath => Path.Combine(Dir, "deskbridge.json");
    static readonly object gate = new();

    // Missing or unreadable file -> defaults (the settings window then opens because Validate fails).
    public static Config Load()
    {
        Config c;
        try
        {
            Directory.CreateDirectory(Dir);
            var legacy = Path.Combine(AppContext.BaseDirectory, "deskbridge.json"); // where older versions kept it
            if (!File.Exists(FilePath) && File.Exists(legacy)) File.Copy(legacy, FilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try { c = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config(); }
        catch (Exception e) when (e is IOException or JsonException) { c = new Config(); }
        (c.Peers, c.Forgotten, c.Screens) = (c.Peers ?? [], c.Forgotten ?? [], c.Screens ?? []);
        foreach (var p in c.Peers.Where(p => p.Name == Environment.MachineName).ToList()) c.RemovePeer(p.Id); // old copies of this PC
        if (string.IsNullOrEmpty(c.DeviceId))
        {
            c.DeviceId = Guid.NewGuid().ToString("N");
            try { c.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return c;
    }

    public string Validate() =>
        (Key ?? "").Length < 8 ? "비밀번호를 8자 이상으로 정해 주세요 (모든 PC가 같아야 합니다)."
        : Port is < 1 or > 65535 ? "포트는 1~65535 사이여야 합니다."
        : null;

    public void Save()
    {
        lock (gate) File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    [System.Text.Json.Serialization.JsonIgnore] public Screen Me => Screens.Find(s => s.Id == DeviceId);

    // Adds a screen for id (to the right of everything) or updates its name and size in place.
    public void EnsureScreen(string id, string name, int w, int h)
    {
        var list = new List<Screen>(Screens);
        int i = list.FindIndex(s => s.Id == id);
        if (i >= 0) list[i] = list[i] with { Name = name, W = w > 0 ? w : list[i].W, H = h > 0 ? h : list[i].H };
        else list.Add(new Screen(id, name, list.Count == 0 ? 0 : list.Max(s => s.X + s.W), list.Count == 0 ? 0 : list[0].Y,
            w > 0 ? w : 1920, h > 0 ? h : 1080));
        Screens = list;
    }

    public void AddPeer(string id, string name, IEnumerable<string> addrs)
    {
        var list = new List<Peer>(Peers);
        int i = list.FindIndex(p => p.Id == id);
        var merged = addrs.Concat(i >= 0 ? list[i].Addrs : []).Where(a => IPAddress.TryParse(a, out _)).Distinct().Take(16).ToList();
        var p = new Peer(id, name, merged);
        if (i >= 0) list[i] = p; else list.Add(p);
        Peers = list;
    }

    public void RemovePeer(string id)
    {
        Peers = Peers.Where(p => p.Id != id).ToList();
        Screens = Screens.Where(s => s.Id != id).ToList();
        if (!Forgotten.Contains(id)) Forgotten = [.. Forgotten, id];
        LayoutStamp = DateTime.UtcNow.Ticks;
    }
}

// Diagnostic log next to the config (deskbridge.log). Written by a background thread, because it is also called
// from inside the mouse hook, which must never wait on the disk.
static class Log
{
    public static string FilePath => Path.Combine(Config.Dir, "deskbridge.log");
    public static volatile bool Verbose; // every mouse move too (debug window / --debug)
    public static bool Echo { get; set; } // also print to the console (Linux --debug)
    static readonly BlockingCollection<string> queue = new(4096);

    static Log() => new Thread(() =>
    {
        foreach (var line in queue.GetConsumingEnumerable())
        {
            try
            {
                var f = new FileInfo(FilePath);
                if (f.Exists && f.Length > 2 << 20) f.Delete(); // keep it small
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }) { IsBackground = true, Name = "log" }.Start();

    public static void Write(string s)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {s}";
        if (Echo) Console.WriteLine(line);
        queue.TryAdd(line); // full queue: drop the line
    }
}

// Cursor movement across the shared layout.
static class World
{
    public static Screen At(IEnumerable<Screen> all, int x, int y, Func<Screen, bool> usable) =>
        all.FirstOrDefault(s => s.Contains(x, y) && usable(s));

    // Cursor at (lx, ly) on our own screen is pressed against an edge that touches another usable screen -> that
    // screen and the world point just across the edge.
    public static (Screen s, int x, int y)? Exit(IEnumerable<Screen> all, Screen me, int lx, int ly, Func<Screen, bool> usable)
    {
        foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
        {
            bool at = dx < 0 ? lx <= 0 : dx > 0 ? lx >= me.W - 1 : dy < 0 ? ly <= 0 : ly >= me.H - 1;
            if (!at) continue;
            int x = me.X + lx + dx, y = me.Y + ly + dy;
            if (At(all, x, y, usable) is Screen u && u.Id != me.Id) return (u, x, y);
        }
        return null;
    }

    // Moves the virtual cursor (x, y on screen cur) by (dx, dy). Where no usable screen is, it slides along cur's edge.
    public static (Screen s, int x, int y) Step(IEnumerable<Screen> all, Screen cur, int x, int y, int dx, int dy, Func<Screen, bool> usable)
    {
        int nx = x + dx, ny = y + dy;
        if (cur.Contains(nx, ny)) return (cur, nx, ny);
        if (At(all, nx, ny, usable) is Screen u) return (u, nx, ny);
        return (cur, Math.Clamp(nx, cur.X, cur.X + cur.W - 1), Math.Clamp(ny, cur.Y, cur.Y + cur.H - 1));
    }
}

static class Discovery
{
    const string Ask = "DESKBRIDGE?", Answer = "DESKBRIDGE!";
    public record Found(string Id, string Name, IPAddress Addr, int Port);

    // Answers LAN broadcasts so other PCs can find this one (first pairing, and after its DHCP address changed).
    // Started before the first-run settings window, so freshly installed PCs can find each other.
    public static void StartResponder(Config cfg) => new Thread(() => Respond(cfg)) { IsBackground = true, Name = "disc" }.Start();

    static void Respond(Config cfg)
    {
        try
        {
            using var u = new UdpClient(new IPEndPoint(IPAddress.Any, cfg.Port));
            while (true)
            {
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] d;
                // ICMP "port unreachable" for an earlier reply (searcher already closed) surfaces here on Windows: keep going
                try { d = u.Receive(ref from); } catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { continue; }
                var parts = Encoding.UTF8.GetString(d).Split('\n');
                if (parts.Length < 2 || parts[0] != Ask || parts[1] == cfg.DeviceId) continue;
                var reply = Encoding.UTF8.GetBytes($"{Answer}\n{cfg.DeviceId}\n{cfg.Port}\n{Environment.MachineName}");
                u.Send(reply, reply.Length, from);
            }
        }
        catch (SocketException) { } // port taken or network gone: discovery is a convenience, connecting by address still works
    }

    public static List<Found> Find(int port, string myId, int waitMs)
    {
        var found = new List<Found>();
        try
        {
            using var u = new UdpClient(0) { EnableBroadcast = true };
            var ask = Encoding.UTF8.GetBytes($"{Ask}\n{myId}");
            foreach (var b in Broadcasts())
                try { u.Send(ask, ask.Length, new IPEndPoint(b, port)); } catch (SocketException) { }
            var end = Environment.TickCount64 + waitMs;
            while (Environment.TickCount64 < end)
            {
                u.Client.ReceiveTimeout = (int)Math.Max(1, end - Environment.TickCount64);
                var from = new IPEndPoint(IPAddress.Any, 0);
                byte[] d;
                try { d = u.Receive(ref from); }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { continue; }
                catch (SocketException) { break; } // timed out
                var p = Encoding.UTF8.GetString(d).Split('\n');
                if (p.Length >= 4 && p[0] == Answer && p[1] != myId && int.TryParse(p[2], out var tp) && !found.Any(f => f.Id == p[1]))
                    found.Add(new Found(p[1], p[3], from.Address, tp));
            }
        }
        catch (SocketException) { }
        return found;
    }

    // 255.255.255.255 plus each interface's directed broadcast (needed on PCs with several adapters).
    static IEnumerable<IPAddress> Broadcasts()
    {
        yield return IPAddress.Broadcast;
        foreach (var ua in Net.Unicast().Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.IPv4Mask != null))
        {
            var ip = ua.Address.GetAddressBytes();
            var mask = ua.IPv4Mask.GetAddressBytes();
            for (int i = 0; i < 4; i++) ip[i] |= (byte)~mask[i];
            yield return new IPAddress(ip);
        }
    }
}

// Keeps a link to every paired PC (full mesh, up to 3 peers): listens, and keeps dialing every peer that is not
// connected (LAN rediscovery first), so links come back by themselves after a network change. PCs paired with a
// peer are introduced to each other through it, so pairing each PC once is enough.
sealed class Net
{
    const int ProtoVersion = 3;
    readonly Config cfg;
    readonly byte[] psk;
    readonly AutoResetEvent kick = new(false);
    readonly ConcurrentDictionary<string, Link> links = new();   // by peer id
    readonly ConcurrentDictionary<string, byte> dialing = new();
    volatile bool paused;

    public Func<(int w, int h)> ScreenSize = () => (0, 0);
    public Action<string> Status = _ => { }, Notify = _ => { };
    public Action<string, byte, byte[]> OnMessage = (_, _, _) => { };  // receive thread: (peer id, type, body)
    public Action<string> Disconnected = _ => { };                     // receive thread, after that peer's link is gone
    public Action Changed = () => { };                                 // peers or layout changed (receive thread)

    public Net(Config cfg)
    {
        this.cfg = cfg;
        psk = Link.DeriveKey(cfg.Key);
    }

    public Link Get(string id) => id != null && links.TryGetValue(id, out var l) ? l : null;
    public bool Connected(string id) => links.ContainsKey(id);
    public int Count => links.Count;
    public void SendAll(byte type, byte[] body) { foreach (var l in links.Values) l.Send(type, body); }

    // Disconnect everything and stay disconnected (no dialing, incoming refused) until set back to false.
    public bool Paused
    {
        get => paused;
        set { paused = value; if (value) foreach (var l in links.Values) l.Close(); else kick.Set(); UpdateStatus(); }
    }

    public void Start()
    {
        new Thread(ListenLoop) { IsBackground = true, Name = "listen" }.Start();
        new Thread(DialLoop) { IsBackground = true, Name = "dial" }.Start();
        NetworkChange.NetworkAddressChanged += (_, _) =>
        {
            // our end of a link vanished (Wi-Fi switched, VPN dropped): don't wait ~20s for keepalive to notice
            var mine = Unicast().Select(a => a.Address).ToList();
            foreach (var l in links.Values) if (!mine.Any(a => a.Equals(l.LocalAddress))) l.Close();
            kick.Set();
        };
        UpdateStatus();
    }

    void UpdateStatus() => Status(paused ? "DeskBridge: 연결 끊김 (메뉴에서 다시 연결)"
        : cfg.Peers.Count == 0 ? $"DeskBridge: 접속 대기 (포트 {cfg.Port})"
        : $"DeskBridge: {links.Count}/{cfg.Peers.Count}대 연결됨");

    public static IEnumerable<UnicastIPAddressInformation> Unicast()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    // IPv4 (LAN, Tailscale 100.x, ...) and global IPv6, which is often reachable from other networks.
    static List<string> MyAddrs() => Unicast().Select(a => a.Address)
        .Where(a => a.AddressFamily == AddressFamily.InterNetwork
            || (a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal && !a.IsIPv6SiteLocal && !IPAddress.IsLoopback(a)))
        .Select(a => a.ToString()).ToList();

    void ListenLoop()
    {
        TcpListener lis;
        try { lis = new TcpListener(IPAddress.IPv6Any, cfg.Port); lis.Server.DualMode = true; }
        catch (SocketException) { lis = new TcpListener(IPAddress.Any, cfg.Port); } // IPv6 disabled
        for (int i = 0; ; i++) // retry: after a settings restart the old process may still hold the port briefly
        {
            try { lis.Start(); break; }
            catch (SocketException) when (i < 10) { Thread.Sleep(500); }
            catch (SocketException e) { Notify($"포트 {cfg.Port}를 열 수 없습니다: {e.Message}"); return; }
        }
        while (true)
        {
            var c = lis.AcceptTcpClient();
            if (paused) { c.Close(); continue; }
            new Thread(() => RunLink(c, true)) { IsBackground = true, Name = "link-in" }.Start();
        }
    }

    void DialLoop()
    {
        while (true)
        {
            if (!paused)
            {
                var missing = cfg.Peers.Where(p => !links.ContainsKey(p.Id) && !dialing.ContainsKey(p.Id)).ToList();
                // LAN first: finds peers even if their DHCP address changed
                var lan = missing.Count > 0 ? Discovery.Find(cfg.Port, cfg.DeviceId, 600) : [];
                foreach (var p in missing)
                    Dial(p.Id, lan.Where(f => f.Id == p.Id).Select(f => new IPEndPoint(f.Addr, f.Port)).Concat(Resolve(p.Addrs)));
                // manual addresses: only while none of the connected peers sits at that address
                var connectedAt = links.Values.Select(l => l.RemoteAddress).ToList();
                foreach (var s in cfg.Peer.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var eps = Resolve([s]).Where(e => !connectedAt.Any(a => a.Equals(e.Address))).ToList();
                    if (eps.Count > 0 && cfg.Peers.Count < Config.MaxPeers) Dial("addr:" + s, eps);
                }
            }
            kick.WaitOne(Random.Shared.Next(2000, 4000)); // jitter so two PCs dialing each other rarely collide
        }
    }

    IEnumerable<IPEndPoint> Resolve(IEnumerable<string> addrs)
    {
        foreach (var s in addrs)
        {
            if (IPAddress.TryParse(s, out var ip)) { yield return new IPEndPoint(ip, cfg.Port); continue; }
            IPAddress[] found = [];
            try { found = Dns.GetHostAddresses(s); } catch (SocketException) { }
            foreach (var a in found) yield return new IPEndPoint(a, cfg.Port);
        }
    }

    void Dial(string key, IEnumerable<IPEndPoint> endpoints)
    {
        var eps = endpoints.DistinctBy(e => e.ToString()).ToList();
        if (eps.Count == 0 || !dialing.TryAdd(key, 0)) return;
        Task.Run(() =>
        {
            try { if (DialAny(eps) is TcpClient c) RunLink(c, false); } // blocks while connected
            finally { dialing.TryRemove(key, out _); }
        });
    }

    // Tries all addresses at once; keeps the first in list order that answered (LAN beats VPN).
    static TcpClient DialAny(List<IPEndPoint> eps)
    {
        var tasks = eps.Select(async ep =>
        {
            var c = new TcpClient(ep.AddressFamily);
            try
            {
                using var cts = new CancellationTokenSource(2500);
                await c.ConnectAsync(ep, cts.Token);
                return c;
            }
            catch (Exception) { c.Dispose(); return null; } // unreachable / timed out
        }).ToList();
        TcpClient win = null;
        foreach (var t in tasks) { var c = t.Result; if (c == null) continue; if (win == null) win = c; else c.Dispose(); }
        return win;
    }

    record Info(int Proto, string Id, string Name, List<string> Addrs, int W, int H, List<Screen> Screens, long Stamp, List<Peer> Peers);

    byte[] InfoBytes()
    {
        var (w, h) = ScreenSize();
        lock (cfg) return JsonSerializer.SerializeToUtf8Bytes(new Info(ProtoVersion, cfg.DeviceId, Environment.MachineName, MyAddrs(),
            w, h, cfg.Screens, cfg.LayoutStamp, cfg.Peers));
    }

    // This PC's resolution changed: tell connected PCs so their layout shows the real size.
    public void AnnounceSize()
    {
        var b = InfoBytes();
        foreach (var l in links.Values) l.Send(Msg.Info, b);
    }

    // A later Info from a connected peer only updates its screen size (layout and pairing were settled on connect).
    void OnResize(string peer, byte[] b)
    {
        var i = JsonSerializer.Deserialize<Info>(b);
        if (i?.Id != peer || i.W <= 0 || i.H <= 0) return;
        lock (cfg)
        {
            cfg.EnsureScreen(peer, i.Name ?? "", i.W, i.H);
            try { cfg.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Log.Write($"{i.Name} resolution now {i.W}x{i.H}");
        Changed();
    }

    void RunLink(TcpClient c, bool isServer)
    {
        Link l;
        try { l = Link.Establish(c, psk, isServer); }
        catch (Exception e) when (e is IOException or SocketException or CryptographicException or InvalidDataException)
        {
            c.Close();
            if (e is CryptographicException) Notify("다른 PC와 비밀번호가 다릅니다.");
            return;
        }
        l.Send(Msg.Info, InfoBytes());
        string peer = null; // known once the peer's Info arrives (always its first message)
        try
        {
            l.RunReceive((t, b) =>
            {
                if (peer != null && t == Msg.Info) { OnResize(peer, b); return; }
                if (peer != null) { OnMessage(peer, t, b); return; }
                if (t != Msg.Info || OnInfo(l, b) is not string id) { l.Close(); return; }
                peer = id;
                UpdateStatus();
                Changed();
            });
        }
        finally
        {
            l.Close();
            if (peer != null && links.TryRemove(new KeyValuePair<string, Link>(peer, l)))
            {
                Disconnected(peer);
                UpdateStatus();
            }
            kick.Set();
        }
    }

    // Registers the link; returns the peer id, or null to drop it.
    string OnInfo(Link l, byte[] b)
    {
        var i = JsonSerializer.Deserialize<Info>(b);
        if (i.Proto != ProtoVersion) { Notify("다른 PC의 DeskBridge 버전이 다릅니다. 모든 PC를 업데이트하세요."); return null; }
        if (string.IsNullOrEmpty(i.Id) || i.Id == cfg.DeviceId) return null;
        // one PC = one id: a copy of DeskBridge with its own old config got another id. Same machine name = same PC.
        // shortcut: two PCs with the same machine name would replace each other; rename one if that ever happens.
        lock (cfg) foreach (var old in cfg.Peers.Where(p => p.Id != i.Id && p.Name == i.Name).ToList()) cfg.RemovePeer(old.Id);
        bool known = cfg.Peers.Any(p => p.Id == i.Id);
        if (!known && cfg.Peers.Count >= Config.MaxPeers) { Notify($"PC는 최대 {Config.MaxPeers + 1}대까지 연결할 수 있습니다."); return null; }
        if (paused || !links.TryAdd(i.Id, l)) return null; // already linked the other way round (or user disconnected)
        lock (cfg)
        {
            cfg.Forgotten = cfg.Forgotten.Where(f => f != i.Id).ToList(); // it connected to us with the password: paired again
            cfg.AddPeer(i.Id, i.Name ?? "", new[] { l.RemoteAddress.ToString() }.Concat(i.Addrs ?? []));
            // introductions: PCs this peer is paired with become our peers too
            foreach (var p in i.Peers ?? [])
                if (p.Id != cfg.DeviceId && p.Name != Environment.MachineName && p.Name != i.Name && !cfg.Forgotten.Contains(p.Id)
                    && !cfg.Peers.Any(q => q.Name == p.Name && q.Id != p.Id) && (cfg.Peers.Any(q => q.Id == p.Id) || cfg.Peers.Count < Config.MaxPeers))
                    cfg.AddPeer(p.Id, p.Name, p.Addrs);
            // the newer layout wins; on a tie (fresh pairing) the PC with the smaller id decides
            if (i.Screens is { Count: > 0 } && (i.Stamp > cfg.LayoutStamp || (i.Stamp == cfg.LayoutStamp && string.CompareOrdinal(cfg.DeviceId, i.Id) > 0)))
                (cfg.Screens, cfg.LayoutStamp) = (i.Screens.Where(s => s.Id == cfg.DeviceId || cfg.Peers.Any(p => p.Id == s.Id)).ToList(), i.Stamp);
            var (w, h) = ScreenSize();
            cfg.EnsureScreen(cfg.DeviceId, Environment.MachineName, w, h);
            foreach (var p in cfg.Peers) cfg.EnsureScreen(p.Id, p.Name, p.Id == i.Id ? i.W : 0, p.Id == i.Id ? i.H : 0);
            try { cfg.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Log.Write($"connected {i.Name} {i.W}x{i.H}; layout: " + string.Join(" ", cfg.Screens.Select(s => $"{s.Name}@{s.X},{s.Y} {s.W}x{s.H}")));
        Notify("연결됨: " + i.Name);
        kick.Set(); // dial newly introduced peers now
        return i.Id;
    }
}
