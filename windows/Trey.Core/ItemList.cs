using System.Text.Json;

namespace Trey.Core;

/// <summary>A bar item and what the engine needs to finish it.</summary>
internal sealed class Entry
{
    public required BarItem Item { get; set; }
    public string Mime { get; set; } = "";
    public string Dir { get; set; } = "";
    public long Mtime { get; set; }
    public int BatchN { get; set; }

    /// <summary>Received folder the partial file was started in.</summary>
    public string? PartFolder { get; set; }

    internal long Raised;
    internal Pace Pace = new();
}

internal sealed class ItemsFile
{
    public List<Entry> Items { get; set; } = [];

    /// <summary>Shot id to the file it was kept as.</summary>
    public Dictionary<string, string> Kept { get; set; } = [];

    /// <summary>Cancels the phone has not heard yet.</summary>
    public List<string> Owed { get; set; } = [];
}

/// <summary>The bar's items, newest first, saved to items.json.</summary>
internal sealed class ItemList
{
    // The newest thing is always kept, however many files it is.
    const int ThingsKept = 60, FilesKept = 3000;
    readonly TreyEngine _engine;
    readonly Lock _gate = new();
    readonly List<Entry> _entries;
    readonly Dictionary<string, string> _kept;
    readonly List<string> _owed;
    IReadOnlyList<BarItem>? _snapshot;
    int _saving;

    public ItemList(TreyEngine engine)
    {
        _engine = engine;
        var file = engine.Store.Load<ItemsFile>("items.json") ?? new ItemsFile();
        _kept = file.Kept ?? [];
        _owed = file.Owed ?? [];
        _entries = [.. (file.Items ?? []).Where(e => e?.Item is { Id: not null, Name: not null } i && Wire.IsId(i.Id))];
        foreach (var e in _entries)
        {
            var state = e.Item.State == ItemState.Moving ? ItemState.Waiting : e.Item.State;
            e.Item = e.Item with { State = state, BytesPerSecond = 0, Thumb = LoadThumb(e.Item.Id) };
        }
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
        lock (_gate) return _entries.Find(e => e.Item.Id == id);
    }

    /// <summary>Oldest first.</summary>
    public List<Entry> Unfinished()
    {
        lock (_gate) return [.. _entries.Where(e => !Finished(e)).Reverse()];
    }

    public string? Kept(string shotId) { lock (_gate) return _kept.GetValueOrDefault(shotId); }

    public void Keep(string shotId, string path)
    {
        lock (_gate)
        {
            _kept[shotId] = path;
            while (_kept.Count > 500) _kept.Remove(_kept.Keys.First());
        }
        Changed();
    }

    public void Owe(string cancelled)
    {
        lock (_gate)
        {
            _owed.Add(cancelled);
            if (_owed.Count > 500) _owed.RemoveAt(0);
        }
        Changed();
    }

    public string[] TakeOwed()
    {
        string[] all;
        lock (_gate)
        {
            if (_owed.Count == 0) return [];
            all = [.. _owed];
            _owed.Clear();
        }
        Changed();
        return all;
    }

    public void Add(Entry entry)
    {
        if (entry.Item.Thumb is { } thumb)
        {
            try { File.WriteAllBytes(ThumbPath(entry.Item.Id), thumb); }
            catch (IOException e) { _engine.Store.Log("thumb", e); }
        }
        lock (_gate)
        {
            _entries.RemoveAll(e => e.Item.Id == entry.Item.Id);
            if (entry.Item.Batch is { } batch && _entries.Find(e => e.Item.Batch == batch) is { } mate) entry.Pace = mate.Pace;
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
            if (_entries.Find(e => e.Item.Id == id) is not { } entry) return;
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
            gone = _entries.Find(e => e.Item.Id == id);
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
        _snapshot = null;
        if (entry.Item.Thumb is not null) _engine.Store.TryDelete(ThumbPath(id));
        _engine.Events.Post(() => _engine.RaiseRemoved(id));
    }

    /// <summary>Drops the oldest things, whole ones only. Thousands of files push out other big batches, not single photos.</summary>
    void Trim()
    {
        var (things, files) = (0, 0);
        foreach (var thing in _entries.GroupBy(e => e.Item.Thing).Where(g => g.All(Finished)).Skip(1).Select(g => g.ToArray()).ToArray())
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
        lock (_gate)
        {
            Trim();
            var file = new ItemsFile
            {
                Kept = _kept,
                Owed = _owed,
                Items = [.. _entries.Select(e => new Entry
                {
                    Item = e.Item with { Thumb = null }, Mime = e.Mime, Dir = e.Dir, Mtime = e.Mtime,
                    BatchN = e.BatchN, PartFolder = e.PartFolder,
                })],
            };
            _engine.Store.SaveBytes("items.json", JsonSerializer.SerializeToUtf8Bytes(file));
        }
    }
}
