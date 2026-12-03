using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

static class Msg
{
    public const byte Hello = 0, Enter = 1, Move = 2, Button = 3, Wheel = 4, Key = 5, Return = 6,
        ClipText = 7, ClipImage = 8, Leave = 9, DropRequest = 10, FileStart = 11, FileChunk = 12, FilesEnd = 13, Info = 14;
}

// Encrypted, authenticated message link over TCP. Frame: [len:4][nonce:12][tag:16][AES-GCM(seq:8, type:1, body)].
sealed class Link
{
    public const int MaxBody = 32 << 20;
    const int Overhead = 12 + 16 + 9;

    readonly TcpClient tcp;
    readonly NetworkStream ns;
    readonly AesGcm tx, rx;
    ulong txSeq, rxSeq;
    // hi = input/clipboard, lo = file chunks (bounded so big files are streamed, not buffered)
    readonly BlockingCollection<(byte, byte[])> hi = new(), lo = new(8);
    int closed;
    public readonly IPAddress LocalAddress;
    public readonly IPAddress RemoteAddress;

    Link(TcpClient tcp, byte[] txKey, byte[] rxKey)
    {
        this.tcp = tcp;
        var a = ((IPEndPoint)tcp.Client.LocalEndPoint).Address;
        LocalAddress = a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
        var r = ((IPEndPoint)tcp.Client.RemoteEndPoint).Address;
        RemoteAddress = r.IsIPv4MappedToIPv6 ? r.MapToIPv4() : r;
        ns = tcp.GetStream();
        tx = new AesGcm(txKey, 16);
        rx = new AesGcm(rxKey, 16);
    }

    public static byte[] DeriveKey(string pass) =>
        Rfc2898DeriveBytes.Pbkdf2(pass, Encoding.UTF8.GetBytes("DeskBridge-v1"), 200_000, HashAlgorithmName.SHA256, 32);

    // Fresh random nonces from both sides -> per-session, per-direction keys, so recorded traffic can't be replayed.
    public static Link Establish(TcpClient tcp, byte[] psk, bool isServer)
    {
        tcp.NoDelay = true;
        var s = tcp.Client;
        s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 10);
        s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 3);
        s.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        var ns = tcp.GetStream();
        ns.ReadTimeout = 10000;
        var mine = RandomNumberGenerator.GetBytes(16);
        ns.Write(mine);
        var theirs = new byte[16];
        ns.ReadExactly(theirs);
        byte[] salt = isServer ? [.. mine, .. theirs] : [.. theirs, .. mine];
        byte[] K(string info) => HKDF.DeriveKey(HashAlgorithmName.SHA256, psk, 32, salt, Encoding.ASCII.GetBytes(info));
        var l = new Link(tcp, K(isServer ? "s2c" : "c2s"), K(isServer ? "c2s" : "s2c"));
        l.Write(Msg.Hello, []);
        if (l.Read().type != Msg.Hello) throw new InvalidDataException("bad hello"); // wrong key throws here
        ns.ReadTimeout = Timeout.Infinite;
        new Thread(l.SendLoop) { IsBackground = true, Name = "send" }.Start();
        return l;
    }

    void Write(byte type, byte[] body)
    {
        var plain = new byte[9 + body.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(plain, txSeq++);
        plain[8] = type;
        body.CopyTo(plain, 9);
        var frame = new byte[4 + 28 + plain.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, 28 + plain.Length);
        var nonce = frame.AsSpan(4, 12);
        RandomNumberGenerator.Fill(nonce);
        tx.Encrypt(nonce, plain, frame.AsSpan(32), frame.AsSpan(16, 16));
        ns.Write(frame);
    }

    (byte type, byte[] body) Read()
    {
        var hdr = new byte[4];
        ns.ReadExactly(hdr);
        int len = BinaryPrimitives.ReadInt32LittleEndian(hdr);
        if (len < Overhead || len > Overhead + MaxBody) throw new InvalidDataException("bad frame length");
        var buf = new byte[len];
        ns.ReadExactly(buf);
        var plain = new byte[len - 28];
        rx.Decrypt(buf.AsSpan(0, 12), buf.AsSpan(28), buf.AsSpan(12, 16), plain);
        if (BinaryPrimitives.ReadUInt64LittleEndian(plain) != rxSeq++) throw new InvalidDataException("bad sequence");
        return (plain[8], plain[9..]);
    }

    public bool Send(byte type, byte[] body)
    {
        if (body.Length > MaxBody) return false;
        try { hi.Add((type, body)); return true; } catch (InvalidOperationException) { return false; }
    }

    // Blocks while the bulk queue is full; throws InvalidOperationException once the link is closed.
    public void SendBulk(byte type, byte[] body) => lo.Add((type, body));

    void SendLoop()
    {
        try
        {
            while (true)
            {
                BlockingCollection<(byte, byte[])>.TakeFromAny([hi, lo], out var m);
                Write(m.Item1, m.Item2);
            }
        }
        catch (Exception) { } // closed collections or socket error: either way the link is done
        Close();
    }

    public void RunReceive(Action<byte, byte[]> onMsg)
    {
        try
        {
            while (true) { var (t, b) = Read(); onMsg(t, b); }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or CryptographicException or ObjectDisposedException) { }
        Close();
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref closed, 1) == 1) return;
        hi.CompleteAdding();
        lo.CompleteAdding();
        tcp.Close();
    }
}
