using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json.Nodes;

namespace Trey.Core;

public sealed partial class TreyEngine : ITrey
{
    const int ClipboardMax = 1 << 20, PictureMax = 3_000_000, RemotePictureMax = 500_000;
    readonly CancellationTokenSource _stop = new();
    readonly ConcurrentDictionary<Task, bool> _running = [];
    readonly Lock _gate = new();
    readonly Timer _debounce;
    readonly AdbServer _adb;
    readonly bool _ownsAdb;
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

    public TreyEngine(TreyOptions options) : this(options, null) { }

    internal TreyEngine(TreyOptions options, AdbServer? adb)
    {
        Options = options;
        Store = new Store(options.DataFolder);
        Events = new Events(Store);
        Identity = Identity.LoadOrCreate(Store.Root);
        _ownsAdb = adb is null;
        _adb = adb ?? new AdbServer(options.AdbPort ?? (options.OnlyEndpoints is null || options.Emulators ? 5037 : 0), options.Adb);
        Net = new Net(Identity, _adb, options.ConnectTimeout, options.Emulators);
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
        _quietTimer = new Timer(_ => QuietElapsed());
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

    /// <summary>A further phone's folders, by its id and by its name: unfinished files may lie in either.</summary>
    internal Func<string[]>? OwnFolders { get; set; }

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
    internal void InOrder(Func<Task> send)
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
            Events.Context = SynchronizationContext.Current;
            _started = true;
            foreach (var send in ItemList.Pending) Schedule(send);
        }
        NetworkChange.NetworkAddressChanged += OnNetwork;
        NetworkChange.NetworkAvailabilityChanged += OnNetwork;
        Run(() => Link.RunAsync(Stopping));
        Run(async () =>
        {
            // A laptop that only sleeps would never clean up otherwise.
            using var day = new PeriodicTimer(TimeSpan.FromDays(1));
            do
                foreach (var received in (OwnFolders?.Invoke() ?? []).Append(Settings.ReceivedFolder).Distinct(StringComparer.OrdinalIgnoreCase))
                    Store.Clean(Items.Where(i => i.Pinned || i.State != ItemState.Done).Select(i => i.Path).OfType<string>()
                            .Concat(ItemList.Pending.SelectMany(p => p.Paths))
                            // A long video over a slow link takes longer than what is new is spared.
                            .Concat(ShotRoll.WaitingFetches().Select(f => f.Partial)),
                        Transfers.PartialFolder(received), id => ItemList.Find(id) is { Item.State: not ItemState.Done });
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
        Link.ResetSearch();
        Link.Poke();
        Link.Wake();
        if (Link.Fresh) Transfers.Warm();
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

    internal JsonObject Open(string purpose)
    {
        var open = new JsonObject
        {
            ["t"] = "open", ["v"] = 1, ["as"] = purpose, ["name"] = Options.LaptopName, ["app"] = Options.AppVersion,
        };
        if (purpose == "link") open["features"] = new JsonArray([.. Features.Select(f => JsonValue.Create(f))]);
        return open;
    }

    internal void OnWelcome(JsonObject welcome, Target via, string pin)
    {
        lock (_gate)
        {
            if (Peer?.Pin != pin || _disposed) return;
            Welcome(welcome, via);
        }
    }

    void Welcome(JsonObject welcome, Target via)
    {
        var lane = Net.LaneOf(via, Net.Nics());
        // The link stays where it was made, whatever lane is shown later.
        _slow = lane == Lane.Remote;
        _laneChecked = 0;
        Lanes.Seed(via);
        OnStatus(welcome, via, newLink: true);
        SetPhone(p => p with { State = LinkState.Connected, Lane = lane, Trouble = null });
        CheckLane();
        _screenTaken = default;
        var lifetime = Link.Lifetime;
        var replay = ItemList.Unfinished().Where(e => e.Item.Kind is ItemKind.Text or ItemKind.Link).ToArray();
        InOrder(async () =>
        {
            if (lifetime.IsCancellationRequested) return;
            await SendWantAsync();
            foreach (var id in ItemList.Owed()) await SendCancelAsync(id, lifetime);
            foreach (var entry in replay) await ShareAsync(entry, lifetime);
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
            var live = (status["addrs"] as JsonArray ?? []).Select(n => n?.ToString())
                .Select(a => IPAddress.TryParse(a, out var ip) ? ip : null).OfType<IPAddress>()
                .Where(ip => ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip) && !ip.Equals(IPAddress.Any))
                .Distinct().Take(32).Select(ip => new IPEndPoint(ip, peer.Port)).ToArray();
            var changed = !live.ToHashSet().SetEquals(peer.LiveAddresses);
            peer.LiveAddresses = live;
            if (!newLink && changed)
            {
                Lanes.Forget();
                _laneChecked = 0;
                Transfers.AddressesChanged(peer);
                CheckLane();
            }
            var addresses = live.Select(a => a.ToString());
            if (via?.Ip is { } connected && !IPAddress.IsLoopback(connected.Address)) addresses = addresses.Prepend(connected.ToString());
            peer.Addresses = [.. addresses.Concat(peer.Addresses).Distinct().Take(8)];
            if (before != (peer.Name, peer.Port, string.Join(' ', peer.Addresses))) Store.Save("peer.json", peer);
        }
        var photos = status.Bool("photos");
        var features = !newLink && status["features"] is null ? Phone.Features : ReadFeatures(status);
        if (!features.Contains("media-lock")) _reported = null;
        var gainedInbox = !newLink && !Phone.Supports("text-inbox") && features.Contains("text-inbox");
        var quiet = Math.Clamp(status.Num("quietForMs"), 0, int.MaxValue);
        _quietUntil = quiet == 0 ? 0 : Environment.TickCount64 + quiet;
        _quietTimer.Change(quiet > 0 ? quiet : Timeout.Infinite, Timeout.Infinite);
        SetPhone(p => p with
        {
            Name = Peer?.Name,
            Battery = status["battery"] is null ? p.Battery : (int)Math.Clamp(status.Num("battery"), 0, 100),
            Charging = status.Bool("charging"),
            HasShots = photos,
            // A status names only what changed. A phone that never said it is an old one.
            App = status.Text("app", 32) is { Length: > 0 } app ? app : newLink ? null : p.App,
            Lacks = LacksOf(status), Features = features, QuietForMs = quiet,
            Call = features.Contains("call-state") ? p.Call : null,
            InCall = features.Contains("call-state") && p.InCall,
        });
        ShotRoll.Allow(photos, newLink);
        if (gainedInbox)
        {
            var lifetime = Link.Lifetime;
            foreach (var entry in ItemList.Unfinished().Where(e => e.Inbox)) InOrder(() => ShareAsync(entry, lifetime));
        }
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
        lock (_gate)
        {
            _reported = null;
            _quietUntil = 0;
            _mirrored = _received = null;
            if (Peer is { } peer) peer.LiveAddresses = [];
            SetPhone(p => p with
            {
                State = Peer is null ? LinkState.Unpaired : LinkState.Searching, Lane = Lane.None, Rings = false,
                Call = null, InCall = false, QuietForMs = 0, Features = new HashSet<string>(),
            });
        }
    }

    /// <summary>Refreshes the lane shown: often while something moves, now and then otherwise.</summary>
    internal void CheckLane()
    {
        var ttl = Transfers.Busy ? Options.LaneTtl : Options.LaneIdleTtl;
        if (_laneChecked != 0 && Environment.TickCount64 - _laneChecked < ttl.TotalMilliseconds) return;
        if (Interlocked.Exchange(ref _checkingLane, 1) == 1) return;
        _laneChecked = Environment.TickCount64;
        var lifetime = Link.Lifetime;
        Run(async () =>
        {
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, Stopping);
                var lane = await Lanes.CurrentAsync(linked.Token);
                if (linked.IsCancellationRequested || _laneChecked == 0) return;
                SetPhone(p => p.State == LinkState.Connected ? p with { Lane = lane } : p);
                Transfers.LaneIs(lane);
            }
            finally
            {
                Interlocked.Exchange(ref _checkingLane, 0);
                if (_laneChecked == 0 && Link.Connected && !Stopping.IsCancellationRequested) CheckLane();
            }
        });
    }

    void Reply(string type, string id, string? why = null)
    {
        var message = new JsonObject { ["t"] = type, ["id"] = id };
        if (why is not null) message["why"] = why;
        var lifetime = Link.Lifetime;
        Run(() => Link.SendAsync(message, lifetime));
    }

    internal void OnMessage(JsonObject m, string pin)
    {
        lock (_gate)
            if (!_disposed && Peer?.Pin == pin) OnMessage(m);
    }

    internal void OnMessage(JsonObject m)
    {
        var t = m.Str("t");
        var id = m.Str("id");
        switch (t)
        {
            case "clipboard.result": PullResult(m, id); break;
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
            case "text" when Wire.IsId(id): OnText(m.Str("text"), m.Str("how"), m.Bool("secret"), id, m.Bool("old")); break;
            case "link.open" when Wire.IsId(id) && Phone.Supports("link-open"): OnOpenLink(id, m.Str("url")); break;
            case "call" when Phone.Supports("call-state"):
                var on = m.Bool("on");
                SetPhone(p => p with
                {
                    Call = on ? new PhoneCall(m.Text("from", 120), m.Text("app", 60), DateTimeOffset.Now) : null,
                    InCall = on || m.Bool("active"),
                });
                break;
            case "laptop.cmd" when Phone.Supports("media-lock"): OnCommand(m.Str("do")); break;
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
        if (batch is not null && !Wire.IsId(batch.Str("id"))) batch = null;
        if (ItemList.Cancelled(id, batch?.Str("id"))) { Reply("cancel", id); return; }
        if (Store.IsDone(id)) { Reply("got", id); return; }
        var (size, mtime) = (m.Num("size"), m.Num("mtime"));
        if (size < 0) { Reply("failed", id, "bad"); return; }
        if (m.Str("how") == "copy") { OnCopiedPicture(m, id, size); return; }
        if (ItemList.Find(id) is { } known && known.Item.PeerPin == Peer?.Pin)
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
            var capture = m.Str("how") == "capture";
            if (capture && (!Phone.Supports("capture-clipboard") || Names.Kind(mime) != ItemKind.Photo && mime != "application/pdf"))
            {
                Reply("failed", id, "bad");
                return;
            }
            var paste = capture && m.Bool("paste") && !_locked &&
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - mtime is >= -120_000 and <= 120_000;
            var thumb = m.Base64("thumb");
            ItemList.Add(new Entry
            {
                Item = new BarItem
                {
                    Id = id, Direction = Direction.FromPhone, Kind = Names.Kind(mime), Name = Names.Clean(m.Str("name")),
                    At = DateTimeOffset.Now, Size = size, Thumb = thumb.Length > 0 ? thumb : null,
                    Batch = batch?.Str("id"), BatchOf = (int)Math.Clamp(batch?.Num("of") ?? 1, 1, 1_000_000),
                },
                CaptureAt = paste ? Environment.TickCount64 : null, CaptureLink = Link.Lifetime,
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

    internal int RelayPictureLimit => !Link.Connected ? 0 : _slow ? RemotePictureMax : PictureMax;
    internal event Action<string, bool, bool>? TextArrived;
    internal Func<bool>? ClipboardAllowed { get; set; }

    void OnText(string text, string how, bool secret, string id, bool old)
    {
        bool isShare = how == "share";
        if (how is "share" or "inbox")
        {
            if (secret || how == "inbox" && (!Phone.Supports("text-inbox") || Encoding.UTF8.GetByteCount(text) > NoteMax))
            {
                Reply("failed", id, "bad");
                return;
            }
            if (Store.IsDone(id)) { Reply("got", id); return; }
            var item = TextItem(id, Direction.FromPhone, text);
            ItemList.Add(new Entry { Item = item with { State = ItemState.Done, Done = item.Size }, Inbox = how == "inbox" });
            if (how == "inbox") ItemList.Save();
            Store.MarkDone(id);
            Reply("got", id);
            if (how == "inbox" || old) return;
        }
        else if (how != "copy" || !Settings.TakeClipboard) return;
        if (ClipboardAllowed?.Invoke() == false) return;
        _mirrored = null;
        _received = ClipHash(text);
        Seen(_received);
        _receivedVersion++;
        if (secret) RememberSecret(text, _received);
        else RecordClip(text, Direction.FromPhone);
        StopIncoming();
        var peer = Peer;
        Events.Post(() =>
        {
            if (_disposed || Peer != peer) return;
            if (TextArrived is { } routed) routed(text, secret, isShare);
            else ClipboardArrived?.Invoke(text, secret);
        });
    }

    void OnCopiedPicture(JsonObject m, string id, long size)
    {
        if (!Settings.TakeClipboard || ClipboardAllowed?.Invoke() == false) { Reply("got", id); return; }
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
        lock (_gate)
        {
            _mirrored = null;
            _received = null;
            _receivedVersion++;
        }
        StopIncoming(mine, shot.Id);
        Run(async () =>
        {
            string path;
            byte[]? hash = null;
            try
            {
                path = await ShotRoll.FetchAsync(shot, null, token);
                // A larger one never comes with a pull.
                if (new FileInfo(path).Length <= PictureMax) hash = ClipHash(await File.ReadAllBytesAsync(path, token));
                // It may have been in the cache for days: the cleaning must not take it off the clipboard.
                File.SetCreationTimeUtc(path, DateTime.UtcNow);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Store.Log("picture", e);
                // A why of the protocol, never a message that may name files of this laptop.
                if (!screenshot) Reply("failed", shot.Id, e.Message is "gone" or "full" or "denied" or "unreadable" or "bad" or "corrupt" ? e.Message : "unwritable");
                return;
            }
            if (!screenshot) Reply("got", shot.Id);
            Events.Post(() =>
            {
                if (_incoming != mine || !(screenshot ? Settings.TakeScreenshots : Settings.TakeClipboard)) return;
                if (hash is not null) Seen(hash);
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

    async Task ShareAsync(Entry entry, CancellationToken lifetime)
    {
        var item = entry.Item;
        if (lifetime.IsCancellationRequested || item.PeerPin != Peer?.Pin || entry != ItemList.Find(item.Id) ||
            item.State != ItemState.Waiting || entry.Inbox && !Phone.Supports("text-inbox")) return;
        var frame = TextMessage(item.Id, item.Text ?? "", entry.Inbox ? "inbox" : "share");
        if (!entry.Inbox)
        {
            if ((DateTimeOffset.Now - item.At).TotalSeconds > 60) frame["old"] = true;
            Seen(ClipHash(item.Text ?? ""));
        }
        try { await Link.SendAsync(frame, lifetime); }
        catch (InvalidDataException) { ItemList.Update(item.Id, i => i with { State = ItemState.Failed, Why = "bad" }); }
    }

    public bool SendText(string text) => QueueText(text, inbox: false);
    public void SendNote(string text) => QueueText(text, inbox: true);

    bool QueueText(string text, bool inbox)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var item = TextItem(NewId("t"), Direction.ToPhone, text);
        if (item.Size > (inbox ? NoteMax : ClipboardMax)) item = item with { State = ItemState.Failed, Why = "bad" };
        lock (_gate)
        {
            var entry = new Entry { Item = item, Inbox = inbox };
            ItemList.Add(entry);
            Link.Poke();
            Link.Wake();
            var lifetime = Link.Lifetime;
            if (item.State == ItemState.Waiting && Link.Connected) InOrder(() => ShareAsync(entry, lifetime));
        }
        return item.State != ItemState.Failed;
    }

    // Over a slow way a big frame holds the pings back and the link would be taken for dead.
    public int PictureRoom => !Settings.MirrorClipboard || !Link.Connected ? 0 : _slow ? RemotePictureMax : PictureMax;

    public void MirrorPicture(byte[] image) => SendPicture(image, relay: false);
    internal void RelayPicture(byte[] image) => SendPicture(image, relay: true);

    void SendPicture(byte[] image, bool relay)
    {
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], jpeg = [0xFF, 0xD8, 0xFF];
        var session = Link.Lifetime;
        if (image.Length > (relay ? RelayPictureLimit : PictureRoom)) return;
        var mime = image.AsSpan().StartsWith(png) ? "image/png" : image.AsSpan().StartsWith(jpeg) ? "image/jpeg" : null;
        if (mime is null) return;
        var message = new JsonObject { ["t"] = "picture", ["id"] = NewId("c"), ["mime"] = mime, ["data"] = Convert.ToBase64String(image) };
        var copy = Interlocked.Increment(ref _copies);
        Seen(ClipHash(image));
        Link.Poke();
        // Not sent at all if something newer was copied while it waited.
        lock (_gate)
        {
            var recvVer = _receivedVersion;
            QueueCopy(session, () =>
            {
                if (copy != Interlocked.Read(ref _copies) || image.Length > (relay ? RelayPictureLimit : PictureRoom)) return null;
                _mirrored = null;
                if (_receivedVersion == recvVer) _received = null;
                return message;
            }, checkMirror: !relay);
        }
    }

    public void Locked(bool locked)
    {
        lock (_gate)
        {
            var before = CodesWanted;
            _locked = locked;
            if (locked) ClearClips();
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
            var lifetime = Link.Lifetime;
            InOrder(() => Link.SendAsync(new JsonObject { ["t"] = "ring", ["on"] = on }, lifetime));
        }
    }

    public IPhoneSetup Setup { get; }

    public void SendFiles(IReadOnlyList<string> paths)
    {
        lock (_gate)
        {
            if (_disposed || paths.Count == 0) return;
            var send = new PendingFiles(NewId("b"), [.. paths], Peer?.Pin);
            ItemList.Enqueue(send);
            if (_started) Schedule(send);
        }
        Link.Poke();
        Link.Wake();
    }

    void Schedule(PendingFiles send) =>
        _sending = _sending.ContinueWith(_ => Queue(send), TaskScheduler.Default);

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

    void Queue(PendingFiles send)
    {
        try
        {
            if (Stopping.IsCancellationRequested || !ItemList.PendingSend(send)) return;
            ItemList.Save();
            var batch = send.Batch;
            var files = send.Paths.SelectMany(Files).ToArray();
            // Resume an expansion interrupted by shutdown without adding its completed prefix twice.
            var existing = ItemList.Items.Where(i => i.Batch == batch).Select(i => ItemList.Find(i.Id)?.BatchN).ToHashSet();
            for (var n = 0; n < files.Length; n++)
            {
                if (Stopping.IsCancellationRequested || !ItemList.PendingSend(send)) return;
                if (ItemList.Cancelled(batch)) break;
                if (existing.Contains(n + 1)) continue;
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
                var entry = new Entry
                {
                    Item = new BarItem
                    {
                        PeerPin = send.PeerPin, Id = NewId("p"), Direction = Direction.ToPhone, Kind = Names.Kind(mime), Name = Path.GetFileName(path), Path = path,
                        At = DateTimeOffset.Now, Size = size, Batch = batch, BatchOf = files.Length, Why = why, State = why is null ? ItemState.Waiting : ItemState.Failed,
                    },
                    Mime = mime, Dir = dir, Mtime = mtime, BatchN = n + 1, Fresh = true,
                };
                lock (_gate)
                {
                    if (Stopping.IsCancellationRequested || !ItemList.PendingSend(send)) return;
                    ItemList.Add(entry);
                }
                if (n % 100 == 0) Transfers.Pump();
            }
            ItemList.Expanded(send);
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
        var lifetime = Link.Lifetime;
        Run(() => SendCancelAsync(id, lifetime));
    }

    internal Task SendCancelAsync(string id, CancellationToken? lifetime = null) =>
        Link.SendAsync(new JsonObject { ["t"] = "cancel", ["id"] = id }, lifetime);

    public void Retry(string itemId)
    {
        if (ItemList.Find(itemId) is not { Item.State: ItemState.Failed } entry) return;
        if (entry.Item.PeerPin != Peer?.Pin || entry.Inbox && entry.Item.Size > NoteMax) return;
        if (entry.PartFolder != Settings.ReceivedFolder)
        {
            // The owner chose another folder since: perhaps because the old one was the trouble.
            entry.DeletePartial(Store);
            entry.PartFolder = null;
        }
        entry.Changes = 0;
        ItemList.Update(itemId, i => i with { State = ItemState.Waiting, Why = null, Done = 0 });
        Link.Poke();
        Link.Wake();
        var lifetime = Link.Lifetime;
        if (entry.Item.Kind is ItemKind.Text or ItemKind.Link) InOrder(() => ShareAsync(entry, lifetime));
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

    public Task<string> KeepAsync(Shot shot, CancellationToken cancel = default, string? batch = null, int batchOf = 1) =>
        ShotRoll.KeepAsync(shot, cancel, batch, batchOf);

    public void StartFinding() => Pairer.StartFinding();
    public void StopFinding() => Pairer.StopFinding();
    public void Pair(FoundPhone phone) => Pairer.Pair(phone);
    public void PairAddress(string address) => Pairer.PairAddress(address);
    public void AnswerPairing(bool yes) => Pairer.Answer(yes);

    internal void OnPaired(string pin, string name, Target via, Action done)
    {
        lock (_gate)
        {
            if (Peer?.Pin != pin) ChangePeer(pin);
            Peer = new Peer { Pin = pin, Name = name, Port = via.Port };
            if (via.Ip is { } ip) Peer.Addresses.Add(ip.ToString());
            Store.Save("peer.json", Peer);
        }
        Lanes.Forget();
        SetPhone(_ => new PhoneInfo(LinkState.Searching, name, null, false, Lane.None, false));
        done();
        Link.Drop();
        Link.Wake();
    }

    void ChangePeer(string? pin)
    {
        Link.Drop();
        Transfers.LinkDown();
        foreach (var entry in ItemList.Unfinished()) Transfers.Cancel(entry.Item.Id);
        ItemList.SwitchPeer(pin);
        StopIncoming();
        ClearClips();
        _seen.Clear();
        _private = null;
        _reported = null;
        _opened.Clear();
        ShotRoll.Forget();
        Lanes.Forget();
        Store.ClearDone();
        Store.Empty();
        ItemList.Save();
    }

    void Unpair(Peer? expected = null)
    {
        lock (_gate)
        {
            if (Peer is null || expected is not null && expected != Peer) return;
            ChangePeer(null);
            Peer = null;
            Store.Delete("peer.json");
            SetPhone(_ => new PhoneInfo(LinkState.Unpaired, null, null, false, Lane.None, false));
        }
        Link.Wake();
    }

    public void Forget()
    {
        if (Peer is not { } peer) return;
        var lifetime = Link.Lifetime;
        Run(async () =>
        {
            try { await Link.SendAsync(new JsonObject { ["t"] = "forget" }, lifetime).WaitAsync(TimeSpan.FromSeconds(1)); }
            finally { Unpair(peer); }
        });
        Pairer.Reset();
    }

    public void Update(TreySettings settings)
    {
        lock (_gate)
        {
            if (_disposed || settings == Settings || string.IsNullOrWhiteSpace(settings.ReceivedFolder)) return;
            var wanted = CodesWanted;
            if (Settings.MirrorClipboard != settings.MirrorClipboard)
            {
                _mirrorRevision++;
                _mirrored = null;
            }
            Settings = settings;
            if (_reported is { } last && last.CanControl != settings.AllowPhoneControl)
                ReportLaptopState(last.Battery, last.Charging, last.Media, last.Playing, last.Title, last.Muted);
            if (wanted != CodesWanted) InOrder(SendWantAsync);
            Store.SaveSettings(settings);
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
            ClearClips();
            _private = null;
            sending = _sending;
        }
        NetworkChange.NetworkAddressChanged -= OnNetwork;
        NetworkChange.NetworkAvailabilityChanged -= OnNetwork;
        await _debounce.DisposeAsync();
        await _quietTimer.DisposeAsync();
        StopIncoming();
        try { await sending.WaitAsync(TimeSpan.FromMilliseconds(500)); } catch (TimeoutException) { }
        await _stop.CancelAsync();
        Transfers.DropSpare();
        try { await Task.WhenAll(_running.Keys).WaitAsync(TimeSpan.FromSeconds(1)); }
        catch (TimeoutException) { Store.Log("slow stop"); }
        ItemList.Save();
        Store.FlushSettings();
        if (_ownsAdb) _adb.Dispose();
        Identity.Dispose();
    }
}
