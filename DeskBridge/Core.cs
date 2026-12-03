// Platform-neutral parts shared by the Windows app and the Linux port: config, screen layout, discovery, connection manager.
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

sealed class Config
{
    public string DeviceId { get; set; } = "";
    public int Port { get; set; } = 24850;
    public string Key { get; set; } = "";
    public string Peer { get; set; } = "";              // optional manual address (Tailscale IP, DDNS name, ...)
    public string PeerId { get; set; } = "";            // learned on first connection
    public string PeerName { get; set; } = "";
    public List<string> PeerAddrs { get; set; } = [];   // every address the peer was seen at or reported; tried on reconnect
    public string PeerSide { get; set; } = "right";     // side of THIS screen the peer's screen touches
    public int PeerOffset { get; set; }                 // peer screen start minus ours, in pixels along that side
    public int PeerW { get; set; }
    public int PeerH { get; set; }
    public long LayoutStamp { get; set; }               // newer layout wins when the two PCs disagree

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "deskbridge.json");
    static readonly object gate = new();

    // Missing or unreadable file -> defaults (the settings window then opens because Validate fails).
    public static Config Load()
    {
        Config c;
        try { c = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config(); }
        catch (Exception e) when (e is IOException or JsonException) { c = new Config(); }
        c.PeerAddrs ??= [];
        if (string.IsNullOrEmpty(c.DeviceId))
        {
            c.DeviceId = Guid.NewGuid().ToString("N");
            try { c.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return c;
    }

    public string Validate() =>
        (Key ?? "").Length < 8 ? "비밀번호를 8자 이상으로 정해 주세요 (두 PC가 같아야 합니다)."
        : !Edge.IsSide(PeerSide) ? "상대 PC 위치를 골라 주세요."
        : Port is < 1 or > 65535 ? "포트는 1~65535 사이여야 합니다."
        : null;

    public void Save()
    {
        lock (gate) File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

// Peer screen touches one side of ours. Positions along that side are measured from each screen's own top/left.
static class Edge
{
    public static bool IsSide(string s) => s is "left" or "right" or "top" or "bottom";
    public static bool Vertical(string side) => side is "left" or "right"; // the shared edge is a vertical line
    public static string Opposite(string s) => s switch { "left" => "right", "right" => "left", "top" => "bottom", _ => "top" };

    // Cursor (x, y relative to our screen of size w*h) is on the peer's side inside the shared span -> position along the
    // side in the peer's coordinates; otherwise null. peerLen <= 0 means unknown size: the whole side counts.
    public static int? Cross(string side, int offset, int peerLen, int x, int y, int w, int h)
    {
        bool at = side switch { "right" => x >= w - 1, "left" => x <= 0, "bottom" => y >= h - 1, _ => y <= 0 };
        if (!at) return null;
        int a = (Vertical(side) ? y : x) - offset;
        return peerLen <= 0 || (a >= 0 && a < peerLen) ? a : null;
    }

    public static bool Toward(string side, int dx, int dy) =>
        side switch { "right" => dx > 0, "left" => dx < 0, "bottom" => dy > 0, _ => dy < 0 };

    // Where the cursor appears on our screen when it arrives from the peer on `side` at position a along that side.
    public static (int x, int y) Entry(string side, int a, int w, int h)
    {
        int v = Math.Clamp(a, 0, (Vertical(side) ? h : w) - 1);
        return side switch { "right" => (w - 3, v), "left" => (2, v), "bottom" => (v, h - 3), _ => (v, 2) };
    }
}

static class Discovery
{
    const string Ask = "DESKBRIDGE?", Answer = "DESKBRIDGE!";
    public record Found(string Id, string Name, IPAddress Addr, int Port);

    // Answers LAN broadcasts so the peer can find this PC (first pairing, and after its DHCP address changed).
    // Started before the first-run settings window, so two freshly installed PCs can find each other.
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

// Keeps one link to the paired PC alive: listens, and while disconnected keeps dialing every known address
// (LAN rediscovery first), so it reconnects by itself after a network change.
sealed class Net
{
    const int ProtoVersion = 2;
    readonly Config cfg;
    readonly byte[] psk;
    readonly AutoResetEvent kick = new(false);
    readonly object linkGate = new();
    volatile Link link;
    volatile bool paused;

    // Disconnect and stay disconnected (no dialing, incoming refused) until set back to false.
    public bool Paused
    {
        get => paused;
        set { paused = value; if (value) link?.Close(); else kick.Set(); }
    }

    public Func<(int w, int h)> ScreenSize = () => (0, 0);
    public Action<string> Status = _ => { }, Notify = _ => { };
    public Action<byte, byte[]> OnMessage = (_, _) => { };  // receive thread
    public Action Disconnected = () => { };                 // receive thread, after the link is gone
    public Action LayoutChanged = () => { };                // receive thread

    public Net(Config cfg)
    {
        this.cfg = cfg;
        psk = Link.DeriveKey(cfg.Key);
    }

    public Link Link => link;

    public void Start()
    {
        new Thread(ListenLoop) { IsBackground = true, Name = "listen" }.Start();
        new Thread(DialLoop) { IsBackground = true, Name = "dial" }.Start();
        NetworkChange.NetworkAddressChanged += (_, _) =>
        {
            // our end of the link vanished (Wi-Fi switched, VPN dropped): don't wait ~20s for keepalive to notice
            var l = link;
            if (l != null && !Unicast().Any(a => a.Address.Equals(l.LocalAddress))) l.Close();
            kick.Set();
        };
    }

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
            if (link != null || paused) { c.Close(); continue; }
            new Thread(() => RunLink(c, true)) { IsBackground = true, Name = "link-in" }.Start();
        }
    }

    void DialLoop()
    {
        while (true)
        {
            if (paused) Status("DeskBridge: 연결 끊김 (메뉴에서 다시 연결)");
            else if (link == null && (cfg.PeerId != "" || cfg.PeerAddrs.Count > 0 || cfg.Peer != ""))
            {
                Status("DeskBridge: " + (cfg.PeerName != "" ? cfg.PeerName : "상대 PC") + " 찾는 중");
                var c = DialAny(Candidates());
                if (c != null && link == null) RunLink(c, false); // blocks while connected
                else c?.Close();
            }
            else if (link == null) Status($"DeskBridge: 접속 대기 (포트 {cfg.Port})");
            kick.WaitOne(Random.Shared.Next(2000, 4000)); // jitter so two PCs dialing each other rarely collide
        }
    }

    List<IPEndPoint> Candidates()
    {
        var eps = new List<IPEndPoint>();
        if (cfg.PeerId != "") // LAN first: finds the peer even if its DHCP address changed
            eps.AddRange(Discovery.Find(cfg.Port, cfg.DeviceId, 600).Where(f => f.Id == cfg.PeerId).Select(f => new IPEndPoint(f.Addr, f.Port)));
        foreach (var s in cfg.PeerAddrs.Append(cfg.Peer).Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            if (IPAddress.TryParse(s, out var ip)) eps.Add(new IPEndPoint(ip, cfg.Port));
            else try { eps.AddRange(Dns.GetHostAddresses(s.Trim()).Select(a => new IPEndPoint(a, cfg.Port))); } catch (SocketException) { }
        }
        return eps.DistinctBy(e => e.ToString()).ToList();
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

    void RunLink(TcpClient c, bool isServer)
    {
        Link l;
        var remote = (c.Client.RemoteEndPoint as IPEndPoint)?.Address;
        if (remote?.IsIPv4MappedToIPv6 == true) remote = remote.MapToIPv4();
        try { l = Link.Establish(c, psk, isServer); }
        catch (Exception e) when (e is IOException or SocketException or CryptographicException or InvalidDataException)
        {
            c.Close();
            if (e is CryptographicException) Notify("상대 PC의 비밀번호가 다릅니다.");
            return;
        }
        lock (linkGate)
        {
            if (link != null || paused) { l.Close(); return; } // the other direction won the race, or user disconnected
            link = l;
        }
        var (w, h) = ScreenSize();
        l.Send(Msg.Info, JsonSerializer.SerializeToUtf8Bytes(new Info(ProtoVersion, cfg.DeviceId, Environment.MachineName, MyAddrs(),
            w, h, cfg.PeerSide, cfg.PeerOffset, cfg.LayoutStamp)));
        Status("DeskBridge: 연결됨 " + remote);
        try { l.RunReceive((t, b) => { if (t == Msg.Info) OnInfo(b, remote); else OnMessage(t, b); }); }
        finally
        {
            lock (linkGate) if (link == l) link = null;
            l.Close();
            Disconnected();
            kick.Set();
        }
    }

    record Info(int Proto, string Id, string Name, List<string> Addrs, int W, int H, string Side, int Offset, long Stamp);

    void OnInfo(byte[] b, IPAddress remote)
    {
        var i = JsonSerializer.Deserialize<Info>(b);
        if (i.Proto != ProtoVersion) { Notify("상대 PC의 DeskBridge 버전이 다릅니다. 두 PC 모두 업데이트하세요."); link?.Close(); return; }
        cfg.PeerId = i.Id ?? "";
        cfg.PeerName = i.Name ?? "";
        cfg.PeerW = i.W;
        cfg.PeerH = i.H;
        var addrs = new List<string>();
        if (remote != null) addrs.Add(remote.ToString());
        addrs.AddRange(i.Addrs ?? []);
        addrs.AddRange(cfg.PeerAddrs);
        cfg.PeerAddrs = addrs.Where(a => IPAddress.TryParse(a, out _)).Distinct().Take(16).ToList();
        // the newer layout wins; on a tie (fresh pairing) the PC with the smaller id decides
        if (Edge.IsSide(i.Side) && (i.Stamp > cfg.LayoutStamp || (i.Stamp == cfg.LayoutStamp && string.CompareOrdinal(cfg.DeviceId, i.Id) > 0)))
            (cfg.PeerSide, cfg.PeerOffset, cfg.LayoutStamp) = (Edge.Opposite(i.Side), -i.Offset, i.Stamp);
        try { cfg.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Notify("연결됨: " + cfg.PeerName);
        LayoutChanged();
    }
}
