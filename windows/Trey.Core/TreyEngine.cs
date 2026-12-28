using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json.Nodes;

namespace Trey.Core;

public sealed class TreyEngine : ITrey
{
    const int ClipboardMax = 1 << 20, PictureMax = 3_000_000, RemotePictureMax = 500_000;
    readonly CancellationTokenSource _stop = new();
    readonly ConcurrentDictionary<Task, bool> _running = [];
    readonly Lock _gate = new();
    readonly Timer _debounce;
    readonly AdbServer _adb;
    Task _sending = Task.CompletedTask, _texts = Task.CompletedTask;
    int _checkingLane, _ring;
    volatile bool _slow;
    long _laneChecked, _copies;
    bool _started, _disposed;
    volatile bool _locked;
    /// <summary>The picture on its way to this clipboard. Only the newest.</summary>
    CancellationTokenSource? _incoming;
    string? _incomingId;
    DateTimeOffset _screenTaken;

    public TreyEngine(TreyOptions options)
    {
        Options = options;
        Store = new Store(options.DataFolder);
        Events = new Events(Store);
        Identity = Identity.LoadOrCreate(Store.Root);
        _adb = new AdbServer(options.AdbPort ?? (options.OnlyEndpoints is null || options.Emulators ? 5037 : 0), options.Adb);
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
        Setup = new PhoneSetup(this);
        Phone = new PhoneInfo(Peer is null ? LinkState.Unpaired : LinkState.Searching, Peer?.Name, null, false, Lane.None, false);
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
    public event Action<string, bool>? ClipboardArrived;
    public event Action<PhonePicture>? PictureArrived;
    public event Action<PhoneCode>? CodeArrived;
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

    /// <summary>For texts, one after the other: the phone's clipboard ends with the newest.</summary>
    void InOrder(Func<Task> send)
    {
        lock (_gate)
        {
            var last = _texts;
            _texts = Task.Run(async () =>
            {
                await last;
                try { await send(); }
                catch (Exception e) { Store.Log("text", e); }
            });
        }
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
        Run(async () =>
        {
            // A laptop that only sleeps would never clean up otherwise.
            using var day = new PeriodicTimer(TimeSpan.FromDays(1));
            do Store.Clean(Items.Where(i => i.State != ItemState.Done).Select(i => i.Path).OfType<string>(),
                Transfers.PartialFolder(Settings.ReceivedFolder), id => ItemList.Find(id) is not null);
            while (await day.WaitForNextTickAsync(Stopping));
        });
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
        // The link stays where it was made, whatever lane is shown later.
        _slow = lane == Lane.Remote;
        _laneChecked = 0;
        Lanes.Forget();
        OnStatus(welcome, via, newLink: true);
        SetPhone(p => p with { State = LinkState.Connected, Lane = lane, Trouble = null });
        _screenTaken = default;
        InOrder(async () =>
        {
            await SendWantAsync();
            foreach (var id in ItemList.Owed()) await SendCancelAsync(id);
            foreach (var entry in ItemList.Unfinished())
                if (entry.Item.Kind is ItemKind.Text or ItemKind.Link) await ShareAsync(entry.Item);
        });
        Transfers.Pump();
    }

    void OnStatus(JsonObject status, Target? via, bool newLink)
    {
        lock (_gate)
        {
            if (Peer is not { } peer) return;
            var before = (peer.Name, peer.Port, string.Join(' ', peer.Addresses));
            var name = status.Name();
            if (name.Length > 0) peer.Name = name;
            if (status.Num("port") is > 0 and < 65536) peer.Port = (int)status.Num("port");
            var addresses = (status["addrs"] as JsonArray ?? []).Select(n => n?.ToString())
                .Where(a => IPAddress.TryParse(a, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                .Select(a => $"{a}:{peer.Port}");
            if (via?.Ip is { } connected && !IPAddress.IsLoopback(connected.Address)) addresses = addresses.Prepend(connected.ToString());
            peer.Addresses = [.. addresses.Concat(peer.Addresses).Distinct().Take(8)];
            if (before != (peer.Name, peer.Port, string.Join(' ', peer.Addresses))) Store.Save("peer.json", peer);
        }
        var photos = status.Bool("photos");
        SetPhone(p => p with
        {
            Name = Peer?.Name,
            Battery = status["battery"] is null ? p.Battery : (int)Math.Clamp(status.Num("battery"), 0, 100),
            Charging = status.Bool("charging"),
            HasShots = photos,
            App = status.Text("app", 32) is { Length: > 0 } app ? app : null,
            Lacks = LacksOf(status),
        });
        ShotRoll.Allow(photos, newLink);
    }

    static Lacks LacksOf(JsonObject status)
    {
        var lacks = Lacks.Nothing;
        foreach (var node in status["lacks"] as JsonArray ?? [])
            lacks |= (node is JsonValue v && v.TryGetValue(out string? word) ? word : null) switch
            {
                "bar" => Lacks.Bar,
                "copy" => Lacks.Copy,
                "codes" => Lacks.Codes,
                _ => Lacks.Nothing,
            };
        return lacks;
    }

    internal void OnLinkDown()
    {
        // Nothing copied waits for the phone to come back.
        StopIncoming();
        ShotRoll.LinkDown();
        Transfers.LinkDown();
        SetPhone(p => p with { State = Peer is null ? LinkState.Unpaired : LinkState.Searching, Lane = Lane.None, Rings = false });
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
            case "cancel" when Wire.IsId(id):
                if (id == _incomingId) StopIncoming();
                Stop(id, failedToo: true);
                break;
            case "text" when Wire.IsId(id): OnText(m.Str("text"), m.Str("how"), m.Bool("secret"), id); break;
            case "shots": ShotRoll.OnShots(m); break;
            case "shot.new":
                ShotRoll.OnNew(m);
                OnScreenshot(m);
                break;
            case "code": OnCode(m); break;
            case "ring" when !m.Bool("on"): SetPhone(p => p with { Rings = false }); break;
            case "shot.gone": ShotRoll.OnGone(m); break;
            case "forget": Unpair(); break;
        }
    }

    void OnOffer(JsonObject m, string id)
    {
        var batch = m["batch"] as JsonObject;
        if (ItemList.Cancelled(id, batch?.Str("id"))) { Reply("cancel", id); return; }
        if (Store.IsDone(id)) { Reply("got", id); return; }
        var (size, mtime) = (m.Num("size"), m.Num("mtime"));
        if (size < 0) { Reply("failed", id, "bad"); return; }
        if (m.Str("how") == "copy") { OnCopiedPicture(m, id, size); return; }
        if (ItemList.Find(id) is { } known)
        {
            if (known.Item.Direction != Direction.FromPhone) return;
            if (known.Item.State == ItemState.Failed) Reply("failed", id, known.Item.Why);
            else if (known.Item.State == ItemState.Done) Reply("got", id);
            // The next attempt sees that it is another version and starts over.
            else if (size != known.Item.Size || mtime != known.Mtime) Transfers.Cancel(id);
        }
        else
        {
            var mime = m.Str("mime");
            var thumb = m.Base64("thumb");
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

    void OnText(string text, string how, bool secret, string id)
    {
        if (how == "share")
        {
            if (Store.IsDone(id)) { Reply("got", id); return; }
            var item = TextItem(id, Direction.FromPhone, text);
            ItemList.Add(new Entry { Item = item with { State = ItemState.Done, Done = item.Size } });
            Store.MarkDone(id);
            Reply("got", id);
        }
        else if (how != "copy" || !Settings.TakeClipboard) return;
        StopIncoming();
        Events.Post(() => ClipboardArrived?.Invoke(text, secret));
    }

    void OnCopiedPicture(JsonObject m, string id, long size)
    {
        if (!Settings.TakeClipboard) { Reply("got", id); return; }
        var mime = m.Str("mime");
        if (Names.Kind(mime) != ItemKind.Photo) { Reply("failed", id, "bad"); return; }
        Take(new Shot(id, Names.Clean(m.Str("name")), mime, size, DateTimeOffset.Now, 0, 0, TimeSpan.Zero, m.Base64("thumb")), screenshot: false);
    }

    void OnScreenshot(JsonObject m)
    {
        if (!Settings.TakeScreenshots) return;
        var shot = Core.Shots.Parse(m).Where(s => s.Screenshot && Names.Kind(s.Shot.Mime) == ItemKind.Photo).Select(s => s.Shot).MaxBy(s => s.Taken);
        // A burst comes in several frames, newest first.
        if (shot is null || shot.Taken <= _screenTaken) return;
        _screenTaken = shot.Taken;
        Take(shot, screenshot: true);
    }

    /// <summary>Fetches a picture for this clipboard. A newer one, or newer text, stops it.</summary>
    void Take(Shot shot, bool screenshot)
    {
        var mine = CancellationTokenSource.CreateLinkedTokenSource(Stopping);
        var token = mine.Token;
        var offered = Environment.TickCount64;
        StopIncoming(mine, shot.Id);
        Run(async () =>
        {
            string path;
            try
            {
                path = await ShotRoll.FetchAsync(shot, null, token);
                // It may have been in the cache for days: the cleaning must not take it off the clipboard.
                File.SetCreationTimeUtc(path, DateTime.UtcNow);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Store.Log("picture", e);
                // A why of the protocol, never a message that may name files of this laptop.
                if (!screenshot) Reply("failed", shot.Id, e.Message is "gone" or "full" or "denied" or "unreadable" or "bad" ? e.Message : "unwritable");
                return;
            }
            if (!screenshot) Reply("got", shot.Id);
            Events.Post(() =>
            {
                if (_incoming == mine && (screenshot ? Settings.TakeScreenshots : Settings.TakeClipboard))
                    PictureArrived?.Invoke(new PhonePicture(path, shot.Thumb, screenshot, offered));
            });
        });
    }

    void StopIncoming(CancellationTokenSource? next = null, string? id = null)
    {
        CancellationTokenSource? old;
        lock (_gate) (old, _incoming, _incomingId) = (_incoming, next, id);
        // Outside the lock: this may run the download's own code.
        old?.Cancel();
        old?.Dispose();
    }

    bool CodesWanted => Settings.ShowCodes && !_locked;

    Task SendWantAsync() => Link.SendAsync(new JsonObject { ["t"] = "want", ["codes"] = CodesWanted });

    void OnCode(JsonObject m)
    {
        var digits = m.Str("code");
        if (digits.Length is < 4 or > 8 || !digits.All(char.IsAsciiDigit) || !CodesWanted) return;
        var code = new PhoneCode(digits, m.Text("from", 60), m.Text("app", 60), DateTimeOffset.Now);
        Events.Post(() =>
        {
            if (CodesWanted) CodeArrived?.Invoke(code);
        });
    }

    static JsonObject TextMessage(string id, string text, string how) => new() { ["t"] = "text", ["id"] = id, ["text"] = text, ["how"] = how };

    async Task ShareAsync(BarItem item)
    {
        try { await Link.SendAsync(TextMessage(item.Id, item.Text ?? "", "share")); }
        catch (InvalidDataException) { ItemList.Update(item.Id, i => i with { State = ItemState.Failed, Why = "bad" }); }
    }

    public void SendText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var item = TextItem(NewId("t"), Direction.ToPhone, text);
        // A frame holds 4 MiB and escaping can grow the text several times.
        if (item.Size > ClipboardMax) item = item with { State = ItemState.Failed, Why = "bad" };
        ItemList.Add(new Entry { Item = item });
        Link.Poke();
        Link.Wake();
        if (item.State == ItemState.Waiting && Link.Connected) InOrder(() => ShareAsync(item));
    }

    public void MirrorClipboard(string text)
    {
        if (!Settings.MirrorClipboard || !Link.Connected || string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > ClipboardMax) return;
        Link.Poke();
        Interlocked.Increment(ref _copies);
        InOrder(() => Link.SendAsync(TextMessage(NewId("c"), text, "copy")));
    }

    // Over a slow way a big frame holds the pings back and the link would be taken for dead.
    public int PictureRoom => !Settings.MirrorClipboard || !Link.Connected ? 0 : _slow ? RemotePictureMax : PictureMax;

    public void MirrorPicture(byte[] image)
    {
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], jpeg = [0xFF, 0xD8, 0xFF];
        if (image.Length > PictureRoom) return;
        var mime = image.AsSpan().StartsWith(png) ? "image/png" : image.AsSpan().StartsWith(jpeg) ? "image/jpeg" : null;
        if (mime is null) return;
        var message = new JsonObject { ["t"] = "picture", ["id"] = NewId("c"), ["mime"] = mime, ["data"] = Convert.ToBase64String(image) };
        var copy = Interlocked.Increment(ref _copies);
        Link.Poke();
        // Not sent at all if something newer was copied while it waited.
        InOrder(() => copy == Interlocked.Read(ref _copies) ? Link.SendAsync(message) : Task.CompletedTask);
    }

    public void Locked(bool locked)
    {
        lock (_gate)
        {
            var before = CodesWanted;
            _locked = locked;
            if (before != CodesWanted) InOrder(SendWantAsync);
        }
    }

    public void Ring(bool on)
    {
        if (!Link.Connected) return;
        Link.Poke();
        lock (_gate)
        {
            if (on)
            {
                var ring = ++_ring;
                SetPhone(p => Link.Connected ? p with { Rings = true } : p);
                Run(async () =>
                {
                    await Task.Delay(Options.RingFor, Stopping);
                    lock (_gate)
                        if (ring == _ring) SetPhone(p => p with { Rings = false });
                });
            }
            InOrder(() => Link.SendAsync(new JsonObject { ["t"] = "ring", ["on"] = on }));
        }
    }

    public IPhoneSetup Setup { get; }

    public bool SendSecret(string text)
    {
        if (!Link.Connected || string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > ClipboardMax) return false;
        var message = TextMessage(NewId("c"), text, "copy");
        message["secret"] = true;
        Link.Poke();
        Interlocked.Increment(ref _copies);
        InOrder(() => Link.SendAsync(message));
        return true;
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

    IEnumerable<Source> Files(string path)
    {
        try { return [.. Sources.Expand(path)]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Shows up on the bar as one thing that failed, instead of nothing at all.
            Store.Log("list", e);
            return [new Source(path, "")];
        }
    }

    void Queue(string[] paths)
    {
        try
        {
            var files = paths.SelectMany(Files).ToArray();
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
                    Mime = mime, Dir = dir, Mtime = mtime, BatchN = n + 1, Fresh = true,
                });
                if (ItemList.Cancelled(batch)) return;
                if (n % 100 == 0) Transfers.Pump();
            }
            Transfers.Pump();
        }
        catch (Exception e) { Store.Log("send files", e); }
    }

    /// <summary>Stops one thing, or what is left of a batch, for good: off the bar, partial data gone.</summary>
    void Stop(string id, bool failedToo = false)
    {
        foreach (var item in ItemList.Items.Where(i => (i.Id == id || i.Batch == id)
            && (i.State is ItemState.Waiting or ItemState.Moving || failedToo && i.Id == id && i.State == ItemState.Failed)))
        {
            ItemList.Remove(item.Id);
            Transfers.Cancel(item.Id);
        }
    }

    public void Cancel(string id)
    {
        var these = ItemList.Items.Where(i => i.Id == id || i.Batch == id).ToList();
        // Of a batch more may still come: from the folder being read, from the phone.
        var coming = these.Count > 0 && these[0].Batch == id && these.Count < these[0].BatchOf;
        if (!coming && !these.Any(i => i.State is ItemState.Waiting or ItemState.Moving)) return;
        // Remembered first, so nothing of it comes back.
        ItemList.Owe(id);
        Stop(id);
        Run(() => SendCancelAsync(id));
    }

    internal Task SendCancelAsync(string id) => Link.SendAsync(new JsonObject { ["t"] = "cancel", ["id"] = id });

    public void Retry(string itemId)
    {
        if (ItemList.Find(itemId) is not { Item.State: ItemState.Failed } entry) return;
        if (entry.PartFolder != Settings.ReceivedFolder)
        {
            // The owner chose another folder since: perhaps because the old one was the trouble.
            entry.DeletePartial(Store);
            entry.PartFolder = null;
        }
        ItemList.Update(itemId, i => i with { State = ItemState.Waiting, Why = null, Done = 0 });
        Link.Poke();
        Link.Wake();
        if (entry.Item is { Kind: ItemKind.Text or ItemKind.Link } text) InOrder(() => ShareAsync(text));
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
        ItemList.DropOwed();
        ShotRoll.Forget();
        Lanes.Forget();
        SetPhone(_ => new PhoneInfo(LinkState.Unpaired, null, null, false, Lane.None, false));
        Link.Drop();
        Link.Wake();
        StopIncoming();
        Store.Empty();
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
            var wanted = CodesWanted;
            Settings = settings;
            if (wanted != CodesWanted) InOrder(SendWantAsync);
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
