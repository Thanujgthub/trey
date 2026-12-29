using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Trey.Core;

/// <summary>Dials the phone, holds the one link, keeps it alive (sections 6 and 9).</summary>
internal sealed class Link(TreyEngine engine)
{
    readonly SemaphoreSlim _wake = new(0, 1);
    readonly SemaphoreSlim _write = new(1, 1);
    volatile Session? _session;
    sealed record Hint(Peer Peer, IPEndPoint Address);
    volatile Hint? _hint;
    long _searchingSince = Environment.TickCount64;
    long _sweptAt = long.MinValue;

    sealed class Session(Conn conn)
    {
        public readonly Conn Conn = conn;
        public readonly CancellationTokenSource Dead = new();
        public readonly long Born = Environment.TickCount64;
        public long WritingUntil;
        public long LastSent = Environment.TickCount64, LastReceived = Environment.TickCount64;
    }

    public bool Connected => _session is { } s && !s.Dead.IsCancellationRequested && s.Conn.Pin == engine.Peer?.Pin;
    public CancellationToken Lifetime => _session?.Dead.Token ?? new CancellationToken(true);
    public bool Fresh => _session is { } s && Connected && Environment.TickCount64 - s.LastReceived <= Options.PokeStale.TotalMilliseconds;
    public Target? Target => _session?.Conn.Target;
    TreyOptions Options => engine.Options;

    public void Wake()
    {
        try { _wake.Release(); } catch (SemaphoreFullException) { }
    }

    public void Heard(Peer peer, IPEndPoint address)
    {
        if (Connected) return;
        _hint = new Hint(peer, address);
        Wake();
    }

    public void ResetSearch()
    {
        _sweptAt = long.MinValue;
        _searchingSince = Environment.TickCount64;
    }

    public void NetworkChanged()
    {
        ResetSearch();
        Probe(force: true);
        Wake();
    }

    public void Drop()
    {
        _hint = null;
        _session?.Dead.Cancel();
    }

    public void Poke() => Probe(force: false);

    void Probe(bool force)
    {
        if (_session is not { } s || s.Dead.IsCancellationRequested) return;
        var age = Environment.TickCount64 - s.LastReceived;
        if (age > 62_000 || s.Conn.Target.Serial is null && s.Conn.LocalAddress is { } local &&
            !IPAddress.IsLoopback(local) && !Net.Nics().Any(n => n.Address.Equals(local)))
            s.Dead.Cancel();
        else if (force || age > Options.PokeStale.TotalMilliseconds)
            engine.Run(() => PingAsync(s, Options.PokeWait));
    }

    async Task PingAsync(Session s, TimeSpan wait)
    {
        var asked = s.LastSent = Environment.TickCount64;
        if (!await WriteAsync(s, new JsonObject { ["t"] = "ping" })) return;
        await Task.Delay(wait, s.Dead.Token);
        while (s.LastReceived < asked && Interlocked.Read(ref s.WritingUntil) > Environment.TickCount64)
            await Task.Delay(wait, s.Dead.Token);
        if (s.LastReceived < asked) s.Dead.Cancel();
    }

    public Task<bool> SendAsync(JsonObject message, CancellationToken? lifetime = null) =>
        _session is { } s && s.Conn.Pin == engine.Peer?.Pin && (lifetime is null || lifetime == s.Dead.Token) ? WriteAsync(s, message) : Task.FromResult(false);

    async Task<bool> WriteAsync(Session s, JsonObject message)
    {
        var frame = Wire.Encode(message);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(s.Dead.Token);
            await _write.WaitAsync(limit.Token);
            try
            {
                // Enough for 20 KB/s.
                var timeout = TimeSpan.FromSeconds(10 + frame.Length / 20_000);
                if (frame.Length > 64 << 10)
                    Interlocked.Exchange(ref s.WritingUntil, Environment.TickCount64 + (long)timeout.TotalMilliseconds);
                limit.CancelAfter(timeout);
                await Wire.WriteAsync(s.Conn.Stream, frame, limit.Token);
            }
            finally
            {
                if (frame.Length > 64 << 10)
                    Interlocked.Exchange(ref s.WritingUntil, Environment.TickCount64 + (long)Options.PongWait.TotalMilliseconds);
                _write.Release();
            }
            s.LastSent = Environment.TickCount64;
            return true;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            s.Dead.Cancel();
            return false;
        }
    }

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var peer = engine.Peer;
            if (peer is null || engine.Trouble == "unpaired") { await _wake.WaitAsync(stop); continue; }
            var gap = TimeSpan.Zero;
            try
            {
                var conn = await RoundAsync(peer, stop);
                if (conn is null)
                    gap = Environment.TickCount64 - _searchingSince > Options.SlowAfter.TotalMilliseconds ? Options.SlowGap : Options.RoundGap;
                else
                    gap = await SessionAsync(conn, stop);
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                engine.Store.Log("link", e);
                gap = Options.RoundGap;
            }
            if (gap > TimeSpan.Zero) await _wake.WaitAsync(gap, stop);
        }
    }

    /// <summary>Returns how long to wait before dialing again.</summary>
    async Task<TimeSpan> SessionAsync(Conn conn, CancellationToken stop)
    {
        var s = new Session(conn);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop, s.Dead.Token);
        var welcomed = false;
        try
        {
            using var hello = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
            hello.CancelAfter(TimeSpan.FromSeconds(10));
            await Wire.WriteAsync(conn.Stream, engine.Open("link"), hello.Token);
            var first = await Wire.ReadAsync(conn.Stream, hello.Token);
            if (engine.Peer?.Pin != conn.Pin) return TimeSpan.Zero;
            if (first.Str("t") == "refuse")
            {
                var why = first.Str("why");
                if (why is "unpaired" or "version") engine.SetTrouble(why);
                return why == "version" ? Options.VersionRetry : why == "unpaired" ? TimeSpan.Zero : Options.RoundGap;
            }
            if (first.Str("t") != "welcome") return Options.RoundGap;

            s.LastReceived = Environment.TickCount64;
            _session = s;
            // Forgotten while the phone was answering.
            if (engine.Peer?.Pin != conn.Pin) return TimeSpan.Zero;
            welcomed = true;
            engine.OnWelcome(first, conn.Target, conn.Pin);
            var keepAlive = KeepAliveAsync(s, cancel.Token);
            try
            {
                while (true)
                {
                    var message = await Wire.ReadAsync(conn.Stream, cancel.Token, () => s.LastReceived = Environment.TickCount64);
                    s.LastReceived = Environment.TickCount64;
                    try { engine.OnMessage(message, conn.Pin); }
                    catch (Exception e) { engine.Store.Log("message", e); }
                }
            }
            finally
            {
                s.Dead.Cancel();
                try { await keepAlive; } catch (OperationCanceledException) { }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException or ObjectDisposedException && !stop.IsCancellationRequested)
        {
            return welcomed && Environment.TickCount64 - s.Born > Options.RoundGap.TotalMilliseconds ? TimeSpan.Zero : TimeSpan.FromMilliseconds(250);
        }
        finally
        {
            s.Dead.Cancel();
            if (_session == s)
            {
                _session = null;
                _searchingSince = Environment.TickCount64;
                engine.OnLinkDown();
            }
            await conn.Stream.DisposeAsync();
        }
    }

    async Task KeepAliveAsync(Session s, CancellationToken cancel)
    {
        var step = TimeSpan.FromMilliseconds(Math.Clamp(Options.PingIdle.TotalMilliseconds / 10, 10, 2000));
        while (true)
        {
            await Task.Delay(step, cancel);
            var quiet = Environment.TickCount64 - s.LastSent;
            if (quiet >= Options.PingIdle.TotalMilliseconds && (quiet >= Options.PingAway.TotalMilliseconds || !Away()))
                engine.Run(() => PingAsync(s, Options.PongWait));
            engine.CheckLane();
        }
    }

    /// <summary>One round: everything at once, the first pinned handshake wins.</summary>
    async Task<Conn?> RoundAsync(Peer peer, CancellationToken stop)
    {
        var round = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var winner = new TaskCompletionSource<Conn?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tried = new HashSet<Target>();
        var tasks = new List<Task>();

        async Task Try(Target target)
        {
            lock (tried) if (!tried.Add(target)) return;
            try
            {
                var conn = await engine.Net.ConnectAsync(target, peer.Pin, round.Token);
                if (!winner.TrySetResult(conn)) await conn.Stream.DisposeAsync();
            }
            catch (Exception) { }
        }

        var ports = Enumerable.Range(Net.FirstPort, Net.LastPort - Net.FirstPort + 1).Prepend(peer.Port).Distinct().ToArray();

        async Task Cable()
        {
            var serials = await engine.Net.AdbDevicesAsync(round.Token);
            await Task.WhenAll(serials.SelectMany(s => ports.Select(port => Try(Core.Target.Cable(s, port)))));
        }

        async Task Broadcast()
        {
            var more = new List<Task>();
            await Finder.ProbeAsync(engine, Options.ConnectTimeout, reply =>
            {
                if (reply.Id == peer.Pin[..16]) more.Add(Try(Core.Target.Of(new IPEndPoint(reply.From, reply.Port))));
            }, round.Token);
            await Task.WhenAll(more);
        }

        async Task Sweep(IReadOnlyList<Nic> nics)
        {
            // Everything else gets a second to find the phone before the whole network is asked.
            await Task.Delay(1000, round.Token);
            _sweptAt = Environment.TickCount64;
            // Not disposed: when the round is over, probes still running give their slot back.
            var slots = new SemaphoreSlim(32);
            var all = new List<Task>();
            foreach (var nic in nics.Where(n => n.Gateways.Count > 0))
            {
                foreach (var address in nic.Neighbors())
                {
                    await slots.WaitAsync(round.Token);
                    all.Add(Quietly(new IPEndPoint(address, peer.Port)));
                }
            }
            await Task.WhenAll(all);

            async Task Quietly(IPEndPoint ip)
            {
                try
                {
                    using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(round.Token);
                    limit.CancelAfter(400);
                    await probe.ConnectAsync(ip, limit.Token);
                    await Try(Core.Target.Of(ip));
                }
                catch (Exception) { }
                finally { slots.Release(); }
            }
        }

        if (Options.OnlyEndpoints is { } only)
        {
            tasks.AddRange(only.Select(ip => Try(Core.Target.Of(ip))));
            if (Options.AdbPort is not null) tasks.Add(Cable());
        }
        else
        {
            var nics = Net.Nics();
            tasks.Add(Cable());
            if (_hint is { } hint && hint.Peer == peer) tasks.Add(Try(Core.Target.Of(hint.Address)));
            foreach (var text in peer.Addresses.ToArray())
                if (IPEndPoint.TryParse(text, out var ip)) tasks.Add(Try(Core.Target.Of(ip)));
            tasks.Add(Broadcast());
            foreach (var gateway in nics.SelectMany(n => n.Gateways).Distinct())
                foreach (var port in ports) tasks.Add(Try(Core.Target.Of(new IPEndPoint(gateway, port))));
            var sweepEvery = Away() ? TimeSpan.FromMinutes(10) : Options.SweepEvery;
            if (_sweptAt == long.MinValue || Environment.TickCount64 - _sweptAt > sweepEvery.TotalMilliseconds) tasks.Add(Sweep(nics));
        }

        var all = Task.WhenAll(tasks);
        await Task.WhenAny(winner.Task, all);
        winner.TrySetResult(null);
        _ = Task.WhenAll(all, round.CancelAsync()).ContinueWith(t =>
        {
            _ = t.Exception;
            round.Dispose();
        }, TaskScheduler.Default);
        if (stop.IsCancellationRequested)
        {
            if (await winner.Task is { } abandoned) await abandoned.Stream.DisposeAsync();
            stop.ThrowIfCancellationRequested();
        }
        return await winner.Task;
    }

    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Tick; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);

    /// <summary>Nobody touched this laptop for two minutes.</summary>
    static bool Away()
    {
        var last = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref last) && (uint)Environment.TickCount - last.Tick > 120_000;
    }
}
