using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Trey.Core;

/// <summary>Finding phones that show their pairing screen, and pairing with one (section 8).</summary>
internal sealed class Pairing(TreyEngine engine)
{
    readonly Lock _gate = new();
    CancellationTokenSource? _finding, _pairing;
    TaskCompletionSource<bool>? _answer;

    public IReadOnlyList<FoundPhone> Found { get; private set; } = [];
    public PairingState State { get; private set; } = new(PairStep.Idle);

    public static string Code(string pinLaptop, string pinPhone, byte[] nonceL, byte[] nonceP)
    {
        byte[] input = [.. Encoding.ASCII.GetBytes("trey pair v1"), 0, .. Convert.FromHexString(pinLaptop), .. Convert.FromHexString(pinPhone), .. nonceL, .. nonceP];
        return (BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(input)) % 1_000_000).ToString("D6");
    }

    void Set(PairingState state, CancellationTokenSource owner)
    {
        lock (_gate)
        {
            if (_pairing != owner) return;
            State = state;
        }
        engine.Events.Post(engine.RaisePairing);
    }

    public void StartFinding()
    {
        lock (_gate)
        {
            if (_finding is not null) return;
            var cancel = _finding = CancellationTokenSource.CreateLinkedTokenSource(engine.Stopping);
            engine.Run(() => FindAsync(cancel.Token));
        }
    }

    public void StopFinding()
    {
        lock (_gate)
        {
            _finding?.Cancel();
            _finding = null;
        }
        SetFound([]);
    }

    void SetFound(IReadOnlyList<FoundPhone> found)
    {
        lock (_gate)
        {
            if (Found.SequenceEqual(found)) return;
            Found = found;
        }
        engine.Events.Post(engine.RaiseFound);
    }

    async Task FindAsync(CancellationToken cancel)
    {
        var seen = new Dictionary<string, (FoundPhone Phone, long At, IPEndPoint Asked, bool Direct)>();
        var (empty, sweptAt, began) = (0, long.MinValue / 2, 0L);
        while (!cancel.IsCancellationRequested)
        {
            void Publish()
            {
                var old = Environment.TickCount64 - (long)engine.Options.FoundTtl.TotalMilliseconds;
                foreach (var id in seen.Where(p => p.Value.At < old).Select(p => p.Key).ToArray()) seen.Remove(id);
                if (!cancel.IsCancellationRequested && seen.Count > 0) SetFound([.. seen.Values.Select(v => v.Phone).OrderBy(p => p.Id)]);
            }

            // Some networks swallow broadcasts: after two that nobody answered everybody is asked, one by one.
            var ask = empty < 2 ? Ask.Nobody : Ask.Gateways;
            if (ask != Ask.Nobody && Environment.TickCount64 - sweptAt >= engine.Options.SweepEvery.TotalMilliseconds)
                (ask, sweptAt) = (Ask.Everybody, Environment.TickCount64);
            empty++;
            // Asked directly, too: phones that only a sweep found, or that missed the last broadcast.
            IPEndPoint[] known = [.. seen.Values.Where(v => v.Direct || v.At < began).Select(v => v.Asked)];
            began = Environment.TickCount64;
            await Finder.ProbeAsync(engine, engine.Options.FindEvery, r =>
            {
                // Only one that heard the broadcast itself says that broadcasts arrive. Another phone may still need the sweep.
                var direct = ask != Ask.Nobody || known.Contains(r.Asked);
                if (!direct) empty = 0;
                // One that is not open answers only the laptop it is paired with: then this laptop has forgotten it.
                if (!r.Open && engine.Peer is { } peer)
                {
                    if (r.Id == peer.Pin[..16]) engine.Link.Heard(peer, new IPEndPoint(r.From, r.Port));
                    return;
                }
                seen[r.Id] = (new FoundPhone(r.Id, r.Name, r.From.ToString(), r.Port), Environment.TickCount64, r.Asked, direct);
                Publish();
            }, cancel, ask, known);
            Publish();
            if (seen.Count == 0)
            {
                var cable = await CableAsync(cancel);
                if (!cancel.IsCancellationRequested) SetFound(cable is null ? [] : [cable]);
            }
        }
    }

    async Task<FoundPhone?> CableAsync(CancellationToken cancel)
    {
        foreach (var serial in await engine.Net.AdbDevicesAsync(cancel))
            for (var port = Net.FirstPort; port <= Net.LastPort; port++)
            {
                try
                {
                    var conn = await engine.Net.ConnectAsync(Target.Cable(serial, port), null, cancel);
                    await conn.Stream.DisposeAsync();
                    // The known phone is "cable". One with another key is a new phone, or the known one with Trey installed again.
                    return new FoundPhone(engine.Peer is { } known && known.Pin != conn.Pin ? conn.Pin[..16] : "cable", "Phone on the cable", "adb:" + serial, port);
                }
                catch (Exception) when (!cancel.IsCancellationRequested) { }
            }
        return null;
    }

    public void Pair(FoundPhone phone)
    {
        Target? target = phone.Address.StartsWith("adb:") ? Target.Cable(phone.Address[4..], phone.Port)
            : IPAddress.TryParse(phone.Address, out var ip) ? Target.Of(new IPEndPoint(ip, phone.Port)) : null;
        Begin(phone.Name, target is null ? [] : [target]);
    }

    public void PairAddress(string address)
    {
        var text = address.Trim();
        var targets = new List<Target>();
        if (IPAddress.TryParse(text, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            for (var port = Net.FirstPort; port <= Net.LastPort; port++) targets.Add(Target.Of(new IPEndPoint(ip, port)));
        else if (IPEndPoint.TryParse(text, out var end) && end.Port > 0) targets.Add(Target.Of(end));
        Begin(null, targets);
    }

    void Begin(string? name, IReadOnlyList<Target> targets)
    {
        CancellationTokenSource cancel;
        TaskCompletionSource<bool> answer;
        lock (_gate)
        {
            _pairing?.Cancel();
            cancel = _pairing = CancellationTokenSource.CreateLinkedTokenSource(engine.Stopping);
            answer = _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Set(new PairingState(PairStep.Connecting, name), cancel);
        engine.Run(() => PairAsync(name, targets, answer.Task, cancel));
    }

    public void Answer(bool yes)
    {
        // A yes counts only once the code is on screen.
        if (!yes || State.Step == PairStep.Compare) _answer?.TrySetResult(yes);
    }

    public void Reset()
    {
        lock (_gate)
        {
            _pairing?.Cancel();
            _pairing = null;
            _answer = null;
            State = new PairingState(PairStep.Idle);
        }
        engine.Events.Post(engine.RaisePairing);
    }

    async Task PairAsync(string? name, IReadOnlyList<Target> targets, Task<bool> answer, CancellationTokenSource owner)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
        limit.CancelAfter(engine.Options.PairTimeout);
        var cancel = limit.Token;
        void Fail(string why) => Set(new PairingState(PairStep.Failed, name, Why: why), owner);
        Conn? conn = null;
        try
        {
            foreach (var target in targets)
            {
                try { conn = await engine.Net.ConnectAsync(target, null, cancel); break; }
                catch (Exception) when (!cancel.IsCancellationRequested) { }
            }
            if (conn is null) { Fail("unreachable"); return; }
            var stream = conn.Stream;

            var nonce = RandomNumberGenerator.GetBytes(32);
            var open = engine.Open("pair");
            open["commit"] = Convert.ToBase64String(SHA256.HashData(nonce));
            await Wire.WriteAsync(stream, open, cancel);
            var reply = await Wire.ReadAsync(stream, cancel);
            if (reply.Str("t") == "refuse") { Fail(reply.Str("why") is "closed" or "version" ? reply.Str("why") : "unreachable"); return; }
            var theirs = reply.Base64("nonce");
            if (reply.Str("t") != "pair" || theirs.Length != 32) { Fail("unreachable"); return; }
            name = reply.Name();
            await Wire.WriteAsync(stream, new JsonObject { ["t"] = "pair", ["nonce"] = Convert.ToBase64String(nonce) }, cancel);
            var code = Code(engine.Identity.Pin, conn.Pin, nonce, theirs);
            Set(new PairingState(PairStep.Compare, name, code), owner);

            var frame = Next();
            bool said = false, heard = false;
            while (!(said && heard))
            {
                await Task.WhenAny(said ? [frame] : [frame, answer]).WaitAsync(cancel);
                if (!said && answer.IsCompleted)
                {
                    var yes = await answer;
                    await Wire.WriteAsync(stream, new JsonObject { ["t"] = yes ? "yes" : "no" }, cancel);
                    if (!yes) { Fail("no"); return; }
                    said = true;
                    Set(new PairingState(PairStep.Compare, name, code, true), owner);
                }
                if (frame.IsCompleted)
                {
                    var t = (await frame).Str("t");
                    if (t == "no") { Fail("no"); return; }
                    heard |= t == "yes";
                    if (!(said && heard)) frame = Next();
                }
            }

            Task<JsonObject> Next()
            {
                var next = Wire.ReadAsync(stream, cancel);
                _ = next.Observe();
                return next;
            }

            engine.OnPaired(conn.Pin, name, conn.Target, () => Set(new PairingState(PairStep.Done, name, code, true), owner));
        }
        catch (OperationCanceledException) when (!owner.IsCancellationRequested) { Fail("timeout"); }
        catch (Exception e) when (!owner.IsCancellationRequested)
        {
            engine.Store.Log("pair", e);
            Fail("unreachable");
        }
        finally
        {
            if (conn is not null) await conn.Stream.DisposeAsync();
        }
    }
}
