using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Trey.Core;

/// <summary>One thing that needs a pipe.</summary>
internal sealed class Job(string id, CancellationToken stop)
{
    public string Id { get; } = id;
    public CancellationTokenSource Cancel { get; } = CancellationTokenSource.CreateLinkedTokenSource(stop);
    public Pipe? Pipe;
    public long Remaining;

    /// <summary>Its first bytes, hashed already: after a cut they need not all be read again. Lets go of the one before.</summary>
    public (IncrementalHash Sha, long Count)? Hashed
    {
        get;
        set
        {
            if (field?.Sha is { } old && old != value?.Sha) old.Dispose();
            field = value;
        }
    }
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

    /// <summary>Nothing moved for two seconds: the speed of before says nothing any more.</summary>
    public bool Still { get { lock (_gate) return Environment.TickCount64 - _last > 2000; } }
}

/// <summary>Up to four pipes working through fetches first, then the waiting items, oldest first.</summary>
internal sealed class Transfers(TreyEngine engine)
{
    const int MaxPipes = 4;
    const int BlockedTries = 12; // about 25 s
    const int DamagedTries = 3;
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

    /// <summary>What the phone can do is known only once its welcome was read, a moment after the link is there.</summary>
    bool Ready => engine.Link.Connected && engine.Phone.State == LinkState.Connected;

    /// <summary>Both sides compare the SHA-256 of what they send and receive (section 7).</summary>
    bool Checked => engine.Phone.Supports("transfer-sha256");

    public void Pump()
    {
        lock (_gate)
        {
            if (_workers >= MaxPipes) return;
            var wanted = Ready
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
            if (Ready && !engine.Stopping.IsCancellationRequested)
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
                    job.Hashed = null;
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
        // While nothing moves nothing is reported either, so the last speed would stay on the bar.
        using var still = entry is null ? null : new Timer(_ =>
        {
            if (entry.Pace.Still) Items.Update(job.Id, i => i.BytesPerSecond > 0 ? i with { BytesPerSecond = 0 } : i);
        }, null, 500, 500);
        var (delay, blocked, damaged) = (100, 0, 0);
        while (!cancel.IsCancellationRequested && engine.Link.Connected)
        {
            try
            {
                Part? part = null;
                if (fetch is not null) part = PartOf(PartialPath(fetch), fetch.Size);
                else if (entry!.Item.Direction == Direction.FromPhone) part = PartOf(PartialPath(job, entry), entry.Item.Size);
                if (part is { Check: true, Offset: > 0 } && job.Hashed?.Count != part.Offset)
                {
                    // This can take minutes, and the phone closes a pipe on which nothing is asked for one.
                    if (pipe is not null) await ParkAsync(pipe);
                    pipe = null;
                    part = await HashAsync(job, part, cancel);
                }
                pipe ??= TakeSpare() ?? await Pipe.OpenAsync(engine, cancel);
                lock (_gate) job.Pipe = pipe;
                cancel.ThrowIfCancellationRequested();
                using var abort = cancel.UnsafeRegister(p => ((Pipe)p!).Abort(), pipe);
                if (fetch is not null) await FetchAsync(job, fetch, pipe, part!);
                else if (part is null) await PutAsync(job, entry!, pipe);
                else await GetAsync(job, entry!, pipe, part);
                job.Pipe = null;
                // The next thing takes the better way, if one appeared meanwhile.
                if (!pipe.Broken && (_best == Lane.None || pipe.Lane == _best)) return pipe;
                await pipe.DisposeAsync();
                return null;
            }
            catch (Exception e) when (e is Final || e is Blocked && ++blocked > BlockedTries || e is Damaged && ++damaged > DamagedTries)
            {
                var why = (e as Final)?.Why ?? (e as Damaged)?.Why ?? "unreadable";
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

    static string Hex(IncrementalHash sha) => Convert.ToHexStringLower(sha.GetCurrentHash());

    /// <summary>Has the hash of the first bytes of a file ready in the job, to go on from.</summary>
    static async Task HashAsync(Job job, FileStream file, long count, CancellationToken cancel)
    {
        if (job.Hashed?.Count == count) return;
        var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            file.Position = 0;
            await Pipe.HashAsync(file, count, sha, cancel);
        }
        catch
        {
            sha.Dispose();
            throw;
        }
        job.Hashed = (sha, count);
    }

    async Task PutAsync(Job job, Entry entry, Pipe pipe)
    {
        var path = entry.Item.Path!;
        FileStream? file = null;
        long size, mtime;
        DateTime written;
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan | FileOptions.Asynchronous);
            size = file.Length;
            written = File.GetLastWriteTimeUtc(file.SafeFileHandle);
            mtime = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
        }
        catch (Exception e)
        {
            // Open, but its size could not be read.
            file?.Dispose();
            if (e is FileNotFoundException or DirectoryNotFoundException) throw new Final("gone");
            if (Blocked.Is(e)) throw new Blocked(e);
            if (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) throw new Final("unreadable");
            throw;
        }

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
        var check = Checked;
        if (check) request["hash"] = "sha256";
        // How much of it the phone has already, and hashes now, only the answer says.
        var reply = await pipe.AskAsync(request, check ? size : 0);
        if (reply.Str("t") == "go")
        {
            var offset = reply.Num("offset");
            if (offset < 0 || offset > size) throw new Final("bad");
            Task Again() => AgainAsync(entry, file.Length, new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds());
            // A file that never rests, like a log, goes as it is after a few times.
            bool HasChanged() => entry.Changes < 3 && (file.Length != size || File.GetLastWriteTimeUtc(file.SafeFileHandle) != written);
            if (check) await HashAsync(job, file, offset, pipe.Waiting());
            using var sha = check ? job.Hashed!.Value.Sha.Clone() : null;
            if (sha is not null && offset > 0 && reply.Str("prefixSha256") != Hex(sha))
            {
                // What the phone holds is not the beginning of this file.
                pipe.Abort();
                if (++entry.Changes > 3) throw new Final("corrupt");
                await Again();
                return;
            }
            var moved = ItemMeter(job, entry, size, offset);
            file.Position = offset;
            try
            {
                await pipe.SendAsync(file, size - offset, moved, check ? null : () => { if (HasChanged()) throw new Changed(); }, sha);
            }
            catch (Changed)
            {
                // Half old, half new: the phone never gets the end of it.
                pipe.Abort();
                entry.Changes++;
                await Again();
                return;
            }
            if (sha is null) reply = await pipe.ReadAsync();
            else if (HasChanged())
            {
                entry.Changes++;
                reply = await pipe.AskAsync(new JsonObject { ["t"] = "done", ["aborted"] = true, ["why"] = "changed" });
                if (reply.Str("t") != "no") throw new IOException("unexpected reply");
                await Again();
                return;
            }
            else reply = await pipe.AskAsync(new JsonObject { ["t"] = "done", ["sha256"] = Hex(sha) });
        }
        switch (reply.Str("t"))
        {
            case "saved": Items.Update(job.Id, i => i with { State = ItemState.Done, Done = size, BytesPerSecond = 0, Why = null }); break;
            case "no" when check && reply.Str("why") == "corrupt": throw new Damaged("corrupt");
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

    /// <summary>How much of a partial file to believe. Written before Windows started: after a power cut its end may be zeros only.
    /// A time still to come says that the clock was changed, so it may be from before, too.</summary>
    internal static long Trusted(FileInfo part) => !part.Exists ? 0
        : part.LastWriteTimeUtc is var at && at <= DateTime.UtcNow && at >= DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64) ? part.Length
        : Math.Max(0, part.Length - 1) / Pipe.FlushEvery * Pipe.FlushEvery;

    /// <summary>What is here already of a download, and whether both sides compare hashes of it.</summary>
    sealed record Part(string Path, long Offset, bool Check);

    Part PartOf(string path, long size)
    {
        try { return new Part(path, Trusted(new FileInfo(path)) is var offset && offset <= size ? offset : 0, Checked); }
        catch (IOException e) { throw Final.Writing(e); }
    }

    async Task<Part> HashAsync(Job job, Part part, CancellationToken cancel)
    {
        try
        {
            await using var file = new FileStream(part.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan | FileOptions.Asynchronous);
            await HashAsync(job, file, part.Offset, cancel);
            return part;
        }
        catch (UnauthorizedAccessException) { throw new Final("unwritable"); }
        catch (Final e)
        {
            // The disk cannot read it back. The phone still has all of it.
            engine.Store.Log("part", e);
            engine.Store.TryDelete(part.Path);
            return part with { Offset = 0 };
        }
    }

    /// <summary>Continues the partial file from its length; starts over if the source is not what it was made from.</summary>
    async Task DownloadAsync(Job job, Pipe pipe, string id, Part part, Func<(long Size, long Mtime)> expected,
        Action<long, long> changed, Func<long, long, Action<long>> meter)
    {
        var (size, mtime) = expected();
        var (partial, offset, check) = part;
        // Before it fills the drive and everything else on it stops, too.
        if (GetDiskFreeSpaceExW(Path.GetDirectoryName(partial)!, out var free, 0, 0) && free - Spare < size - offset) throw new Final("full");

        var request = new JsonObject { ["t"] = "get", ["id"] = id, ["offset"] = offset };
        if (check) request["hash"] = "sha256";
        if (check && offset > 0) request["prefixSha256"] = Hex(job.Hashed!.Value.Sha);

        var reply = await pipe.AskAsync(request, check ? offset : 0);
        if (reply.Str("t") == "no") throw new Final(reply.Str("why"));
        var reset = check && reply.Bool("reset") && reply.Num("offset") == 0;
        if (reply.Str("t") != "data" || reply.Num("size") < 0 || !reset && reply.Num("offset") != offset) throw new IOException("unexpected reply");
        // A phone that does not say so sends no "done" either.
        check &= reply.Str("hash") == "sha256";
        if (reset)
        {
            // What is here is not the beginning of the phone's file. The whole file follows on this pipe.
            File.Delete(partial);
            offset = 0;
        }
        // It stays the job's own, so whatever fails from here on, somebody lets go of it.
        if (!check || offset == 0) job.Hashed = check ? (IncrementalHash.CreateHash(HashAlgorithmName.SHA256), 0) : null;
        var sha = job.Hashed?.Sha;
        var (newSize, newTime) = (reply.Num("size"), reply.Num("mtime"));
        if (newSize != size || (mtime != 0 && newTime != mtime))
        {
            // Deleted first: if that fails, the next attempt still knows that it is another version.
            if (offset > 0) File.Delete(partial);
            changed(newSize, newTime);
            if (offset > 0)
            {
                job.Hashed = null;
                // The phone is already sending from the old offset, so this pipe is no use any more.
                pipe.Abort();
                throw new IOException("source changed");
            }
            size = newSize;
        }
        else if (mtime == 0) changed(newSize, newTime);

        FileStream? file = null;
        try
        {
            file = new FileStream(partial, offset == 0 ? FileMode.Create : FileMode.Open, FileAccess.Write, FileShare.Read | FileShare.Delete, 0, FileOptions.SequentialScan | FileOptions.Asynchronous);
            // Behind it may be something that is not trusted.
            file.SetLength(offset);
            file.Position = offset;
        }
        catch (Exception e)
        {
            file?.Dispose();
            if (e is IOException) throw Final.Writing(e);
            if (e is UnauthorizedAccessException) throw new Final("unwritable");
            throw;
        }
        string? wrong = null;
        await using (file)
        {
            try { await pipe.ReceiveAsync(file, size - offset, meter(size, offset), sha); }
            finally { if (sha is not null) job.Hashed = (sha, file.Position); }
            if (sha is not null)
            {
                var done = await pipe.ReadAsync();
                if (done.Str("t") != "done") throw new IOException("unexpected reply");
                wrong = done.Bool("aborted") ? "gone" : done.Str("sha256") != Hex(sha) ? "corrupt" : null;
            }
            if (wrong is null) Pipe.ToDisk(file);
        }
        if (wrong is null) return;
        job.Hashed = null;
        File.Delete(partial);
        throw new Damaged(wrong);
    }

    /// <summary>It has the time of the source already, but could not be moved: it is still from now, not from before Windows started.</summary>
    static Final NotMoved(string partial, Exception e)
    {
        try { File.SetLastWriteTimeUtc(partial, DateTime.UtcNow); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return Final.Writing(e);
    }

    public static string PartialFolder(string received) => Path.Combine(received, ".trey-partial");

    string PartialPath(Job job, Entry entry)
    {
        try
        {
            var folder = Directory.CreateDirectory(PartialFolder(entry.PartFolder ??= engine.Settings.ReceivedFolder));
            if (!folder.Attributes.HasFlag(FileAttributes.Hidden)) folder.Attributes |= FileAttributes.Hidden;
            return Path.Combine(folder.FullName, job.Id + ".part");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Final.Writing(e); }
    }

    static string PartialPath(Fetch fetch)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(fetch.Partial)!); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Final.Writing(e); }
        return fetch.Partial;
    }

    async Task GetAsync(Job job, Entry entry, Pipe pipe, Part part)
    {
        var partial = part.Path;
        await DownloadAsync(job, pipe, job.Id, part, () => (entry.Item.Size, entry.Mtime),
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
            target = Names.MoveInto(partial, entry.PartFolder!, entry.Item.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw NotMoved(partial, e); }
        engine.Store.MarkDone(job.Id);
        Items.Update(job.Id, i => i with { State = ItemState.Done, Done = i.Size, BytesPerSecond = 0, Path = target, Name = Path.GetFileName(target) });
        engine.CaptureReady(entry, target);
        await engine.Link.SendAsync(new JsonObject { ["t"] = "got", ["id"] = job.Id }, pipe.Lifetime);
    }

    async Task FetchAsync(Job job, Fetch fetch, Pipe pipe, Part part)
    {
        var partial = part.Path;
        await DownloadAsync(job, pipe, fetch.Shot.Id, part, () => (fetch.Size, fetch.Mtime),
            (size, mtime) => (fetch.Size, fetch.Mtime) = (size, mtime),
            (size, from) => Meter(job, size, from, done => fetch.Report(size == 0 ? 1 : (double)done / size)));
        job.Cancel.Token.ThrowIfCancellationRequested();
        try
        {
            // Before the time is set: writing the mark would move it.
            Names.Mark(partial);
            if (fetch.Mtime > 0) File.SetLastWriteTimeUtc(partial, DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(fetch.Mtime, 253402300799999)).UtcDateTime);
            File.Move(partial, fetch.Path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw NotMoved(partial, e); }
        fetch.Report(1);
        fetch.Result.TrySetResult(fetch.Path);
    }
}
