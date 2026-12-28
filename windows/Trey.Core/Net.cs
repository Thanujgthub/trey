using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace Trey.Core;

/// <summary>Where a connection goes: an address, or a device on the cable.</summary>
internal sealed record Target(IPEndPoint? Ip, string? Serial, int Port)
{
    public static Target Of(IPEndPoint ip) => new(ip, null, ip.Port);
    public static Target Cable(string serial, int port) => new(null, serial, port);
}

internal sealed record Conn(SslStream Stream, CorkedStream Cork, Target Target, string Pin);

internal sealed record Nic(IPAddress Address, IPAddress Mask, bool Wired, IReadOnlyList<IPAddress> Gateways)
{
    static uint Bits(IPAddress a) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(a.GetAddressBytes());
    public bool Holds(IPAddress other) => other.AddressFamily == AddressFamily.InterNetwork && (Bits(other) & Bits(Mask)) == (Bits(Address) & Bits(Mask));
    public IPAddress Broadcast => new([.. Address.GetAddressBytes().Zip(Mask.GetAddressBytes(), (a, m) => (byte)(a | ~m))]);
}

/// <summary>Sockets: pinned TLS, the adb server, the interfaces.</summary>
internal sealed class Net(Identity identity, AdbServer adb, TimeSpan connectTimeout)
{
    public const int FirstPort = 28739, LastPort = 28747;

    /// <param name="pin">Required pin; null only while pairing or looking for a phone to pair.</param>
    public async Task<Conn> ConnectAsync(Target target, string? pin, CancellationToken cancel)
    {
        var socket = target.Serial is null
            ? await TcpAsync(target.Ip!, connectTimeout, cancel)
            : await AdbAsync(target.Serial, target.Port, cancel);
        var cork = new CorkedStream(new NetworkStream(socket, true));
        var tls = new SslStream(cork, false, (_, _, _, _) => true);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "Trey",
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                ClientCertificateContext = SslStreamCertificateContext.Create(identity.Certificate, null, offline: true),
                AllowTlsResume = false,
            }, limit.Token);
            var theirs = Identity.PinOf(tls.RemoteCertificate ?? throw new AuthenticationException("no certificate"));
            if (pin is not null && theirs != pin) throw new AuthenticationException("wrong pin");
            return new Conn(tls, cork, target, theirs);
        }
        catch
        {
            await tls.DisposeAsync();
            throw;
        }
    }

    static async Task<Socket> TcpAsync(IPEndPoint to, TimeSpan timeout, CancellationToken cancel)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(timeout);
            await socket.ConnectAsync(to, limit.Token);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    Task<Socket> AdbServerAsync(CancellationToken cancel) =>
        TcpAsync(new IPEndPoint(IPAddress.Loopback, adb.Port), TimeSpan.FromMilliseconds(200), cancel);

    static async Task AdbRequestAsync(Socket socket, string text, CancellationToken cancel)
    {
        await socket.SendAsync(Encoding.ASCII.GetBytes($"{text.Length:x4}{text}"), cancel);
        if (await AdbReadAsync(socket, 4, cancel) != "OKAY") throw new IOException("adb refused");
    }

    static async Task<string> AdbReadAsync(Socket socket, int count, CancellationToken cancel)
    {
        var buffer = new byte[count];
        await using var stream = new NetworkStream(socket, false);
        await stream.ReadExactlyAsync(buffer, cancel);
        return Encoding.ASCII.GetString(buffer);
    }

    async Task<Socket> AdbAsync(string serial, int port, CancellationToken cancel)
    {
        var socket = await AdbServerAsync(cancel);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(connectTimeout);
            await AdbRequestAsync(socket, "host:transport:" + serial, limit.Token);
            await AdbRequestAsync(socket, "tcp:" + port, limit.Token);
            socket.NoDelay = true;
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Serials of devices on a cable.</summary>
    public async Task<IReadOnlyList<string>> AdbDevicesAsync(CancellationToken cancel) =>
        [.. (await AdbListAsync(cancel)).Where(d => d.State == "device").Select(d => d.Serial)];

    /// <summary>What the adb server has on a cable, in whatever state.</summary>
    public async Task<IReadOnlyList<(string Serial, string State)>> AdbListAsync(CancellationToken cancel)
    {
        if (!adb.Ready()) return [];
        try
        {
            using var socket = await AdbServerAsync(cancel);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(connectTimeout);
            await AdbRequestAsync(socket, "host:devices", limit.Token);
            var length = Convert.ToInt32(await AdbReadAsync(socket, 4, limit.Token), 16);
            var list = await AdbReadAsync(socket, length, limit.Token);
            return [.. list.Split('\n').Select(l => l.Split('\t')).Where(p => p.Length > 1).Select(p => (Serial: p[0], State: p[1].Trim()))
                // adb over Wi-Fi is no cable: "192.168.1.11:5555" or "adb-XXXX._adb-tls-connect._tcp".
                .Where(d => !d.Serial.Contains(':') && !d.Serial.Contains("._adb"))];
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or FormatException && !cancel.IsCancellationRequested)
        {
            return [];
        }
    }

    /// <summary>Runs a command on a device and returns what it said, errors mixed in. It ends when the other side closes.</summary>
    /// <param name="input">Goes to the command first, like the bytes of an app to install.</param>
    public async Task<string> AdbExecAsync(string serial, string command, byte[]? input, TimeSpan timeout, CancellationToken cancel)
    {
        using var socket = await AdbServerAsync(cancel);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        await AdbRequestAsync(socket, "host:transport:" + serial, limit.Token);
        await AdbRequestAsync(socket, "exec:" + command, limit.Token);
        await using var stream = new NetworkStream(socket, false);
        Exception? cut = null;
        try
        {
            if (input is not null) await stream.WriteAsync(input, limit.Token);
        }
        // A phone that refuses may stop listening early: its reason is still to be read.
        catch (IOException e) { cut = e; }
        var output = new MemoryStream();
        var buffer = new byte[16 << 10];
        try
        {
            int read;
            while (output.Length < 1 << 20 && (read = await stream.ReadAsync(buffer, limit.Token)) > 0) output.Write(buffer, 0, read);
        }
        catch (IOException) when (output.Length > 0) { }
        if (cut is not null && output.Length == 0) throw new IOException("cable", cut);
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    public static IReadOnlyList<Nic> Nics()
    {
        var list = new List<Nic>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var properties = nic.GetIPProperties();
                var gateways = properties.GatewayAddresses.Select(g => g.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any)).ToArray();
                var wired = nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet;
                foreach (var u in properties.UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork)
                        list.Add(new Nic(u.Address, u.IPv4Mask, wired, gateways));
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }

    public static Lane LaneOf(Target target, IReadOnlyList<Nic> nics)
    {
        if (target.Serial is not null) return Lane.Cable;
        if (IPAddress.IsLoopback(target.Ip!.Address)) return Lane.Wifi;
        var nic = nics.Where(n => n.Holds(target.Ip.Address)).OrderByDescending(n => n.Wired).FirstOrDefault();
        return nic is null ? Lane.Remote : nic.Wired ? Lane.Wired : Lane.Wifi;
    }
}
