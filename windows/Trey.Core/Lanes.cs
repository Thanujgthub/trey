using System.Net;

namespace Trey.Core;

/// <summary>Which way new pipes go (section 10).</summary>
internal sealed class Lanes(TreyEngine engine)
{
    volatile Target? _best;
    long _decided;

    public static int Rank(Lane lane) => lane switch { Lane.Cable => 0, Lane.Wired => 1, Lane.Wifi => 2, Lane.Remote => 3, _ => 4 };

    public void Forget() => Interlocked.Exchange(ref _decided, 0);

    public void Seed(Target target)
    {
        _best = target;
        Interlocked.Exchange(ref _decided, Environment.TickCount64);
    }

    bool Fresh => _decided != 0 && Environment.TickCount64 - _decided < engine.Options.LaneTtl.TotalMilliseconds;

    async Task<List<(Target Target, Lane Lane)>> CandidatesAsync(CancellationToken cancel)
    {
        var list = new List<Target>();
        if (engine.Peer is not { } peer) return [];
        var cable = engine.Net.AdbDevicesAsync(cancel);
        if (engine.Link.Target is { } link) list.Add(link);
        if (engine.Options.OnlyEndpoints is null)
            foreach (var ip in peer.LiveAddresses) list.Add(Target.Of(ip));
        var nics = Net.Nics();
        foreach (var serial in await cable) list.Add(Target.Cable(serial, peer.Port));
        var preferred = Fresh ? _best : null;
        return [.. list.Distinct().Select(t => (Target: t, Lane: Net.LaneOf(t, nics)))
            .OrderBy(c => Rank(c.Lane)).ThenByDescending(c => c.Target == preferred)];
    }

    public async Task<(Conn Conn, Lane Lane)> ConnectAsync(CancellationToken cancel)
    {
        var pin = engine.Peer?.Pin ?? throw new IOException("not paired");
        return await RaceAsync(await CandidatesAsync(cancel), pin, cancel) ?? throw new IOException("no way to the phone");
    }

    async Task<(Conn Conn, Lane Lane)?> RaceAsync(List<(Target Target, Lane Lane)> candidates, string pin, CancellationToken cancel)
    {
        var race = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var winner = new TaskCompletionSource<(Conn, Lane)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Dial(Target target, Lane lane, int wait)
        {
            try
            {
                if (wait > 0) await Task.Delay(wait, race.Token);
                var conn = await engine.Net.ConnectAsync(target, pin, race.Token, probe: true);
                if (!winner.TrySetResult((conn, lane))) await conn.Stream.DisposeAsync();
            }
            catch (Exception) when (!race.IsCancellationRequested)
            {
                if (target == _best) Forget();
            }
        }

        var first = candidates.Count == 0 ? 0 : Math.Max(1, Rank(candidates[0].Lane));
        var all = Task.WhenAll(candidates.Select(c => Dial(c.Target, c.Lane, 150 * Math.Max(0, Rank(c.Lane) - first))));
        await Task.WhenAny(winner.Task, all);
        winner.TrySetResult(null);
        _ = Task.WhenAll(all, race.CancelAsync()).ContinueWith(t =>
        {
            _ = t.Exception;
            race.Dispose();
        }, TaskScheduler.Default);
        var result = await winner.Task;
        if (result is { } won)
        {
            if (!cancel.IsCancellationRequested && engine.Peer?.Pin == pin)
            {
                Seed(won.Item1.Target);
                return won;
            }
            await won.Item1.Stream.DisposeAsync();
        }
        cancel.ThrowIfCancellationRequested();
        return null;
    }

    /// <summary>Only a successful pinned probe can move us above the live link.</summary>
    public async Task<Lane> CurrentAsync(CancellationToken cancel)
    {
        if (engine.Link.Target is not { } link || engine.Peer is not { } peer) return Lane.None;
        var mine = Net.LaneOf(link, Net.Nics());
        var better = (await CandidatesAsync(cancel)).FindAll(c => Rank(c.Lane) < Rank(mine));
        // An early success on a slower lane does not prove that an active faster one failed.
        foreach (var group in better.GroupBy(c => c.Lane))
        {
            if (await RaceAsync([.. group], peer.Pin, cancel) is not { } result) continue;
            await result.Conn.Stream.DisposeAsync();
            return result.Lane;
        }
        cancel.ThrowIfCancellationRequested();
        Seed(link);
        return mine;
    }
}
