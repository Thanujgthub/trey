using System.Text.Json.Nodes;

namespace Trey.Core;

/// <summary>One running download of a shot, shared by everybody who asked.</summary>
internal sealed class Fetch(Shot shot, string path, CancellationToken stop)
{
    readonly List<IProgress<double>> _progress = [];
    public Shot Shot { get; } = shot;
    public string Key => "fetch " + Shot.Id;
    public string Path { get; } = path;
    public long Size = shot.Size, Mtime;
    public int Waiting;
    public CancellationTokenSource Cancel { get; } = CancellationTokenSource.CreateLinkedTokenSource(stop);
    public TaskCompletionSource<string> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Listen(IProgress<double> progress) { lock (_progress) _progress.Add(progress); }

    public void Report(double value)
    {
        lock (_progress) foreach (var p in _progress) p.Report(value);
    }
}

/// <summary>The phone's camera roll as far as loaded, and fetching from it.</summary>
internal sealed class Shots(TreyEngine engine)
{
    const int Page = 30, Kept = 600;
    readonly Lock _gate = new();
    readonly List<Fetch> _fetches = [];
    readonly SemaphoreSlim _keeping = new(1, 1);
    List<Shot> _answer = [];
    bool _photos, _asked, _loading, _fresh, _ended;

    public IReadOnlyList<Shot> All { get; private set; } = [];

    bool Wanted => _photos && engine.Settings.ShowShots;

    void Set(IEnumerable<Shot> shots)
    {
        var next = shots.DistinctBy(s => s.Id).Take(Kept).ToArray();
        if (All.SequenceEqual(next)) return;
        All = next;
        engine.Events.Post(engine.RaiseShots);
    }

    /// <summary>After welcome, a status change or a settings change.</summary>
    public void Allow(bool photos, bool newLink)
    {
        lock (_gate)
        {
            _photos = photos;
            if (newLink) (_asked, _loading) = (false, false);
            if (!Wanted) Clear();
            else if (!_asked)
            {
                _ended = false;
                Ask(null);
            }
        }
    }

    public void Forget()
    {
        lock (_gate)
        {
            _photos = false;
            Clear();
        }
    }

    void Clear()
    {
        (_asked, _loading) = (false, false);
        _answer = [];
        Set([]);
    }

    public void LinkDown() { lock (_gate) _loading = false; }

    public void More()
    {
        lock (_gate)
            if (Wanted && !_loading && !_ended && All.Count is > 0 and < Kept)
                Ask(All[^1].Taken.ToUnixTimeMilliseconds());
    }

    void Ask(long? before)
    {
        if (!engine.Link.Connected) return;
        (_asked, _loading, _fresh, _answer) = (true, true, before is null, []);
        engine.Run(() => engine.Link.SendAsync(new JsonObject { ["t"] = "photos", ["before"] = before, ["limit"] = Page }));
    }

    internal static IEnumerable<(Shot Shot, bool Screenshot)> Parse(JsonObject message)
    {
        foreach (var node in message["items"] as JsonArray ?? [])
        {
            if (node is not JsonObject o || !Wire.IsId(o.Str("id")) || o.Num("size") < 0) continue;
            yield return (new Shot(o.Str("id"), o.Str("name"), o.Str("mime"), o.Num("size"),
                DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(o.Num("taken"), 0, 253402300799999)),
                (int)o.Num("w"), (int)o.Num("h"), TimeSpan.FromMilliseconds(Math.Clamp(o.Num("ms"), 0, 1L << 40)), o.Base64("thumb")), o.Bool("screen"));
        }
    }

    public void OnShots(JsonObject message)
    {
        lock (_gate)
        {
            if (!_loading) return;
            _answer.AddRange(Parse(message).Select(s => s.Shot));
            if (!message.Bool("end")) return;
            _loading = false;
            _ended = _answer.Count < Page;
            Set(_fresh ? _answer : All.Concat(_answer));
        }
    }

    public void OnNew(JsonObject message)
    {
        // A burst comes in several frames, newest first: by time, then by number, as the phone does.
        lock (_gate)
            if (Wanted)
                Set(Parse(message).Select(s => s.Shot).Concat(All).OrderByDescending(s => s.Taken)
                    .ThenByDescending(s => s.Id.Length).ThenByDescending(s => s.Id, StringComparer.Ordinal));
    }

    public void OnGone(JsonObject message)
    {
        var gone = (message["ids"] as JsonArray ?? []).Select(n => n?.ToString()).ToHashSet();
        lock (_gate) Set(All.Where(s => !gone.Contains(s.Id)));
    }

    public IReadOnlyList<Fetch> WaitingFetches()
    {
        lock (_fetches) return [.. _fetches.Where(f => !f.Result.Task.IsCompleted)];
    }

    public async Task<string> FetchAsync(Shot shot, IProgress<double>? progress, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!Wire.IsId(shot.Id)) throw new ArgumentException("bad shot id");
        var path = Path.Combine(engine.Store.Cache, shot.Id, Names.Clean(shot.Name));
        if (Already(shot) is { } kept)
        {
            progress?.Report(1);
            return kept;
        }
        Fetch fetch;
        lock (_fetches)
        {
            var running = _fetches.Find(f => f.Shot.Id == shot.Id && !f.Cancel.IsCancellationRequested);
            if (running is null)
            {
                if (File.Exists(path) && new FileInfo(path).Length == shot.Size)
                {
                    progress?.Report(1);
                    return path;
                }
                // Nobody remembers which version an old part was made from.
                if (File.Exists(path + ".part")) engine.Store.TryDelete(path + ".part");
                _fetches.Add(running = new Fetch(shot, path, engine.Stopping));
                _ = running.Result.Task.Observe();
            }
            fetch = running;
            fetch.Waiting++;
        }
        if (progress is not null) fetch.Listen(progress);
        engine.Link.Poke();
        engine.Link.Wake();
        engine.Transfers.Pump();
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, engine.Stopping);
            return await fetch.Result.Task.WaitAsync(linked.Token);
        }
        finally
        {
            bool stop;
            lock (_fetches)
            {
                stop = --fetch.Waiting == 0 && !fetch.Result.Task.IsCompleted;
                if (stop || fetch.Result.Task.IsCompleted) _fetches.Remove(fetch);
            }
            // Outside the lock: this may run the download's own code.
            if (stop) fetch.Cancel.Cancel();
        }
    }

    /// <summary>The file it was kept as. Not if that is another version: a cropped photo keeps its id, a new phone counts from 1 again.</summary>
    string? Already(Shot shot) =>
        engine.ItemList.Kept(shot.Id) is { } path && new FileInfo(path) is { Exists: true } file && file.Length == shot.Size ? path : null;

    public async Task<string> KeepAsync(Shot shot, CancellationToken cancel)
    {
        if (Already(shot) is { } first) return first;
        var cached = await FetchAsync(shot, null, cancel);
        await _keeping.WaitAsync(cancel);
        try
        {
            if (Already(shot) is { } other) return other;
            var target = Names.MoveInto(cached, engine.Settings.ReceivedFolder, shot.Name);
            engine.ItemList.Keep(shot.Id, target);
            engine.ItemList.Add(new Entry
            {
                Item = new BarItem
                {
                    Id = shot.Id, Direction = Direction.FromPhone, Kind = Names.Kind(shot.Mime), Name = Path.GetFileName(target),
                    At = DateTimeOffset.Now, State = ItemState.Done, Size = shot.Size, Done = shot.Size, Path = target,
                    Thumb = shot.Thumb.Length > 0 ? shot.Thumb : null,
                },
                Mime = shot.Mime,
            });
            return target;
        }
        finally { _keeping.Release(); }
    }
}
