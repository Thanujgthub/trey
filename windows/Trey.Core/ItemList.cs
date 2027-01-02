namespace Trey.Core;

/// <summary>A bar item and what the engine needs to finish it.</summary>
internal sealed class Entry
{
    public required BarItem Item { get; set; }
    public string Mime { get; set; } = "";
    public string Dir { get; set; } = "";
    public long Mtime { get; set; }
    public bool Inbox { get; set; }
    // Deliberately transient. A resumed download must never overwrite a later clipboard.
    internal long? CaptureAt;
    internal CancellationToken CaptureLink;
    public int BatchN { get; set; }

    /// <summary>Received folder the partial file was started in.</summary>
    public string? PartFolder { get; set; }

    internal long Raised;
    internal Pace Pace = new();

    /// <summary>Nothing of it went to the phone yet: it may still change and keep its id.</summary>
    internal bool Fresh;

    /// <summary>How often the source changed while it was sent.</summary>
    internal int Changes;

    /// <summary>What arrived of a file that is not complete.</summary>
    public void DeletePartial(Store store)
    {
        if (Item is { Direction: Direction.FromPhone, State: not ItemState.Done } && PartFolder is { } folder)
            store.TryDelete(Path.Combine(Transfers.PartialFolder(folder), Item.Id + ".part"));
    }
}

internal sealed record PendingFiles(string Batch, string[] Paths, string? PeerPin);

internal sealed class ItemsFile
{
    public List<PendingFiles> Pending { get; set; } = [];
    public List<Entry> Items { get; set; } = [];

    /// <summary>Shot id to the file it was kept as, oldest first.</summary>
    public OrderedDictionary<string, string> Kept { get; set; } = [];

    /// <summary>Things and batches the owner stopped. Told again after every welcome: nobody knows whether the phone heard it.</summary>
    public List<string> Owed { get; set; } = [];
}

/// <summary>The bar's items, newest first, saved to items.json.</summary>
internal sealed class ItemList
{
    // The newest thing is always kept, however many files it is.
    const int ThingsKept = 60, FilesKept = 3000, KeptKept = 500, OwedKept = 100;
    readonly TreyEngine _engine;
    readonly Lock _gate = new(), _writing = new();
    readonly List<Entry> _entries;
    readonly List<PendingFiles> _pending;
    string? _owner;
    readonly Dictionary<string, Entry> _byId = [];
    readonly OrderedDictionary<string, string> _kept;
    readonly List<string> _owed;
    IReadOnlyList<BarItem>? _snapshot;
    int _saving;

    public ItemList(TreyEngine engine)
    {
        _engine = engine;
        _owner = engine.Peer?.Pin;
        var file = engine.Store.Load<ItemsFile>("items.json") ?? new ItemsFile();
        _pending = [.. (file.Pending ?? []).Where(p => p.PeerPin is null || p.PeerPin == engine.Peer?.Pin)];
        _kept = file.Kept ?? [];
        _owed = file.Owed ?? [];
        // Killed before items.json said so: that one is in its place already, it must not come twice.
        bool Arrived(BarItem i) => i.Direction == Direction.FromPhone && i.State is ItemState.Waiting or ItemState.Moving && engine.Store.IsDone(i.Id);
        _entries = [.. (file.Items ?? []).Where(e => e?.Item is { Id: not null, Name: not null } i && Wire.IsId(i.Id) && !Arrived(i) && _byId.TryAdd(i.Id, e))];
        foreach (var e in _entries.ToArray())
        {
            if (e.Item.PeerPin is { } pin && pin != engine.Peer?.Pin && e.Item.State != ItemState.Done)
            {
                Drop(e);
                continue;
            }
            var state = e.Item.State == ItemState.Moving ? ItemState.Waiting : e.Item.State;
            e.Item = e.Item with { PeerPin = e.Item.PeerPin ?? engine.Peer?.Pin, State = state, BytesPerSecond = 0, Thumb = LoadThumb(e.Item.Id) };
        }
    }

    public PendingFiles[] Pending { get { lock (_gate) return [.. _pending]; } }

    public void Enqueue(PendingFiles send)
    {
        lock (_gate) _pending.Add(send);
        Changed();
    }
    public bool PendingSend(PendingFiles send) { lock (_gate) return _pending.Contains(send); }
    public void Expanded(PendingFiles send)
    {
        lock (_gate) _pending.Remove(send);
        Changed();
    }

    public void SwitchPeer(string? pin)
    {
        lock (_gate)
        {
            var previous = _owner;
            _owner = pin;
            if (previous is not null)
            {
                _pending.Clear();
                _owed.Clear();
                _kept.Clear();
                foreach (var e in _entries.Where(e => e.Item.State != ItemState.Done).ToArray()) Drop(e);
            }
            else if (pin is not null)
            {
                foreach (var e in _entries.Where(e => e.Item.PeerPin is null))
                    e.Item = e.Item with { PeerPin = pin };
                _snapshot = null;
            }
        }
        Changed();
    }

    /// <summary>Drops what belonged to a phone that is gone. Received files stay where they are.</summary>
    public void Vacate()
    {
        lock (_gate)
        {
            foreach (var e in _entries.Where(e => e.Item.PeerPin is not null || e.Item.State == ItemState.Done).ToArray()) Drop(e);
            _kept.Clear();
        }
        Changed();
    }

    public void Pin(string id, bool pinned)
    {
        lock (_gate)
        {
            var thing = _byId.GetValueOrDefault(id)?.Item.Thing ?? id;
            var group = _entries.Where(e => e.Item.Thing == thing).ToArray();
            if (group.Length == 0 || group.All(e => e.Item.Pinned == pinned)) return;
            if (pinned && _entries.Where(e => e.Item.Pinned).Select(e => e.Item.Thing).Distinct().Count() >= 4) return;
            foreach (var e in group)
            {
                e.Item = e.Item with { Pinned = pinned };
                Raise(e);
            }
            _snapshot = null;
        }
        Changed();
    }

    static bool Finished(Entry e) => e.Item.State is ItemState.Done or ItemState.Failed;
    string ThumbPath(string id) => Path.Combine(_engine.Store.Thumbs, id + ".jpg");

    byte[]? LoadThumb(string id)
    {
        try { return File.Exists(ThumbPath(id)) ? File.ReadAllBytes(ThumbPath(id)) : null; }
        catch (IOException) { return null; }
    }

    public IReadOnlyList<BarItem> Items
    {
        get { lock (_gate) return _snapshot ??= [.. _entries.Select(e => e.Item)]; }
    }

    public Entry? Find(string id)
    {
        lock (_gate) return _byId.GetValueOrDefault(id);
    }

    /// <summary>Oldest first.</summary>
    public List<Entry> Unfinished()
    {
        lock (_gate) return [.. _entries.Where(e => !Finished(e)).Reverse()];
    }

    /// <summary>The oldest unfinished one that fits. Copies nothing: with thousands waiting this is asked for each of them.</summary>
    public Entry? Next(Predicate<Entry> fits)
    {
        lock (_gate) return _entries.FindLast(e => !Finished(e) && fits(e));
    }

    /// <summary>How many unfinished ones fit, counted up to <paramref name="most"/>.</summary>
    public int Count(Predicate<Entry> fits, int most)
    {
        lock (_gate) return _entries.Where(e => !Finished(e) && fits(e)).Take(most).Count();
    }

    public string? Kept(string shotId) { lock (_gate) return _kept.GetValueOrDefault(shotId); }

    public void Keep(string shotId, string path)
    {
        lock (_gate)
        {
            _kept.Remove(shotId);
            _kept[shotId] = path;
            while (_kept.Count > KeptKept) _kept.RemoveAt(0);
        }
        Changed();
    }

    public void Owe(string cancelled)
    {
        lock (_gate)
        {
            _owed.Add(cancelled);
            if (_owed.Count > OwedKept) _owed.RemoveAt(0);
        }
        Changed();
    }

    public string[] Owed() { lock (_gate) return [.. _owed]; }

    /// <summary>The owner stopped this thing or its batch.</summary>
    public bool Cancelled(string id, string? batch = null)
    {
        lock (_gate) return _owed.Contains(id) || batch is not null && _owed.Contains(batch);
    }

    // A changing source needs a new id. A simultaneous Forget must see either the
    // old entry or its replacement, never a gap that could recreate an old send.
    public bool Replace(Entry old, Entry next)
    {
        lock (_gate)
        {
            if (Find(old.Item.Id) != old || old.Item.PeerPin != _owner) return false;
            Drop(old);
            Owe(old.Item.Id);
            Add(next);
            return true;
        }
    }

    public void Add(Entry entry)
    {
        if (Cancelled(entry.Item.Id, entry.Item.Batch)) return;
        if (entry.Item.Thumb is { } thumb)
        {
            try { File.WriteAllBytes(ThumbPath(entry.Item.Id), thumb); }
            catch (IOException e) { _engine.Store.Log("thumb", e); }
        }
        lock (_gate)
        {
            if (entry.Item.PeerPin is { } pin && pin != _owner) return;
            entry.Item = entry.Item with { PeerPin = _owner };
            // Stopped a moment ago.
            if (Cancelled(entry.Item.Id, entry.Item.Batch)) { _engine.Store.TryDelete(ThumbPath(entry.Item.Id)); return; }
            if (_byId.TryGetValue(entry.Item.Id, out var same)) _entries.Remove(same);
            if (entry.Item.Batch is { } batch && _entries.Find(e => e.Item.Batch == batch) is { } mate)
            {
                entry.Pace = mate.Pace;
                if (mate.Item.Pinned && mate.Item.Thing == entry.Item.Thing) entry.Item = entry.Item with { Pinned = true };
            }
            _byId[entry.Item.Id] = entry;
            _entries.Insert(0, entry);
            _snapshot = null;
            Raise(entry);
        }
        Changed();
    }

    /// <summary>Progress goes out at most 15 times a second; a change of state always does.</summary>
    public void Update(string id, Func<BarItem, BarItem> change, bool progress = false)
    {
        lock (_gate)
        {
            if (_byId.GetValueOrDefault(id) is not { } entry) return;
            var next = change(entry.Item);
            if (next == entry.Item) return;
            var stateChanged = next.State != entry.Item.State;
            entry.Item = next;
            _snapshot = null;
            if (!progress || stateChanged || Environment.TickCount64 - entry.Raised >= 67) Raise(entry);
            if (progress && !stateChanged) return;
        }
        Changed();
    }

    // Called under the lock so events leave in the order things happened.
    void Raise(Entry entry)
    {
        entry.Raised = Environment.TickCount64;
        var item = entry.Item;
        _engine.Events.Post(() => _engine.RaiseItem(item));
    }

    public Entry? Remove(string id)
    {
        Entry? gone;
        lock (_gate)
        {
            gone = _byId.GetValueOrDefault(id);
            if (gone is null) return null;
            Drop(gone);
        }
        Changed();
        return gone;
    }

    void Drop(Entry entry)
    {
        var id = entry.Item.Id;
        _entries.Remove(entry);
        _byId.Remove(id);
        _snapshot = null;
        if (entry.Item.Thumb is not null) _engine.Store.TryDelete(ThumbPath(id));
        // The running download may hold the file for a moment; it is opened with delete sharing.
        entry.DeletePartial(_engine.Store);
        _engine.Events.Post(() => _engine.RaiseRemoved(id));
    }

    /// <summary>Drops the oldest things, whole ones only. Thousands of files push out other big batches, not single photos.</summary>
    void Trim()
    {
        var older = _entries.GroupBy(e => e.Item.Thing).Where(g => g.All(Finished)).Skip(1).ToArray();
        var things = older.Count(g => g.Any(e => e.Item.Pinned));
        var files = 0;
        foreach (var thing in older.Where(g => !g.Any(e => e.Item.Pinned)).Select(g => g.ToArray()))
            if (things < ThingsKept - 1 && files + thing.Length <= FilesKept) (things, files) = (things + 1, files + thing.Length);
            else foreach (var entry in thing) Drop(entry);
    }

    void Changed()
    {
        if (Interlocked.Exchange(ref _saving, 1) == 0)
            _engine.Run(async () =>
            {
                // Thousands of waiting files make the list big: write it less often then.
                await Task.Delay(Math.Clamp(Items.Count, 100, 2000), _engine.Stopping);
                Save();
            });
    }

    public void Save()
    {
        Interlocked.Exchange(ref _saving, 0);
        // One after the other, so the newest is written last. Not under _gate: the bar reads the list all the time.
        lock (_writing)
        {
            ItemsFile now;
            lock (_gate)
            {
                Trim();
                now = new ItemsFile { Pending = [.. _pending], Items = [.. _entries], Kept = new(_kept), Owed = [.. _owed] };
            }
            _engine.Store.Save("items.json", now);
        }
    }
}
