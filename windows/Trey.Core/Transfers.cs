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
    const long WorthSwitching = 16 << 20;
    readonly Lock _gate = new();
    readonly Dictionary<string, Job> _jobs = [];
    int _workers;
    Pipe? _spare;
    bool _warming;

    public bool Busy { get { lock (_gate) return _jobs.Count > 0; } }

    ItemList Items => engine.ItemList;

    public void Pump()
    {
        lock (_gate)
        {
            var wanted = engine.Link.Connected
                ? engine.ShotRoll.WaitingFetches().Count(f => !_jobs.ContainsKey(f.Key)) + Items.Unfinished().Count(e => NeedsPipe(e) && !_jobs.ContainsKey(e.Item.Id))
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

    /// <summary>A better way appeared: big transfers move over to it.</summary>
    public void LaneIs(Lane lane)
    {
        bool worse;
        lock (_gate)
        {
            foreach (var job in _jobs.Values)
                if (job.Pipe is { } pipe && Lanes.Rank(lane) < Lanes.Rank(pipe.Lane) && job.Remaining > WorthSwitching)
                    pipe.Abort();
            worse = _spare is { } spare && Lanes.Rank(lane) < Lanes.Rank(spare.Lane);
        }
        if (worse) DropSpare();
    }

    /// <summary>The owner is about to use the bar: have a pipe ready, so the first photo needs no handshake.</summary>
    public void Warm()
    {
        lock (_gate)
        {
            if (_warming || _workers > 0 || _spare is not null || !engine.Link.Connected) return;
            _warming = true;
        }
        engine.Run(async () =>
        {
            try { await ParkAsync(await Pipe.OpenAsync(engine, engine.Stopping)); }
            catch (IOException e) { engine.Store.Log("warm", e); }
            finally { lock (_gate) _warming = false; }
        });
    }

    /// <summary>Keeps one idle pipe for a while. The phone would close it after 60 s.</summary>
    async Task ParkAsync(Pipe pipe)
    {
        bool kept;
        lock (_gate)
            if (kept = _spare is null && !pipe.Broken && engine.Link.Connected && !engine.Stopping.IsCancellationRequested) _spare = pipe;
        if (!kept) { await pipe.DisposeAsync(); return; }
        engine.Run(async () =>
        {
            await Task.Delay(engine.Options.SpareTtl, engine.Stopping);
            lock (_gate)
            {
                if (_spare != pipe) return;
                _spare = null;
            }
            await pipe.DisposeAsync();
        });
    }

    Pipe? TakeSpare()
    {
        lock (_gate)
        {
            var pipe = _spare;
            _spare = null;
            return pipe;
        }
    }

    public void DropSpare()
    {
        if (TakeSpare() is { } pipe) _ = pipe.DisposeAsync().AsTask();
    }

    /// <summary>The way is probably dead: a pipe on it would hang for half a minute. Everything goes on where it was once the link is back.</summary>
    public void LinkDown()
    {
        DropSpare();
        lock (_gate)
            foreach (var job in _jobs.Values) job.Pipe?.Abort();
    }

    (Job Job, Fetch? Fetch, Entry? Entry)? Take()
    {
        lock (_gate)
        {
            if (engine.Link.Connected && !engine.Stopping.IsCancellationRequested)
            {
                foreach (var fetch in engine.ShotRoll.WaitingFetches())
                    if (!_jobs.ContainsKey(fetch.Key))
                        return (_jobs[fetch.Key] = new Job(fetch.Key, fetch.Cancel.Token), fetch, null);
                foreach (var entry in Items.Unfinished())
                    if (NeedsPipe(entry) && !_jobs.ContainsKey(entry.Item.Id))
                        return (_jobs[entry.Item.Id] = new Job(entry.Item.Id, engine.Stopping), null, entry);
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
        var cancel = job.Cancel.Token;
        var delay = 100;
        while (!cancel.IsCancellationRequested && engine.Link.Connected)
        {
            try
            {
                pipe ??= TakeSpare() ?? await Pipe.OpenAsync(engine, engine.Stopping);
                job.Pipe = pipe;
                using var abort = cancel.UnsafeRegister(p => ((Pipe)p!).Abort(), pipe);
                if (fetch is not null) await FetchAsync(job, fetch, pipe);
                else if (entry!.Item.Direction == Direction.ToPhone) await PutAsync(job, entry, pipe);
                else await GetAsync(job, entry, pipe);
                job.Pipe = null;
                if (!pipe.Broken) return pipe;
                await pipe.DisposeAsync();
                return null;
            }
            catch (Final f)
            {
                await Drop();
                if (cancel.IsCancellationRequested) break;
                if (fetch is not null) fetch.Result.TrySetException(new IOException(f.Why));
                else
                {
                    Items.Update(job.Id, i => i with { State = ItemState.Failed, Why = f.Why, BytesPerSecond = 0 });
                    await engine.Link.SendAsync(new JsonObject { ["t"] = "failed", ["id"] = job.Id, ["why"] = f.Why });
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
            engine.Store.TryDelete(Path.Combine(PartialFolder(folder), job.Id));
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
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan | FileOptions.Asynchronous);
            size = file.Length;
            mtime = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { throw new Final("gone"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { throw new Final("unreadable"); }

        await using var _ = file;
        if (size != entry.Item.Size || mtime != entry.Mtime)
        {
            // Changed since it was queued: a new thing under a new id, so no stale partial is continued.
            var old = entry.Item.Id;
            if (Items.Remove(old) is null) return;
            await engine.SendCancelAsync(old);
            Items.Add(new Entry
            {
                Item = entry.Item with { Id = TreyEngine.NewId("p"), Size = size, Done = 0, State = ItemState.Waiting, BytesPerSecond = 0 },
                Mime = entry.Mime, Dir = entry.Dir, Mtime = mtime, BatchN = entry.BatchN,
            });
            return;
        }

        var request = new JsonObject
        {
            ["t"] = "put", ["id"] = job.Id, ["name"] = entry.Item.Name, ["dir"] = entry.Dir,
            ["mime"] = entry.Mime, ["size"] = size, ["mtime"] = mtime,
        };
        if (entry.Item.Batch is { } batch) request["batch"] = new JsonObject { ["id"] = batch, ["n"] = entry.BatchN, ["of"] = entry.Item.BatchOf };
        var reply = await pipe.AskAsync(request);
        if (reply.Str("t") == "go")
        {
            var offset = reply.Num("offset");
            if (offset < 0 || offset > size) throw new Final("bad");
            var moved = ItemMeter(job, entry, size, offset);
            file.Position = offset;
            await pipe.SendAsync(file, size - offset, moved);
            reply = await pipe.ReadAsync();
        }
        switch (reply.Str("t"))
        {
            case "saved": Items.Update(job.Id, i => i with { State = ItemState.Done, Done = size, BytesPerSecond = 0, Why = null }); break;
            case "no": throw new Final(reply.Str("why"));
            default: throw new IOException("unexpected reply");
        }
    }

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

        var reply = await pipe.AskAsync(new JsonObject { ["t"] = "get", ["id"] = id, ["offset"] = offset });
        if (reply.Str("t") == "no") throw new Final(reply.Str("why"));
        if (reply.Str("t") != "data" || reply.Num("size") < 0 || reply.Num("offset") != offset) throw new IOException("unexpected reply");
        var (newSize, newTime) = (reply.Num("size"), reply.Num("mtime"));
        if (newSize != size || (mtime != 0 && newTime != mtime))
        {
            changed(newSize, newTime);
            if (offset > 0)
            {
                File.Delete(partial);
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

    public static string PartialFolder(string received) => Path.Combine(received, ".partial");

    async Task GetAsync(Job job, Entry entry, Pipe pipe)
    {
        var received = entry.PartFolder ??= engine.Settings.ReceivedFolder;
        string partial;
        try
        {
            var folder = Directory.CreateDirectory(PartialFolder(received));
            if (!folder.Attributes.HasFlag(FileAttributes.Hidden)) folder.Attributes |= FileAttributes.Hidden;
            partial = Path.Combine(folder.FullName, job.Id);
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
            if (entry.Mtime > 0) File.SetLastWriteTimeUtc(partial, DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(entry.Mtime, 253402300799999)).UtcDateTime);
            target = Names.MoveInto(partial, received, entry.Item.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Final.Writing(e); }
        engine.Store.MarkDone(job.Id);
        Items.Update(job.Id, i => i with { State = ItemState.Done, Done = i.Size, BytesPerSecond = 0, Path = target, Name = Path.GetFileName(target) });
        await engine.Link.SendAsync(new JsonObject { ["t"] = "got", ["id"] = job.Id });
    }

    async Task FetchAsync(Job job, Fetch fetch, Pipe pipe)
    {
        var partial = fetch.Path + ".part";
        try { Directory.CreateDirectory(Path.GetDirectoryName(partial)!); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Final.Writing(e); }
        await DownloadAsync(pipe, fetch.Shot.Id, partial, () => (fetch.Size, fetch.Mtime),
            (size, mtime) => (fetch.Size, fetch.Mtime) = (size, mtime),
            (size, from) => Meter(job, size, from, done => fetch.Report(size == 0 ? 1 : (double)done / size)));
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
