using System.Net;

namespace Trey.Core;

/// <summary>Which way new pipes go (section 10).</summary>
internal sealed class Lanes(TreyEngine engine)
{
    Target? _best;
    long _decided;

    public static int Rank(Lane lane) => lane switch { Lane.Cable => 0, Lane.Wired => 1, Lane.Wifi => 2, Lane.Remote => 3, _ => 4 };

    public void Forget() => _decided = 0;

    bool Fresh => _decided != 0 && Environment.TickCount64 - _decided < engine.Options.LaneTtl.TotalMilliseconds;

    async Task<List<(Target Target, Lane Lane)>> CandidatesAsync(CancellationToken cancel)
    {
        var list = new List<Target>();
        var peer = engine.Peer;
        if (peer is null) return [];
        foreach (var serial in await engine.Net.AdbDevicesAsync(cancel)) list.Add(Target.Cable(serial, peer.Port));
        if (engine.Options.OnlyEndpoints is null)
            foreach (var text in peer.Addresses.ToArray())
                if (IPEndPoint.TryParse(text, out var ip)) list.Add(Target.Of(ip));
        if (engine.Link.Target is { Serial: null } link && !list.Contains(link)) list.Insert(0, link);
        var nics = Net.Nics();
        return [.. list.Select(t => (t, Net.LaneOf(t, nics))).OrderBy(c => Rank(c.Item2))];
    }

    /// <summary>Opens a connection to the paired phone on the best way that works.</summary>
    public async Task<(Conn Conn, Lane Lane)> ConnectAsync(CancellationToken cancel)
    {
        var pin = engine.Peer?.Pin ?? throw new IOException("not paired");
        var candidates = await CandidatesAsync(cancel);
        if (Fresh && _best is { } best) candidates = [.. candidates.OrderByDescending(c => c.Target == best)];
        foreach (var (target, lane) in candidates)
        {
            try
            {
                var conn = await engine.Net.ConnectAsync(target, pin, cancel);
                (_best, _decided) = (target, Environment.TickCount64);
                return (conn, lane);
            }
            catch (Exception e) when (!cancel.IsCancellationRequested) { engine.Store.Log("lane", e); }
        }
        throw new IOException("no way to the phone");
    }

    /// <summary>The lane pipes would take now. Probes only what would beat the link's own lane.</summary>
    public async Task<Lane> CurrentAsync(CancellationToken cancel)
    {
        if (engine.Link.Target is not { } link) return Lane.None;
        var mine = Net.LaneOf(link, Net.Nics());
        foreach (var (target, lane) in await CandidatesAsync(cancel))
        {
            if (Rank(lane) >= Rank(mine) || target == link) break;
            try
            {
                var conn = await engine.Net.ConnectAsync(target, engine.Peer?.Pin ?? "", cancel);
                await conn.Stream.DisposeAsync();
                (_best, _decided) = (target, Environment.TickCount64);
                return lane;
            }
            catch (Exception) when (!cancel.IsCancellationRequested) { }
        }
        (_best, _decided) = (link, Environment.TickCount64);
        return mine;
    }
}
