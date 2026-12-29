using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Trey.Core.Tests;

/// <summary>The phone's side of sections 6, 7 and 8, in process.</summary>
internal sealed class TestPhone : IDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _write = new(1, 1);
    readonly ConcurrentDictionary<TcpClient, bool> _clients = [];
    SslStream? _link;

    public TestPhone(string folder)
    {
        Directory.CreateDirectory(folder);
        Folder = folder;
        Identity = Identity.LoadOrCreate(folder);
        _listener.Start();
        _ = AcceptAsync();
        _ = UdpAsync();
    }

    public string Folder { get; }
    public Identity Identity { get; }
    public IPEndPoint EndPoint => (IPEndPoint)_listener.LocalEndpoint;
    public IPEndPoint UdpEndPoint => (IPEndPoint)_udp.Client.LocalEndPoint!;

    public string? PairedPin;
    public bool PairingOpen, SayYes = true, Photos = true, AnswerPhotos = true;
    public string? Code;
    public string App = "1.0.0";
    /// <summary>Sent only when set, as a phone before 1.2.0 sends none.</summary>
    public JsonArray? Lacks, Features;
    public JsonObject? LinkOpen;
    public volatile bool Mute;
    /// <summary>Nobody answers, or hangs up at once.</summary>
    public volatile bool Away, HangUp;
    public int WelcomeDelay, PutBytesPerSecond;
    /// <summary>How long it takes to hash what it holds already.</summary>
    public int PrefixDelay;
    /// <summary>Downloads wait for it.</summary>
    public volatile TaskCompletionSource? HoldGets;
    /// <summary>Called while a file comes in.</summary>
    public Action<string, long>? PutAt;
    public long CutPutAfter = -1, CutGetAfter = -1;
    public int Links, Pipes, Gets, Questions;
    /// <summary>How many times it does something wrong, of what only transfer-sha256 notices.</summary>
    public int CorruptGets, AbortGets, CorruptPuts, WrongPrefixes;
    /// <summary>What was asked on pipes, and what the laptop said after the bytes.</summary>
    public readonly ConcurrentQueue<JsonObject> Requests = [], Dones = [];
    public readonly List<long> PutOffsets = [], GetOffsets = [];
    public readonly ConcurrentQueue<string> ClientPins = [];
    public readonly ConcurrentQueue<JsonObject> Messages = [];
    public readonly ConcurrentDictionary<string, MemoryStream> Received = [];
    public readonly ConcurrentDictionary<string, JsonObject> Saved = [];
    public readonly ConcurrentDictionary<string, byte[]> Files = [];
    public readonly ConcurrentDictionary<string, JsonObject> Offers = [];
    /// <summary>Newest first.</summary>
    public readonly List<JsonObject> Roll = [];

    bool Checks(JsonObject request) => request.Str("hash") == "sha256" && Features?.Any(f => f!.ToString() == "transfer-sha256") == true;
    static bool Once(ref int times) => Volatile.Read(ref times) > 0 && Interlocked.Decrement(ref times) >= 0;
    public static string Sha(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public bool Linked => _link is not null;
    public IEnumerable<JsonObject> Of(string type) => Messages.Where(m => m.Str("t") == type);

    public byte[] Put(string name) => Received[Saved.Single(s => s.Value.Str("name") == name).Key].ToArray();

    public void Offer(string id, string name, byte[] data, string mime = "application/octet-stream", long mtime = 1_700_000_000_000, byte[]? thumb = null,
        (string Id, int N, int Of)? batch = null)
    {
        Files[id] = data;
        var offer = new JsonObject { ["t"] = "offer", ["id"] = id, ["name"] = name, ["mime"] = mime, ["size"] = data.Length, ["mtime"] = mtime };
        if (thumb is not null) offer["thumb"] = Convert.ToBase64String(thumb);
        if (batch is { } b) offer["batch"] = new JsonObject { ["id"] = b.Id, ["n"] = b.N, ["of"] = b.Of };
        Offers[id] = offer;
        _ = SendAsync(offer);
    }

    public JsonObject AddShot(string id, long taken, byte[] data)
    {
        Files[id] = data;
        var shot = new JsonObject
        {
            ["id"] = id, ["name"] = id + ".jpg", ["mime"] = "image/jpeg", ["size"] = data.Length, ["taken"] = taken,
            ["w"] = 4000, ["h"] = 3000, ["ms"] = 0, ["thumb"] = Convert.ToBase64String([1, 2, 3]),
        };
        Roll.Add(shot);
        return shot;
    }

    public async Task SendAsync(JsonObject message)
    {
        if (_link is not { } link) return;
        var copy = message.DeepClone().AsObject();
        await _write.WaitAsync();
        try { await Wire.WriteAsync(link, copy, _stop.Token); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { }
        finally { _write.Release(); }
    }

    /// <summary>One frame, a part every 50 ms.</summary>
    public async Task SendSlowAsync(JsonObject message, int parts)
    {
        var (link, frame) = (_link!, Wire.Encode(message));
        await _write.WaitAsync();
        foreach (var part in frame.Chunk(frame.Length / parts + 1))
        {
            await link.WriteAsync(part, _stop.Token);
            await Task.Delay(50, _stop.Token);
        }
        _write.Release();
    }

    public void DropAll()
    {
        foreach (var client in _clients.Keys) client.Dispose();
    }

    async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                if (Away) { client.Dispose(); continue; }
                client.NoDelay = true;
                _clients[client] = true;
                _ = ServeAsync(client);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException) { }
    }

    async Task ServeAsync(TcpClient client)
    {
        var cork = new CorkedStream(client.GetStream());
        var ssl = new SslStream(cork, false, (_, _, _, _) => true);
        try
        {
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = SslStreamCertificateContext.Create(Identity.Certificate, null, offline: true),
                ClientCertificateRequired = true,
            }, _stop.Token);
            var pin = Identity.PinOf(ssl.RemoteCertificate!);
            ClientPins.Enqueue(pin);
            var open = await Wire.ReadAsync(ssl, _stop.Token);
            var purpose = open.Str("as");
            if (purpose == "pair") await PairAsync(ssl, pin, open);
            else if (pin != PairedPin) await Wire.WriteAsync(ssl, new JsonObject { ["t"] = "refuse", ["why"] = "unpaired" }, _stop.Token);
            else if (purpose == "link") { LinkOpen = open; await LinkAsync(ssl); }
            else await PipeAsync(ssl, cork);
            // Let the other side read the last frame before the socket goes away.
            await ssl.ShutdownAsync();
            await Task.Delay(200, _stop.Token);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException or InvalidDataException
            or System.Security.Authentication.AuthenticationException or InvalidOperationException) { }
        finally
        {
            if (_link == ssl) _link = null;
            await ssl.DisposeAsync();
            _clients.TryRemove(client, out _);
            client.Dispose();
        }
    }

    public JsonObject Status(string type)
    {
        var status = new JsonObject
        {
            ["t"] = type, ["v"] = 1, ["name"] = "Test phone", ["app"] = App, ["battery"] = 82, ["charging"] = false,
            ["photos"] = Photos, ["port"] = EndPoint.Port, ["addrs"] = new JsonArray(),
        };
        if (Features is not null) status["features"] = Features.DeepClone();
        if (Lacks is not null) status["lacks"] = Lacks.DeepClone();
        return status;
    }

    /// <summary>A picture that was copied on the phone.</summary>
    public Task CopyAsync(string id, byte[] data, string mime = "image/png")
    {
        Files[id] = data;
        var offer = new JsonObject
        {
            ["t"] = "offer", ["id"] = id, ["name"] = "copy.png", ["mime"] = mime, ["size"] = data.Length, ["mtime"] = 1_700_000_000_000,
            ["thumb"] = Convert.ToBase64String([4, 5]), ["how"] = "copy",
        };
        return SendAsync(offer);
    }

    async Task LinkAsync(SslStream ssl)
    {
        if (WelcomeDelay > 0) await Task.Delay(WelcomeDelay, _stop.Token);
        await Wire.WriteAsync(ssl, Status("welcome"), _stop.Token);
        Interlocked.Increment(ref Links);
        if (HangUp) return;
        _link = ssl;
        foreach (var offer in Offers.Values) await SendAsync(offer);
        while (true)
        {
            var m = await Wire.ReadAsync(ssl, _stop.Token);
            if (Mute) continue;
            if (m.Str("t") == "ping") { await SendAsync(new JsonObject { ["t"] = "pong" }); continue; }
            Messages.Enqueue(m);
            switch (m.Str("t"))
            {
                case "got" or "failed" or "cancel":
                    foreach (var (id, offer) in Offers)
                        if (id == m.Str("id") || (offer["batch"] as JsonObject)?.Str("id") == m.Str("id")) Offers.TryRemove(id, out _);
                    break;
                case "forget": PairedPin = null; return;
                case "text" when m.Str("how") is "share" or "inbox": await SendAsync(new JsonObject { ["t"] = "got", ["id"] = m.Str("id") }); break;
                case "photos" when AnswerPhotos:
                    var before = m["before"] is null ? long.MaxValue : m.Num("before");
                    var page = Roll.Where(s => s.Num("taken") < before).Take((int)m.Num("limit")).ToList();
                    for (var i = 0; i == 0 || i < page.Count; i += 10)
                        await SendAsync(new JsonObject
                        {
                            ["t"] = "shots", ["items"] = new JsonArray([.. page.Skip(i).Take(10).Select(s => s.DeepClone())]), ["end"] = i + 10 >= page.Count,
                        });
                    break;
            }
        }
    }

    async Task PipeAsync(SslStream ssl, CorkedStream cork)
    {
        Interlocked.Increment(ref Pipes);
        await Wire.WriteAsync(ssl, new JsonObject { ["t"] = "ready" }, _stop.Token);
        var buffer = new byte[1 << 20];
        while (true)
        {
            var request = await Wire.ReadAsync(ssl, _stop.Token);
            var id = request.Str("id");
            Requests.Enqueue(request);
            var check = Checks(request);
            if (request.Str("t") == "get")
            {
                Interlocked.Increment(ref Gets);
                var offset = (int)request.Num("offset");
                lock (GetOffsets) GetOffsets.Add(offset);
                if (check && offset > 0) await Task.Delay(PrefixDelay, _stop.Token);
                if (HoldGets is { } hold) await hold.Task.WaitAsync(_stop.Token);
                if (!Files.TryGetValue(id, out var data)) { await Wire.WriteAsync(ssl, new JsonObject { ["t"] = "no", ["why"] = "gone" }, _stop.Token); continue; }
                var offer = Offers.GetValueOrDefault(id);
                var reset = check && (offset > data.Length || request["prefixSha256"] is not null && request.Str("prefixSha256") != Sha(data.AsSpan(0, offset)));
                if (reset) offset = 0;
                var reply = new JsonObject
                {
                    ["t"] = "data", ["size"] = data.Length, ["mtime"] = offer?.Num("mtime") ?? 1_700_000_000_000, ["name"] = offer?.Str("name") ?? id, ["offset"] = offset,
                };
                if (check) reply["hash"] = "sha256";
                if (reset) reply["reset"] = true;
                await Wire.WriteAsync(ssl, reply, _stop.Token);
                var good = Sha(data);
                if (check && Once(ref CorruptGets))
                {
                    data = [.. data];
                    data[^1] ^= 1;
                }
                var cut = Interlocked.Exchange(ref CutGetAfter, -1);
                var send = cut >= 0 ? (int)cut : data.Length - offset;
                cork.Cork();
                await ssl.WriteAsync(data.AsMemory(offset, send), _stop.Token);
                await cork.UncorkAsync(_stop.Token);
                if (cut >= 0) return;
                if (check)
                    await Wire.WriteAsync(ssl, Once(ref AbortGets)
                        ? new JsonObject { ["t"] = "done", ["aborted"] = true, ["why"] = "changed" }
                        : new JsonObject { ["t"] = "done", ["sha256"] = good }, _stop.Token);
            }
            else if (request.Str("t") == "put")
            {
                var size = request.Num("size");
                // The real one takes it for a broken frame.
                if (request.Num("mtime") < 0) return;
                var into = Received.GetOrAdd(id, _ => new MemoryStream());
                if (Saved.ContainsKey(id)) { await Wire.WriteAsync(ssl, new JsonObject { ["t"] = "saved" }, _stop.Token); continue; }
                into.Capacity = Math.Max(into.Capacity, (int)size);
                if (check && Once(ref WrongPrefixes))
                {
                    await Wire.WriteAsync(ssl, new JsonObject { ["t"] = "go", ["offset"] = 1, ["prefixSha256"] = new string('0', 64) }, _stop.Token);
                    // Nothing may come after that.
                    if (await ssl.ReadAsync(buffer, _stop.Token) > 0) Dones.Enqueue([]);
                    return;
                }
                lock (PutOffsets) PutOffsets.Add(into.Length);
                var go = new JsonObject { ["t"] = "go", ["offset"] = into.Length };
                if (check && into.Length > 0) await Task.Delay(PrefixDelay, _stop.Token);
                if (check && into.Length > 0) go["prefixSha256"] = Sha(into.GetBuffer().AsSpan(0, (int)into.Length));
                await Wire.WriteAsync(ssl, go, _stop.Token);
                var cut = Interlocked.Exchange(ref CutPutAfter, -1);
                while (into.Length < size)
                {
                    var limit = (int)Math.Min(buffer.Length, (cut >= 0 ? Math.Min(cut, size) : size) - into.Length);
                    if (limit == 0) return;
                    var read = await ssl.ReadAsync(buffer.AsMemory(0, limit), _stop.Token);
                    if (read == 0) return;
                    into.Write(buffer, 0, read);
                    if (PutBytesPerSecond > 0) await Task.Delay((int)(read * 1000L / PutBytesPerSecond), _stop.Token);
                    PutAt?.Invoke(id, into.Length);
                }
                if (cut >= size) return;
                if (check)
                {
                    var done = await Wire.ReadAsync(ssl, _stop.Token);
                    Dones.Enqueue(done);
                    var why = done.Str("t") != "done" ? "bad" : done.Bool("aborted") ? "gone"
                        : Once(ref CorruptPuts) || done.Str("sha256") != Sha(into.GetBuffer().AsSpan(0, (int)into.Length)) ? "corrupt" : null;
                    if (why is not null)
                    {
                        into.SetLength(0);
                        await Wire.WriteAsync(ssl, new JsonObject { ["t"] = "no", ["why"] = why }, _stop.Token);
                        continue;
                    }
                }
                Saved[id] = request;
                await Wire.WriteAsync(ssl, new JsonObject { ["t"] = "saved", ["where"] = "Download/Trey/x" }, _stop.Token);
            }
        }
    }

    async Task PairAsync(SslStream ssl, string laptopPin, JsonObject open)
    {
        if (!PairingOpen && laptopPin != PairedPin) { await Wire.WriteAsync(ssl, new JsonObject { ["t"] = "refuse", ["why"] = "closed" }, _stop.Token); return; }
        var nonce = RandomNumberGenerator.GetBytes(32);
        await Wire.WriteAsync(ssl, new JsonObject { ["t"] = "pair", ["name"] = "Test phone", ["nonce"] = Convert.ToBase64String(nonce) }, _stop.Token);
        var theirs = (await Wire.ReadAsync(ssl, _stop.Token)).Base64("nonce");
        if (Convert.ToBase64String(SHA256.HashData(theirs)) != open.Str("commit")) return;
        Code = Pairing.Code(laptopPin, Identity.Pin, theirs, nonce);
        await Wire.WriteAsync(ssl, new JsonObject { ["t"] = SayYes ? "yes" : "no" }, _stop.Token);
        if (!SayYes) return;
        if ((await Wire.ReadAsync(ssl, _stop.Token)).Str("t") == "yes") PairedPin = laptopPin;
        var one = new byte[1];
        _ = await ssl.ReadAsync(one, _stop.Token);
    }

    async Task UdpAsync()
    {
        try
        {
            while (true)
            {
                var got = await _udp.ReceiveAsync(_stop.Token);
                var question = JsonNode.Parse(got.Buffer)!.AsObject();
                Interlocked.Increment(ref Questions);
                if (!PairingOpen && question.Str("who") != PairedPin?[..16]) continue;
                // Whatever else is on the network may answer, too.
                await _udp.SendAsync("""{"trey":1,"trey":1}"""u8.ToArray(), got.RemoteEndPoint, _stop.Token);
                var answer = new JsonObject { ["trey"] = 1, ["id"] = Identity.Id, ["name"] = "Test\n phone" + new string(' ', 99), ["port"] = EndPoint.Port, ["open"] = PairingOpen };
                await _udp.SendAsync(Encoding.UTF8.GetBytes(answer.ToJsonString()), got.RemoteEndPoint, _stop.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _udp.Dispose();
        DropAll();
        Identity.Dispose();
        Identity.Delete(Folder);
    }
}

/// <summary>A minimal adb server with one device, leading to the test phone.</summary>
internal sealed class FakeAdb : IDisposable
{
    readonly TcpListener _listener;
    readonly int _phone;

    public FakeAdb(int phonePort, int port = 0)
    {
        _listener = new(IPAddress.Loopback, port);
        _phone = phonePort;
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    async Task AcceptAsync()
    {
        try { while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync()); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }

    async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            async Task<string> Read()
            {
                var head = new byte[4];
                await stream.ReadExactlyAsync(head);
                var body = new byte[Convert.ToInt32(Encoding.ASCII.GetString(head), 16)];
                await stream.ReadExactlyAsync(body);
                return Encoding.ASCII.GetString(body);
            }
            Task Say(string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();

            var first = await Read();
            if (first == "host:devices")
            {
                const string list = "192.168.1.11:5555\tdevice\nabc123\tdevice\nxyz\toffline\n";
                await Say($"OKAY{list.Length:x4}{list}");
                return;
            }
            if (first != "host:transport:abc123") { await Say("FAIL0000"); return; }
            await Say("OKAY");
            await Read();
            await Say("OKAY");
            using var phone = new TcpClient();
            await phone.ConnectAsync(IPAddress.Loopback, _phone);
            var other = phone.GetStream();
            await Task.WhenAny(stream.CopyToAsync(other), other.CopyToAsync(stream));
        }
        catch (Exception e) when (e is IOException or SocketException) { }
    }

    public void Dispose() => _listener.Stop();
}
