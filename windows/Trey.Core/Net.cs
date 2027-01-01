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

internal sealed record Conn(SslStream Stream, CorkedStream Cork, Target Target, string Pin, Socket Socket, IPAddress? LocalAddress);

internal sealed record Nic(IPAddress Address, IPAddress Mask, bool Wired, IReadOnlyList<IPAddress> Gateways, bool Physical = false)
{
    internal static uint Bits(IPAddress a) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(a.GetAddressBytes());
    public bool Holds(IPAddress other) => Bits(Mask) != 0 && other.AddressFamily == AddressFamily.InterNetwork && (Bits(other) & Bits(Mask)) == (Bits(Address) & Bits(Mask));
    public IEnumerable<IPAddress> Neighbors()
    {
        var mask = Bits(Mask) | 0xFFFF_FC00u; // At most the local /22.
        var mine = Bits(Address);
        for (var ip = (mine & mask) + 1L; ip < (mine | ~mask); ip++)
            if (ip != mine) yield return new IPAddress(IPAddress.HostToNetworkOrder((int)ip) & uint.MaxValue);
    }

    /// <summary>Its subnet may be asked address by address. Windows' own mobile hotspot has no gateway: there the laptop is the gateway.</summary>
    public bool Searchable => Gateways.Count > 0 || Physical && !Wired && (Bits(Address) & 0xFFFF_0000) != 0xA9FE_0000;

    public IPAddress Broadcast => new([.. Address.GetAddressBytes().Zip(Mask.GetAddressBytes(), (a, m) => (byte)(a | ~m))]);
}

/// <summary>Sockets: pinned TLS, the adb server, the interfaces.</summary>
internal sealed class Net(Identity identity, AdbServer adb, TimeSpan connectTimeout, bool emulators = false)
{
    public const int FirstPort = 28739, LastPort = 28747;

    /// <param name="pin">Required pin; null only while pairing or looking for a phone to pair.</param>
    public async Task<Conn> ConnectAsync(Target target, string? pin, CancellationToken cancel, bool probe = false)
    {
        var socket = target.Serial is null
            ? await TcpAsync(target.Ip!, connectTimeout, cancel)
            : await AdbAsync(target.Serial, target.Port, cancel);
        var cork = new CorkedStream(new NetworkStream(socket, true));
        var tls = new SslStream(cork, false, (_, _, _, _) => true);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(TimeSpan.FromSeconds(probe ? 2.5 : 5));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "Trey",
                EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                ClientCertificateContext = SslStreamCertificateContext.Create(identity.Certificate, null, offline: true),
                AllowTlsResume = false,
            }, limit.Token);
            var theirs = Identity.PinOf(tls.RemoteCertificate ?? throw new AuthenticationException("no certificate"));
            if (pin is not null && theirs != pin) throw new AuthenticationException("wrong pin");
            return new Conn(tls, cork, target, theirs, socket, (socket.LocalEndPoint as IPEndPoint)?.Address);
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
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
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

    internal static async Task AdbSendAllAsync(Socket socket, ReadOnlyMemory<byte> data, CancellationToken cancel)
    {
        var sent = 0;
        while (sent < data.Length)
        {
            var wrote = await socket.SendAsync(data[sent..], SocketFlags.None, cancel);
            if (wrote == 0) throw new IOException("adb closed");
            sent += wrote;
        }
    }

    internal static async Task AdbRequestAsync(Socket socket, string text, CancellationToken cancel)
    {
        var body = Encoding.UTF8.GetBytes(text);
        if (body.Length > 0xFFFF) throw new IOException("adb request too long");
        var frame = new byte[4 + body.Length];
        Encoding.ASCII.GetBytes($"{body.Length:x4}", frame);
        body.CopyTo(frame.AsSpan(4));
        await AdbSendAllAsync(socket, frame, cancel);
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

    /// <summary>True for adb-over-Wi-Fi serials such as "192.168.1.11:5555", "[fe80::1]:5555", or "adb-XXXX._adb-tls-connect._tcp".</summary>
    public static bool IsWirelessAdbSerial(string serial) =>
        serial.Contains(':') || serial.Contains("._adb", StringComparison.OrdinalIgnoreCase);

    internal static IReadOnlyList<(string Serial, string State)> ParseAdbDevices(string list) =>
        [.. list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('\t', 2))
            .Where(p => p.Length == 2 && p[0].Trim().Length > 0 && p[1].Trim().Length > 0)
            .Select(p => (Serial: p[0].Trim(), State: p[1].Trim()))];

    public int AdbPort => adb.Port;
    public string? AdbExe => adb.FindExe();
    public Task<bool> EnsureAdbReadyAsync(CancellationToken cancel) => adb.EnsureReadyAsync(cancel);

    /// <summary>Serials of devices on a USB cable.</summary>
    public async Task<IReadOnlyList<string>> AdbDevicesAsync(CancellationToken cancel) =>
        [.. (await AdbListAsync(cancel)).Where(d => d.State == "device" && (emulators || !d.Serial.StartsWith("emulator-", StringComparison.Ordinal))).Select(d => d.Serial)];

    public Task<bool> AdbMissingAsync(CancellationToken cancel) => adb.MissingAsync(cancel);

    /// <summary>What the adb server has on a USB cable, in whatever state.</summary>
    public async Task<IReadOnlyList<(string Serial, string State)>> AdbListAsync(CancellationToken cancel) =>
        [.. (await AdbAllListAsync(cancel)).Where(d => !IsWirelessAdbSerial(d.Serial))];

    /// <summary>Everything the adb server reports (both USB and wireless transports), in whatever state.</summary>
    public async Task<IReadOnlyList<(string Serial, string State)>> AdbAllListAsync(CancellationToken cancel)
    {
        if (!await adb.ReadyAsync(cancel)) return [];
        try
        {
            using var socket = await AdbServerAsync(cancel);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(connectTimeout);
            await AdbRequestAsync(socket, "host:devices", limit.Token);
            var length = Convert.ToInt32(await AdbReadAsync(socket, 4, limit.Token), 16);
            var list = await AdbReadAsync(socket, length, limit.Token);
            return ParseAdbDevices(list);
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
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp or (NetworkInterfaceType)53) continue;
                var properties = nic.GetIPProperties();
                var gateways = properties.GatewayAddresses.Select(g => g.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any)).ToArray();
                var wired = nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet;
                var physical = IsPhysical(nic.NetworkInterfaceType, nic.Description);
                foreach (var u in properties.UnicastAddresses)
                    if (u.Address.AddressFamily == AddressFamily.InterNetwork && !u.IPv4Mask.Equals(IPAddress.Any))
                        list.Add(new Nic(u.Address, u.IPv4Mask, wired, gateways, physical));
            }
        }
        catch (NetworkInformationException) { }
        return list;
    }

    /// <summary>A virtual Wi-Fi adapter is the laptop's hotspot, on the same radio. A virtual Ethernet one leads to a virtual machine or a VPN.</summary>
    internal static bool IsPhysical(NetworkInterfaceType type, string description) => type == NetworkInterfaceType.Wireless80211
        || type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
            && !description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
            && !description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether this laptop still has the address, on whatever interface: a link may run over a tunnel, which <see cref="Nics"/> leaves out.</summary>
    public static bool IsMine(IPAddress address)
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown)
                .Any(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(address)));
        }
        // Not known is no reason to drop a link. The ping finds out.
        catch (NetworkInformationException) { return true; }
    }

    public static Lane LaneOf(Target target, IReadOnlyList<Nic> nics)
    {
        if (target.Serial is not null) return Lane.Cable;
        if (IPAddress.IsLoopback(target.Ip!.Address)) return Lane.Wifi;
        var cgnat = (Nic.Bits(target.Ip.Address) & 0xFFC0_0000) == 0x6440_0000;
        var nic = nics.Where(n => (!cgnat || n.Physical) && n.Holds(target.Ip.Address)).OrderByDescending(n => n.Wired).FirstOrDefault();
        return nic is null ? Lane.Remote : nic.Wired ? Lane.Wired : Lane.Wifi;
    }
}
