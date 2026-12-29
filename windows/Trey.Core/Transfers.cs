using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Trey.Core;

/// <summary>One thing that needs a pipe.</summary>
internal sealed class Job(string id, CancellationToken stop)
{
    public string Id { get; } = id;
    public CancellationTokenSource Cancel { get; } = CancellationTokenSource.CreateLinkedTokenSource(stop);
    public Pipe? Pipe;
    public long Remaining;
}

/// <summary>Bytes a second of one thing, however many files and pipes it is.</summary>
internal sealed class Pace
{
    readonly Lock _gate = new();
    long _since, _last, _bytes, _speed;

    public long Add(long count)
    {
        lock (_gate)
        {
            var now = Environment.TickCount64;
            // It stood still: start over.
            if (now - _last > 1000) (_since, _bytes, _speed) = (now, 0, 0);
            else _bytes += count;
            _last = now;
            if (now - _since >= 500) (_speed, _since, _bytes) = (_bytes * 1000 / (now - _since), now, 0);
            return _speed;
        }
    }
}

/// <summary>Up to four pipes working through fetches first, then the waiting items, oldest first.</summary>
internal sealed class Transfers(TreyEngine engine)
{
    const int MaxPipes = 4;
    const int BlockedTries = 12; // about 25 s
    const long Big = 16 << 20;
    const long Spare = 100 << 20;
    readonly Lock _gate = new();
    readonly Dictionary<string, Job> _jobs = [];
    int _workers;
    Pipe? _spare;
    long _spareAt;
    CancellationTokenSource _linkAlive = new();
    bool _warming;
    Lane _best;

    public bool Busy { get { lock (_gate) return _jobs.Count > 0; } }

    ItemList Items => engine.ItemList;

    public void Pump()
    {
        lock (_gate)
        {
            if (_workers >= MaxPipes) return;
            var wanted = engine.Link.Connected
                ? engine.ShotRoll.WaitingFetches().Count(f => !_jobs.ContainsKey(f.Key)) + Items.Count(e => NeedsPipe(e) && !_jobs.ContainsKey(e.Item.Id), MaxPipes)
                : 0;
            for (var n = Math.Min(wanted, MaxPipes - _workers); n > 0; n--)
            {
                _workers++;
                engine.Run(WorkerAsync);
            }
        }
    }

    static bool NeedsPipe(Entry e) => e.Item.Kind is not (ItemKind.Text or ItemKind.Link);

    public void Cancel(string id)
    {
        lock (_gate) if (_jobs.TryGetValue(id, out var job)) job.Cancel.Cancel();
    }

    public void LaneIs(Lane lane)
    {
        lock (_gate)
        {
            _best = lane;
            foreach (var job in _jobs.Values)
                if (job.Pipe is { } pipe && (Lanes.Rank(lane) > Lanes.Rank(pipe.Lane) && !pipe.MovingNow ||
                    Lanes.Rank(lane) < Lanes.Rank(pipe.Lane) && job.Remaining > Big))
                    pipe.Abort();
            if (_spare is { } spare && spare.Lane != lane) DropSpare();
        }
    }

    public void AddressesChanged(Peer peer)
    {
        bool Gone(Pipe pipe) => pipe.Target.Ip is { } ip && !peer.LiveAddresses.Any(a => a.Address.Equals(ip.Address));
        lock (_gate)
        {
            foreach (var job in _jobs.Values)
                if (job.Pipe is { } pipe && Gone(pipe)) pipe.Abort();
            if (_spare is { } spare && Gone(spare)) DropSpare();
        }
    }

    /// <summary>The owner is about to use the bar: have a pipe ready, so the first photo needs no handshake.</summary>
    public void Warm()
    {
        CancellationTokenSource opening;
        lock (_gate)
        {
            if (_warming || _workers > 0 || _spare is not null || !engine.Link.Connected) return;
            _warming = true;
            opening = CancellationTokenSource.CreateLinkedTokenSource(engine.Stopping, _linkAlive.Token);
        }
        engine.Run(async () =>
        {
            using var _ = opening;
            try { await ParkAsync(await Pipe.OpenAsync(engine, opening.Token)); }
            catch (IOException e) { engine.Store.Log("warm", e); }
            finally { lock (_gate) _warming = false; }
        });
    }

    /// <summary>Keeps one idle pipe for a while. The phone would close it after 60 s.</summary>
    internal async Task ParkAsync(Pipe pipe)
    {
        pipe.Rest();
        long parked;
        lock (_gate)
        {
            if (_spare is null && !pipe.IsDead() && engine.Link.Connected && !engine.Stopping.IsCancellationRequested
                && (_best == Lane.None || pipe.Lane == _best))
            {
                parked = _spareAt = Environment.TickCount64;
                _spare = pipe;
            }
            else parked = -1;
        }
        if (parked < 0) { await pipe.DisposeAsync(); return; }
        engine.Run(async () =>
        {
            await Task.Delay(engine.Options.SpareTtl, engine.Stopping);
            lock (_gate)
            {
                if (_spare != pipe || parked != _spareAt) return;
                _spare = null;
            }
            await pipe.DisposeAsync();
        });
    }

    internal Pipe? TakeSpare()
    {
        lock (_gate)
        {
            var pipe = _spare;
            _spare = null;
            if (pipe is null || Environment.TickCount64 - _spareAt < engine.Options.SpareTtl.TotalMilliseconds && !pipe.IsDead()) return pipe;
            _ = pipe.DisposeAsync().AsTask().Observe();
            return null;
        }
    }

    public void DropSpare()
    {
        if (TakeSpare() is { } pipe) _ = pipe.DisposeAsync().AsTask().Observe();
    }

    /// <summary>The way is probably dead: a pipe on it would hang for half a minute. Everything goes on where it was once the link is back.</summary>
    public void LinkDown()
    {
        CancellationTokenSource old;
        lock (_gate)
        {
            DropSpare();
            old = _linkAlive;
            _linkAlive = new();
            _best = Lane.None;
            foreach (var job in _jobs.Values) job.Pipe?.Abort();
        }
        old.Cancel();
        old.Dispose();
    }

    (Job Job, Fetch? Fetch, Entry? Entry)? Take()
    {
        lock (_gate)
        {
            if (engine.Link.Connected && !engine.Stopping.IsCancellationRequested)
            {
                foreach (var fetch in engine.ShotRoll.WaitingFetches())
                    if (!_jobs.ContainsKey(fetch.Key))
                        return (_jobs[fetch.Key] = new Job(fetch.Key, fetch.Token) { Remaining = fetch.Size }, fetch, null);
                // The last pipe is for small things: a photo does not wait behind four films.
                var smallOnly = _jobs.Values.Count(j => j.Remaining > Big) >= MaxPipes - 1;
                if (Items.Next(e => NeedsPipe(e) && !_jobs.ContainsKey(e.Item.Id) && !(smallOnly && e.Item.Size - e.Item.Done > Big)) is { } entry)
                    return (_jobs[entry.Item.Id] = new Job(entry.Item.Id, engine.Stopping) { Remaining = entry.Item.Size - entry.Item.Done }, null, entry);
            }
            _workers--;
            return null;
        }
    }

    async Task WorkerAsync()
    {
        Pipe? pipe = null;
        var taken = false;
        try
        {
            while (Take() is { } next)
            {
                taken = true;
                var (job, fetch, entry) = next;
                try { pipe = await RunAsync(job, fetch, entry, pipe); }
                finally
                {
                    lock (_gate) _jobs.Remove(job.Id);
                    job.Cancel.Dispose();
                }
                taken = false;
            }
        }
        finally
        {
            if (taken) lock (_gate) _workers--;
            if (pipe is not null) await ParkAsync(pipe);
        }
    }

    /// <summary>Retries until done, final, cancelled or the link is gone. Returns the pipe if it can be used again.</summary>
    async Task<Pipe?> RunAsync(Job job, Fetch? fetch, Entry? entry, Pipe? pipe)
    {
        CancellationTokenSource linked;
        lock (_gate) linked = CancellationTokenSource.CreateLinkedTokenSource(job.Cancel.Token, _linkAlive.Token);
        using var lifetime = linked;
        var cancel = linked.Token;
        var session = engine.Link.Lifetime;
        if (pipe is not null && (pipe.IsDead() || _best != Lane.None && pipe.Lane != _best))
        {
            await pipe.DisposeAsync();
            pipe = null;
        }
        var (delay, blocked) = (100, 0);
        while (!cancel.IsCancellationRequested && engine.Link.Connected)
        {
            try
            {
                pipe ??= TakeSpare() ?? await Pipe.OpenAsync(engine, cancel);
                lock (_gate) job.Pipe = pipe;
                cancel.ThrowIfCancellationRequested();
                using var abort = cancel.UnsafeRegister(p => ((Pipe)p!).Abort(), pipe);
                if (fetch is not null) await FetchAsync(job, fetch, pipe);
                else if (entry!.Item.Direction == Direction.ToPhone) await PutAsync(job, entry, pipe);
                else await GetAsync(job, entry, pipe);
                job.Pipe = null;
                // The next thing takes the better way, if one appeared meanwhile.
                if (!pipe.Broken && (_best == Lane.None || pipe.Lane == _best)) return pipe;
                await pipe.DisposeAsync();
                return null;
            }
            catch (Exception e) when (e is Final || e is Blocked && ++blocked > BlockedTries)
            {
                var why = (e as Final)?.Why ?? "unreadable";
                await Drop();
                if (cancel.IsCancellationRequested) break;
                if (fetch is not null) fetch.Result.TrySetException(new IOException(why));
                else
                {
                    // Gives back the space it took.
                    if (why == "full") entry!.DeletePartial(engine.Store);
                    Items.Update(job.Id, i => i with { State = ItemState.Failed, Why = why, BytesPerSecond = 0 });
                    await engine.Link.SendAsync(new JsonObject { ["t"] = "failed", ["id"] = job.Id, ["why"] = why }, session);
                }
                return null;
            }
            catch (Exception e)
            {
                var switching = pipe?.Broken == true;
                await Drop();
                if (cancel.IsCancellationRequested) break;
                engine.Store.Log("pipe", e);
                Items.Update(job.Id, i => i with { BytesPerSecond = 0 });
                if (switching) continue;
                try { await Task.Delay(delay, cancel); } catch (OperationCanceledException) { break; }
                delay = Math.Min(delay * 2, 3000);
            }
        }
        Items.Update(job.Id, i => i.State == ItemState.Moving ? i with { State = ItemState.Waiting, BytesPerSecond = 0 } : i);
        // Cancelled for good: a partial created after the cancel would otherwise stay behind.
        if (cancel.IsCancellationRequested && entry is { PartFolder: { } folder, Item.Direction: Direction.FromPhone } && Items.Find(job.Id) is null)
            engine.Store.TryDelete(Path.Combine(PartialFolder(folder), job.Id + ".part"));
        return pipe;

        async Task Drop()
        {
            job.Pipe = null;
            if (pipe is not null) await pipe.DisposeAsync();
            pipe = null;
        }
    }

    static Action<long> Meter(Job job, long size, long from, Action<long> report)
    {
        var done = from;
        job.Remaining = size - from;
        return n =>
        {
            done += n;
            job.Remaining = size - done;
            report(done);
        };
    }

    Action<long> ItemMeter(Job job, Entry entry, long size, long from)
    {
        Items.Update(job.Id, i => i with { State = ItemState.Moving, Size = size, Done = from, Why = null });
        var last = from;
        return Meter(job, size, from, done =>
        {
            var speed = entry.Pace.Add(done - last);
            last = done;
            Items.Update(job.Id, i => i with { Done = done, BytesPerSecond = speed }, progress: true);
        });
    }

    async Task PutAsync(Job job, Entry entry, Pipe pipe)
    {
        var path = entry.Item.Path!;
        FileStream file;
        long size, mtime;
        DateTime written;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan | FileOptions.Asynchronous);
            size = file.Length;
            written = File.GetLastWriteTimeUtc(file.SafeFileHandle);
            mtime = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { throw new Final("gone"); }
        catch (Exception e) when (Blocked.Is(e)) { throw new Blocked(e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { throw new Final("unreadable"); }

        await using var _ = file;
        if (size != entry.Item.Size || mtime != entry.Mtime)
        {
            if (!entry.Fresh)
            {
                await AgainAsync(entry, size, mtime);
                return;
            }
            entry.Mtime = mtime;
            Items.Update(job.Id, i => i with { Size = size });
        }
        entry.Fresh = false;

        var request = new JsonObject
        {
            ["t"] = "put", ["id"] = job.Id, ["name"] = entry.Item.Name, ["dir"] = entry.Dir,
            // Before 1970 is not a date the phone takes.
            ["mime"] = entry.Mime, ["size"] = size, ["mtime"] = Math.Max(0, mtime),
        };
        if (entry.Item.Batch is { } batch) request["batch"] = new JsonObject { ["id"] = batch, ["n"] = entry.BatchN, ["of"] = entry.Item.BatchOf };
        var reply = await pipe.AskAsync(request);
        if (reply.Str("t") == "go")
        {
            var offset = reply.Num("offset");
            if (offset < 0 || offset > size) throw new Final("bad");
            var moved = ItemMeter(job, entry, size, offset);
            file.Position = offset;
            try
            {
                await pipe.SendAsync(file, size - offset, moved, () =>
                {
                    // A file that never rests, like a log, goes as it is after a few times.
                    if (entry.Changes < 3 && (file.Length != size || File.GetLastWriteTimeUtc(file.SafeFileHandle) != written)) throw new Changed();
                });
            }
            catch (Changed)
            {
                // Half old, half new: the phone never gets the end of it.
                pipe.Abort();
                entry.Changes++;
                await AgainAsync(entry, file.Length, new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds());
                return;
            }
            reply = await pipe.ReadAsync();
        }
        switch (reply.Str("t"))
        {
            case "saved": Items.Update(job.Id, i => i with { State = ItemState.Done, Done = size, BytesPerSecond = 0, Why = null }); break;
            case "no": throw new Final(reply.Str("why"));
            default: throw new IOException("unexpected reply");
        }
    }

    sealed class Changed : Exception;

    /// <summary>The source is not what was queued any more: a new thing under a new id, so no stale partial is continued.</summary>
    async Task AgainAsync(Entry entry, long size, long mtime)
    {
        var lifetime = engine.Link.Lifetime;
        var next = new Entry
        {
            Item = entry.Item with { Id = TreyEngine.NewId("p"), Size = size, Done = 0, State = ItemState.Waiting, BytesPerSecond = 0 },
            Mime = entry.Mime, Dir = entry.Dir, Mtime = mtime, BatchN = entry.BatchN, Changes = entry.Changes, Fresh = true,
        };
        if (Items.Replace(entry, next)) await engine.SendCancelAsync(entry.Item.Id, lifetime);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetDiskFreeSpaceExW(string folder, out long free, nint total, nint all);

    /// <summary>Continues the partial file from its length; starts over if the source is not what it was made from.</summary>
    static async Task DownloadAsync(Pipe pipe, string id, string partial, Func<(long Size, long Mtime)> expected,
        Action<long, long> changed, Func<long, long, Action<long>> meter)
    {
        var (size, mtime) = expected();
        long offset;
        try
        {
            var info = new FileInfo(partial);
            offset = info.Exists ? info.Length : 0;
        }
        catch (IOException e) { throw Final.Writing(e); }
        if (offset > size) offset = 0;
        // Before it fills the drive and everything else on it stops, too.
        if (GetDiskFreeSpaceExW(Path.GetDirectoryName(partial)!, out var free, 0, 0) && free - Spare < size - offset) throw new Final("full");

        var reply = await pipe.AskAsync(new JsonObject { ["t"] = "get", ["id"] = id, ["offset"] = offset });
        if (reply.Str("t") == "no") throw new Final(reply.Str("why"));
        if (reply.Str("t") != "data" || reply.Num("size") < 0 || reply.Num("offset") != offset) throw new IOException("unexpected reply");
        var (newSize, newTime) = (reply.Num("size"), reply.Num("mtime"));
        if (newSize != size || (mtime != 0 && newTime != mtime))
        {
            // Deleted first: if that fails, the next attempt still knows that it is another version.
            if (offset > 0) File.Delete(partial);
            changed(newSize, newTime);
            if (offset > 0)
            {
                // The phone is already sending from the old offset, so this pipe is no use any more.
                pipe.Abort();
                throw new IOException("source changed");
            }
            size = newSize;
        }
        else if (mtime == 0) changed(newSize, newTime);

        FileStream file;
        try
        {
            file = new FileStream(partial, offset == 0 ? FileMode.Create : FileMode.Open, FileAccess.Write, FileShare.Read | FileShare.Delete, 0, FileOptions.SequentialScan | FileOptions.Asynchronous);
            file.Position = offset;
        }
        catch (IOException e) { throw Final.Writing(e); }
        catch (UnauthorizedAccessException) { throw new Final("unwritable"); }
        await using (file)
            await pipe.ReceiveAsync(file, size - offset, meter(size, offset));
    }

    public static string PartialFolder(string received) => Path.Combine(received, ".trey-partial");

    async Task GetAsync(Job job, Entry entry, Pipe pipe)
    {
        var received = entry.PartFolder ??= engine.Settings.ReceivedFolder;
        string partial;
        try
        {
            var folder = Directory.CreateDirectory(PartialFolder(received));
            if (!folder.Attributes.HasFlag(FileAttributes.Hidden)) folder.Attributes |= FileAttributes.Hidden;
            partial = Path.Combine(folder.FullName, job.Id + ".part");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Final.Writing(e); }

        await DownloadAsync(pipe, job.Id, partial, () => (entry.Item.Size, entry.Mtime),
            (size, mtime) =>
            {
                entry.Mtime = mtime;
                Items.Update(job.Id, i => i with { Size = size });
            },
            (size, from) => ItemMeter(job, entry, size, from));

        job.Cancel.Token.ThrowIfCancellationRequested();
        string target;
        try
        {
            Names.Mark(partial);
            if (entry.Mtime > 0) File.SetLastWriteTimeUtc(partial, DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(entry.Mtime, 253402300799999)).UtcDateTime);
            target = Names.MoveInto(partial, received, entry.Item.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Final.Writing(e); }
        engine.Store.MarkDone(job.Id);
        Items.Update(job.Id, i => i with { State = ItemState.Done, Done = i.Size, BytesPerSecond = 0, Path = target, Name = Path.GetFileName(target) });
        engine.CaptureReady(entry, target);
        await engine.Link.SendAsync(new JsonObject { ["t"] = "got", ["id"] = job.Id }, pipe.Lifetime);
    }

    async Task FetchAsync(Job job, Fetch fetch, Pipe pipe)
    {
        var partial = fetch.Path + ".part";
        try { Directory.CreateDirectory(Path.GetDirectoryName(partial)!); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Final.Writing(e); }
        await DownloadAsync(pipe, fetch.Shot.Id, partial, () => (fetch.Size, fetch.Mtime),
            (size, mtime) => (fetch.Size, fetch.Mtime) = (size, mtime),
            (size, from) => Meter(job, size, from, done => fetch.Report(size == 0 ? 1 : (double)done / size)));
        job.Cancel.Token.ThrowIfCancellationRequested();
        try
        {
            if (fetch.Mtime > 0) File.SetLastWriteTimeUtc(partial, DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(fetch.Mtime, 253402300799999)).UtcDateTime);
            File.Move(partial, fetch.Path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Final.Writing(e); }
        fetch.Report(1);
        fetch.Result.TrySetResult(fetch.Path);
    }
}
