using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json.Nodes;

namespace Trey.Core;

public sealed class TreyEngine : ITrey
{
    const int ClipboardMax = 1 << 20;
    readonly CancellationTokenSource _stop = new();
    readonly ConcurrentDictionary<Task, bool> _running = [];
    readonly Lock _gate = new();
    readonly Timer _debounce;
    readonly AdbServer _adb;
    Task _sending = Task.CompletedTask;
    int _checkingLane;
    long _laneChecked;
    bool _started, _disposed;

    public TreyEngine(TreyOptions options)
    {
        Options = options;
        Store = new Store(options.DataFolder);
        Events = new Events(Store);
        Identity = Identity.LoadOrCreate(Store.Root);
        _adb = new AdbServer(options.AdbPort ?? (options.OnlyEndpoints is null ? 5037 : 0), options.Adb);
        Net = new Net(Identity, _adb, options.ConnectTimeout);
        var saved = Store.Load<TreySettings>("settings.json");
        Settings = saved is { ReceivedFolder.Length: > 0 } ? saved : new TreySettings { ReceivedFolder = options.DefaultReceivedFolder };
        var peer = Store.Load<Peer>("peer.json");
        Peer = peer is { Pin.Length: 64, Addresses: not null } && peer.Pin.All(char.IsAsciiHexDigitLower) ? peer : null;
        ItemList = new ItemList(this);
        Lanes = new Lanes(this);
        Link = new Link(this);
        Transfers = new Transfers(this);
        ShotRoll = new Shots(this);
        Pairer = new Pairing(this);
        Phone = new PhoneInfo(Peer is null ? LinkState.Unpaired : LinkState.Searching, Peer?.Name, null, false, Lane.None, false);
        Store.Clean(ItemList.Unfinished().Select(e => e.Item.Path).OfType<string>());
        _debounce = new Timer(_ =>
        {
            Lanes.Forget();
            _laneChecked = 0;
            Link.NetworkChanged();
        });
    }

    internal TreyOptions Options { get; }
    internal Store Store { get; }
    internal Events Events { get; }
    internal Identity Identity { get; }
    internal Net Net { get; }
    internal Lanes Lanes { get; }
    internal Link Link { get; }
    internal Transfers Transfers { get; }
    internal Shots ShotRoll { get; }
    internal Pairing Pairer { get; }
    internal ItemList ItemList { get; }
    internal Peer? Peer { get; private set; }
    internal string? Trouble => Phone.Trouble;
    internal CancellationToken Stopping => _stop.Token;

    public PhoneInfo Phone { get; private set; }
    public TreySettings Settings { get; private set; }
    public IReadOnlyList<BarItem> Items => ItemList.Items;
    public IReadOnlyList<Shot> Shots => ShotRoll.All;
    public IReadOnlyList<FoundPhone> Found => Pairer.Found;
    public PairingState Pairing => Pairer.State;
    public string TempFolder => Store.Temp;

    public event Action? PhoneChanged;
    public event Action<BarItem>? ItemChanged;
    public event Action<string>? ItemRemoved;
    public event Action<string>? ClipboardArrived;
    public event Action? ShotsChanged;
    public event Action? FoundChanged;
    public event Action? PairingChanged;
    public event Action? SettingsChanged;

    internal void RaiseItem(BarItem item) => ItemChanged?.Invoke(item);
    internal void RaiseRemoved(string id) => ItemRemoved?.Invoke(id);
    internal void RaiseShots() => ShotsChanged?.Invoke();
    internal void RaiseFound() => FoundChanged?.Invoke();
    internal void RaisePairing() => PairingChanged?.Invoke();

    /// <summary>Background work: tracked for Dispose, never leaves an exception unobserved.</summary>
    internal void Run(Func<Task> work)
    {
        if (_stop.IsCancellationRequested) return;
        var task = Task.Run(async () =>
        {
            try { await work(); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Store.Log("task", e); }
        });
        _running[task] = true;
        task.ContinueWith(t => _running.TryRemove(t, out _), TaskScheduler.Default);
    }

    internal static string NewId(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N");

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed) return;
            _started = true;
        }
        Events.Context = SynchronizationContext.Current;
        NetworkChange.NetworkAddressChanged += OnNetwork;
        NetworkChange.NetworkAvailabilityChanged += OnNetwork;
        Run(() => Link.RunAsync(Stopping));
    }

    void OnNetwork(object? sender, EventArgs e)
    {
        lock (_gate) if (!_disposed) _debounce.Change(Options.Debounce, Timeout.InfiniteTimeSpan);
    }

    public void Nudge()
    {
        _laneChecked = 0;
        Link.Poke();
        Link.Wake();
        Transfers.Warm();
    }

    void SetPhone(Func<PhoneInfo, PhoneInfo> change)
    {
        lock (_gate)
        {
            var next = change(Phone);
            if (next == Phone) return;
            Phone = next;
            Events.Post(() => PhoneChanged?.Invoke());
        }
    }

    internal void SetTrouble(string why) => SetPhone(p => p with { Trouble = why });

    internal JsonObject Open(string purpose) => new()
    {
        ["t"] = "open", ["v"] = 1, ["as"] = purpose, ["name"] = Options.LaptopName, ["app"] = Options.AppVersion,
    };

    internal void OnWelcome(JsonObject welcome, Target via)
    {
        var lane = Net.LaneOf(via, Net.Nics());
        _laneChecked = 0;
        Lanes.Forget();
        OnStatus(welcome, via, newLink: true);
        SetPhone(p => p with { State = LinkState.Connected, Lane = lane, Trouble = null });
        foreach (var id in ItemList.TakeOwed()) Run(() => SendCancelAsync(id));
        foreach (var entry in ItemList.Unfinished())
            if (entry.Item.Kind is ItemKind.Text or ItemKind.Link) SendShare(entry.Item);
        Transfers.Pump();
    }

    void OnStatus(JsonObject status, Target? via, bool newLink)
    {
        lock (_gate)
        {
            if (Peer is not { } peer) return;
            var name = status.Str("name");
            if (name.Length > 0) peer.Name = name;
            if (status.Num("port") is > 0 and < 65536) peer.Port = (int)status.Num("port");
            var addresses = (status["addrs"] as JsonArray ?? []).Select(n => n?.ToString())
                .Where(a => IPAddress.TryParse(a, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                .Select(a => $"{a}:{peer.Port}");
            if (via?.Ip is { } connected && !IPAddress.IsLoopback(connected.Address)) addresses = addresses.Prepend(connected.ToString());
            peer.Addresses = [.. addresses.Concat(peer.Addresses).Distinct().Take(8)];
            Store.Save("peer.json", peer);
        }
        var photos = status.Bool("photos");
        SetPhone(p => p with
        {
            Name = Peer?.Name,
            Battery = status["battery"] is null ? p.Battery : (int)Math.Clamp(status.Num("battery"), 0, 100),
            Charging = status.Bool("charging"),
            HasShots = photos,
        });
        ShotRoll.Allow(photos, newLink);
    }

    internal void OnLinkDown()
    {
        ShotRoll.LinkDown();
        Transfers.LinkDown();
        SetPhone(p => p with { State = Peer is null ? LinkState.Unpaired : LinkState.Searching, Lane = Lane.None });
    }

    /// <summary>Refreshes the lane shown: often while something moves, now and then otherwise.</summary>
    internal void CheckLane()
    {
        var ttl = Transfers.Busy ? Options.LaneTtl : Options.LaneIdleTtl;
        if (_laneChecked != 0 && Environment.TickCount64 - _laneChecked < ttl.TotalMilliseconds) return;
        if (Interlocked.Exchange(ref _checkingLane, 1) == 1) return;
        _laneChecked = Environment.TickCount64;
        Run(async () =>
        {
            try
            {
                var lane = await Lanes.CurrentAsync(Stopping);
                SetPhone(p => p.State == LinkState.Connected ? p with { Lane = lane } : p);
                Transfers.LaneIs(lane);
            }
            finally { _checkingLane = 0; }
        });
    }

    void Reply(string type, string id, string? why = null)
    {
        var message = new JsonObject { ["t"] = type, ["id"] = id };
        if (why is not null) message["why"] = why;
        Run(() => Link.SendAsync(message));
    }

    internal void OnMessage(JsonObject m)
    {
        var t = m.Str("t");
        var id = m.Str("id");
        switch (t)
        {
            case "status": OnStatus(m, null, newLink: false); break;
            case "offer" when Wire.IsId(id): OnOffer(m, id); break;
            case "got" when Wire.IsId(id):
                if (ItemList.Find(id) is not { Item.Direction: Direction.ToPhone }) break;
                ItemList.Update(id, i => i with { State = ItemState.Done, Done = i.Size, BytesPerSecond = 0, Why = null });
                Transfers.Cancel(id);
                break;
            case "failed" when Wire.IsId(id):
                ItemList.Update(id, i => i.State == ItemState.Done ? i : i with { State = ItemState.Failed, Why = m.Str("why"), BytesPerSecond = 0 });
                Transfers.Cancel(id);
                break;
            case "cancel" when Wire.IsId(id): Stop(id, failedToo: true); break;
            case "text" when Wire.IsId(id): OnText(m.Str("text"), m.Str("how"), id); break;
            case "shots": ShotRoll.OnShots(m); break;
            case "shot.new": ShotRoll.OnNew(m); break;
            case "shot.gone": ShotRoll.OnGone(m); break;
            case "forget": Unpair(); break;
        }
    }

    void OnOffer(JsonObject m, string id)
    {
        if (Store.IsDone(id)) { Reply("got", id); return; }
        var (size, mtime) = (m.Num("size"), m.Num("mtime"));
        if (size < 0) { Reply("failed", id, "bad"); return; }
        if (ItemList.Find(id) is { } known)
        {
            if (known.Item.Direction != Direction.FromPhone) return;
            if (known.Item.State == ItemState.Failed) Reply("failed", id, known.Item.Why);
            else if (size != known.Item.Size || mtime != known.Mtime)
            {
                Transfers.Cancel(id);
                DeletePartial(known);
                known.Mtime = mtime;
                ItemList.Update(id, i => i with { Size = size, Done = 0 });
            }
        }
        else
        {
            var mime = m.Str("mime");
            var thumb = m.Base64("thumb");
            var batch = m["batch"] as JsonObject;
            ItemList.Add(new Entry
            {
                Item = new BarItem
                {
                    Id = id, Direction = Direction.FromPhone, Kind = Names.Kind(mime), Name = Names.Clean(m.Str("name")),
                    At = DateTimeOffset.Now, Size = size, Thumb = thumb.Length > 0 ? thumb : null,
                    Batch = batch?.Str("id"), BatchOf = (int)Math.Clamp(batch?.Num("of") ?? 1, 1, 1_000_000),
                },
                Mime = mime, Mtime = mtime, PartFolder = Settings.ReceivedFolder,
                BatchN = (int)(batch?.Num("n") ?? 0),
            });
        }
        Transfers.Pump();
    }

    static ItemKind TextKind(string text) =>
        !text.Any(char.IsWhiteSpace) && Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0
            ? ItemKind.Link : ItemKind.Text;

    static BarItem TextItem(string id, Direction direction, string text)
    {
        var line = text.Trim().Split('\n')[0].Trim();
        return new BarItem
        {
            Id = id, Direction = direction, Kind = TextKind(text.Trim()), Text = text, At = DateTimeOffset.Now,
            Name = line.Length > 80 ? line[..80] : line, Size = Encoding.UTF8.GetByteCount(text),
        };
    }

    void OnText(string text, string how, string id)
    {
        if (how == "share")
        {
            if (Store.IsDone(id)) { Reply("got", id); return; }
            var item = TextItem(id, Direction.FromPhone, text);
            ItemList.Add(new Entry { Item = item with { State = ItemState.Done, Done = item.Size } });
            Store.MarkDone(id);
            Reply("got", id);
        }
        else if (how != "copy") return;
        Events.Post(() => ClipboardArrived?.Invoke(text));
    }

    static JsonObject TextMessage(string id, string text, string how) => new() { ["t"] = "text", ["id"] = id, ["text"] = text, ["how"] = how };

    void SendShare(BarItem item) => Run(async () =>
    {
        try { await Link.SendAsync(TextMessage(item.Id, item.Text ?? "", "share")); }
        catch (InvalidDataException) { ItemList.Update(item.Id, i => i with { State = ItemState.Failed, Why = "bad" }); }
    });

    public void SendText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var item = TextItem(NewId("t"), Direction.ToPhone, text);
        // A frame holds 4 MiB and escaping can grow the text several times.
        if (item.Size > ClipboardMax) item = item with { State = ItemState.Failed, Why = "bad" };
        ItemList.Add(new Entry { Item = item });
        Link.Poke();
        Link.Wake();
        if (item.State == ItemState.Waiting && Link.Connected) SendShare(item);
    }

    public void MirrorClipboard(string text)
    {
        if (!Settings.MirrorClipboard || !Link.Connected || string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > ClipboardMax) return;
        Link.Poke();
        Run(() => Link.SendAsync(TextMessage(NewId("c"), text, "copy")));
    }

    public void SendFiles(IReadOnlyList<string> paths)
    {
        string[] copy = [.. paths];
        lock (_gate)
        {
            if (_disposed) return;
            _sending = _sending.ContinueWith(_ => Queue(copy), TaskScheduler.Default);
        }
        Link.Poke();
        Link.Wake();
    }

    void Queue(string[] paths)
    {
        try
        {
            var files = paths.SelectMany(Sources.Expand).ToArray();
            var batch = NewId("b");
            for (var n = 0; n < files.Length; n++)
            {
                var (path, dir) = files[n];
                long size = 0, mtime = 0;
                string? why = null;
                try
                {
                    var info = new FileInfo(path);
                    size = info.Length;
                    mtime = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { why = "gone"; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = "unreadable"; }
                var mime = Names.Mime(path);
                ItemList.Add(new Entry
                {
                    Item = new BarItem
                    {
                        Id = NewId("p"), Direction = Direction.ToPhone, Kind = Names.Kind(mime), Name = Path.GetFileName(path), Path = path,
                        At = DateTimeOffset.Now, Size = size, Batch = batch, BatchOf = files.Length, Why = why, State = why is null ? ItemState.Waiting : ItemState.Failed,
                    },
                    Mime = mime, Dir = dir, Mtime = mtime, BatchN = n + 1,
                });
            }
            Transfers.Pump();
        }
        catch (Exception e) { Store.Log("send files", e); }
    }

    void DeletePartial(Entry entry)
    {
        if (entry.Item.Direction == Direction.FromPhone && entry.PartFolder is { } folder)
            Store.TryDelete(Path.Combine(Transfers.PartialFolder(folder), entry.Item.Id));
    }

    /// <summary>Stops a thing for good: off the bar, partial data gone.</summary>
    void Discard(string id)
    {
        if (ItemList.Remove(id) is not { } entry) return;
        Transfers.Cancel(id);
        if (entry.Item.Direction == Direction.FromPhone) Store.MarkDone(id);
        // The running download may hold the file for a moment; it is opened with delete sharing.
        DeletePartial(entry);
    }

    /// <summary>One thing, or what is left of a batch.</summary>
    bool Stop(string id, bool failedToo = false)
    {
        var these = ItemList.Items.Where(i => (i.Id == id || i.Batch == id)
            && (i.State is ItemState.Waiting or ItemState.Moving || failedToo && i.Id == id && i.State == ItemState.Failed)).ToList();
        foreach (var item in these) Discard(item.Id);
        return these.Count > 0;
    }

    public void Cancel(string id)
    {
        if (Stop(id)) Run(() => SendCancelAsync(id));
    }

    /// <summary>Later, if the phone is away now.</summary>
    internal async Task SendCancelAsync(string id)
    {
        if (!await Link.SendAsync(new JsonObject { ["t"] = "cancel", ["id"] = id })) ItemList.Owe(id);
    }

    public void Retry(string itemId)
    {
        if (ItemList.Find(itemId) is not { Item.State: ItemState.Failed }) return;
        ItemList.Update(itemId, i => i with { State = ItemState.Waiting, Why = null, Done = 0 });
        Link.Poke();
        Link.Wake();
        if (ItemList.Find(itemId)?.Item is { Kind: ItemKind.Text or ItemKind.Link } text) SendShare(text);
        Transfers.Pump();
    }

    public void Remove(string id)
    {
        Cancel(id);
        foreach (var item in ItemList.Items.Where(i => i.Id == id || i.Batch == id)) ItemList.Remove(item.Id);
    }

    public void LoadMoreShots()
    {
        Link.Poke();
        ShotRoll.More();
    }

    public Task<string> FetchAsync(Shot shot, IProgress<double>? progress = null, CancellationToken cancel = default) =>
        ShotRoll.FetchAsync(shot, progress, cancel);

    public Task<string> KeepAsync(Shot shot, CancellationToken cancel = default) => ShotRoll.KeepAsync(shot, cancel);

    public void StartFinding() => Pairer.StartFinding();
    public void StopFinding() => Pairer.StopFinding();
    public void Pair(FoundPhone phone) => Pairer.Pair(phone);
    public void PairAddress(string address) => Pairer.PairAddress(address);
    public void AnswerPairing(bool yes) => Pairer.Answer(yes);

    internal void OnPaired(string pin, string name, Target via, Action done)
    {
        lock (_gate)
        {
            Peer = new Peer { Pin = pin, Name = name, Port = via.Port };
            if (via.Ip is { } ip) Peer.Addresses.Add(ip.ToString());
            Store.Save("peer.json", Peer);
        }
        ShotRoll.Forget();
        Lanes.Forget();
        SetPhone(_ => new PhoneInfo(LinkState.Searching, name, null, false, Lane.None, false));
        done();
        Link.Drop();
        Link.Wake();
    }

    void Unpair()
    {
        lock (_gate)
        {
            Peer = null;
            Store.Delete("peer.json");
        }
        ItemList.TakeOwed();
        ShotRoll.Forget();
        Lanes.Forget();
        SetPhone(_ => new PhoneInfo(LinkState.Unpaired, null, null, false, Lane.None, false));
        Link.Drop();
        Link.Wake();
    }

    public void Forget()
    {
        if (Peer is null) return;
        Run(async () =>
        {
            await Link.SendAsync(new JsonObject { ["t"] = "forget" });
            Unpair();
        });
        Pairer.Reset();
    }

    public void Update(TreySettings settings)
    {
        lock (_gate)
        {
            if (settings == Settings || string.IsNullOrWhiteSpace(settings.ReceivedFolder)) return;
            Settings = settings;
            Store.Save("settings.json", settings);
        }
        ShotRoll.Allow(Phone.HasShots, newLink: false);
        Events.Post(() => SettingsChanged?.Invoke());
    }

    public async ValueTask DisposeAsync()
    {
        Task sending;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            sending = _sending;
        }
        NetworkChange.NetworkAddressChanged -= OnNetwork;
        NetworkChange.NetworkAvailabilityChanged -= OnNetwork;
        await _debounce.DisposeAsync();
        try { await sending.WaitAsync(TimeSpan.FromMilliseconds(500)); } catch (TimeoutException) { }
        await _stop.CancelAsync();
        Transfers.DropSpare();
        try { await Task.WhenAll(_running.Keys).WaitAsync(TimeSpan.FromSeconds(1)); }
        catch (TimeoutException) { Store.Log("slow stop"); }
        ItemList.Save();
        _adb.Dispose();
        Identity.Dispose();
    }
}
