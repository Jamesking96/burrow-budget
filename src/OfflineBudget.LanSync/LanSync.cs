using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace OfflineBudget.LanSync;

public sealed class LanSyncException : Exception
{
    public LanSyncException(string message) : base(message) { }
}

/// <summary>
/// Direct device-to-device sync over your home Wi-Fi. No servers, no internet.
///
/// One device "hosts" (shows its address and a 6-digit code); the other "joins" by typing them in.
///   1. Joiner connects (private addresses only) and the host sends a random session nonce.
///   2. Both derive a session key from the code: PBKDF2-SHA256(code, nonce, 200,000).
///   3. Joiner sends its budget file, host sends back the merged file. Each message is AES-GCM
///      encrypted with the session key, so a wrong code, or anyone else on the network, gets nothing.
///      (The budget file inside is itself still encrypted with your budget password.)
/// </summary>
public static class LanSyncChannel
{
    public const int Port = 47391;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("OBSYNC1");
    private const int NonceLen = 16, GcmNonce = 12, GcmTag = 16;
    private const int MaxPayload = 200 * 1024 * 1024;
    private const byte TypeData = 1, TypeError = 2;

    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    /// <summary>True for home-network addresses: 10/8, 172.16/12, 192.168/16, 169.254/16 (and loopback for testing).</summary>
    public static bool IsPrivate(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        if (a.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>This device's home-network IPv4 addresses (what the other device should type in).</summary>
    public static List<IPAddress> LocalAddresses()
    {
        var found = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(ua.Address) && !IPAddress.IsLoopback(ua.Address))
                        found.Add(ua.Address);
            }
        }
        catch { /* not available on some Android versions; fall back below */ }

        if (found.Count == 0)
        {
            // Ask the OS which local address it would use to reach typical home routers. A UDP "connect"
            // sends no packets; it only picks a route.
            foreach (var probe in new[] { "192.168.1.1", "192.168.0.1", "10.0.0.1", "172.16.0.1" })
            {
                try
                {
                    using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    s.Connect(IPAddress.Parse(probe), 9);
                    if (s.LocalEndPoint is IPEndPoint ep && IsPrivate(ep.Address) && !IPAddress.IsLoopback(ep.Address) && !found.Contains(ep.Address))
                        found.Add(ep.Address);
                }
                catch { }
            }
        }
        return found.Distinct().ToList();
    }

    /// <summary>
    /// Waits for ONE device to join, receives its budget file, lets <paramref name="merge"/> combine it
    /// with ours and return our merged file, and sends that back. Returns when done.
    /// </summary>
    public static async Task HostOnceAsync(string code, Func<byte[], Task<byte[]>> merge, CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Any, Port);
        listener.Start();
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(ct);
                if (client.Client.RemoteEndPoint is not IPEndPoint remote || !IsPrivate(remote.Address))
                    continue; // only devices on the home network

                client.ReceiveTimeout = client.SendTimeout = 60_000;
                var stream = client.GetStream();
                var nonce = RandomNumberGenerator.GetBytes(NonceLen);
                await stream.WriteAsync(Magic, ct);
                await stream.WriteAsync(nonce, ct);
                var key = DeriveKey(code, nonce);

                (byte type, byte[] payload) msg;
                try { msg = await ReadFrame(stream, key, nonce, 'J', ct); }
                catch (AuthenticationTagMismatchException) { continue; } // wrong code: ignore and keep waiting

                byte[] reply;
                byte replyType = TypeData;
                try { reply = await merge(msg.payload); }
                catch (Exception ex)
                {
                    reply = Encoding.UTF8.GetBytes(ex.Message);
                    replyType = TypeError;
                }
                await WriteFrame(stream, key, nonce, 'H', replyType, reply, ct);
                if (replyType == TypeError) throw new LanSyncException(Encoding.UTF8.GetString(reply));
                return;
            }
        }
        finally { listener.Stop(); }
    }

    /// <summary>Connects to a hosting device, sends our budget file and returns the host's merged file.</summary>
    public static async Task<byte[]> JoinAsync(IPAddress host, string code, byte[] myFile, CancellationToken ct)
    {
        if (!IsPrivate(host)) throw new LanSyncException("For your privacy, Wi-Fi sync only connects to devices on your home network (addresses starting 192.168., 10. or 172.16–31.).");
        using var client = new TcpClient(AddressFamily.InterNetwork) { ReceiveTimeout = 60_000, SendTimeout = 60_000 };
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connectCts.CancelAfter(TimeSpan.FromSeconds(10));
            try { await client.ConnectAsync(host, Port, connectCts.Token); }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                throw new LanSyncException("Couldn't reach the other device. Check it shows \"Waiting for the other device…\", that both are on the same Wi-Fi, and the address is right.");
            }
        }
        var stream = client.GetStream();
        var magic = await ReadExact(stream, Magic.Length, ct);
        if (!magic.AsSpan().SequenceEqual(Magic)) throw new LanSyncException("That device isn't running Burrow sync.");
        var nonce = await ReadExact(stream, NonceLen, ct);
        var key = DeriveKey(code, nonce);

        await WriteFrame(stream, key, nonce, 'J', TypeData, myFile, ct);
        (byte type, byte[] payload) reply;
        try { reply = await ReadFrame(stream, key, nonce, 'H', ct); }
        catch (EndOfStreamException) { throw new LanSyncException("The other device didn't accept the code. Check the 6-digit code and try again."); }
        if (reply.type == TypeError) throw new LanSyncException(Encoding.UTF8.GetString(reply.payload));
        return reply.payload;
    }

    // ------------------------------------------------------------------ framing

    private static byte[] DeriveKey(string code, byte[] nonce) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(code.Trim()), nonce, 200_000, HashAlgorithmName.SHA256, 32);

    private static byte[] Aad(byte[] sessionNonce, char direction, byte type)
    {
        var aad = new byte[sessionNonce.Length + 2];
        sessionNonce.CopyTo(aad, 0);
        aad[^2] = (byte)direction;
        aad[^1] = type;
        return aad;
    }

    private static async Task WriteFrame(NetworkStream s, byte[] key, byte[] sessionNonce, char direction, byte type, byte[] payload, CancellationToken ct)
    {
        var iv = RandomNumberGenerator.GetBytes(GcmNonce);
        var tag = new byte[GcmTag];
        var cipher = new byte[payload.Length];
        using (var aes = new AesGcm(key, GcmTag)) aes.Encrypt(iv, payload, cipher, tag, Aad(sessionNonce, direction, type));
        var header = new byte[5];
        header[0] = type;
        BitConverter.GetBytes(payload.Length).CopyTo(header, 1);
        await s.WriteAsync(header, ct);
        await s.WriteAsync(iv, ct);
        await s.WriteAsync(tag, ct);
        await s.WriteAsync(cipher, ct);
        await s.FlushAsync(ct);
    }

    private static async Task<(byte, byte[])> ReadFrame(NetworkStream s, byte[] key, byte[] sessionNonce, char direction, CancellationToken ct)
    {
        var header = await ReadExact(s, 5, ct);
        byte type = header[0];
        int len = BitConverter.ToInt32(header, 1);
        if (len < 0 || len > MaxPayload || (type != TypeData && type != TypeError)) throw new LanSyncException("Unexpected data from the other device.");
        var iv = await ReadExact(s, GcmNonce, ct);
        var tag = await ReadExact(s, GcmTag, ct);
        var cipher = await ReadExact(s, len, ct);
        var plain = new byte[len];
        using (var aes = new AesGcm(key, GcmTag)) aes.Decrypt(iv, cipher, tag, plain, Aad(sessionNonce, direction, type));
        return (type, plain);
    }

    private static async Task<byte[]> ReadExact(NetworkStream s, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = await s.ReadAsync(buf.AsMemory(read, count - read), ct);
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        return buf;
    }
}
