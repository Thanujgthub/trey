using System.Security.Cryptography;
using System.Text;

namespace Trey.Core;

public sealed record PulledClip(string? Text, bool Secret, byte[]? Image);
public sealed record HubDevice(string Id, PhoneInfo Phone, bool ShareClipboard);

/// <summary>One persistent session per phone. Selection changes the bar and explicit actions only.</summary>
public sealed class TreyHub : ITrey
{
    /// <param name="Folders">Missing in files from when a folder was named after the id.</param>
    sealed record Index(string Active, Dictionary<string, bool> Sharing, Dictionary<string, string>? Folders = null);
    sealed class Session(string id, TreyEngine engine, bool share, string? folder)
    {
        public readonly string Id = id;
        public readonly TreyEngine Engine = engine;
        public volatile bool Share = share;
        /// <summary>Name of a further phone's own folder in the first one's. Null until one was paired: its id stands in.</summary>
        public volatile string? Folder = folder;
        public bool Paired = engine.Peer != null;
        public (LinkState, string?, bool) Listed = (engine.Phone.State, engine.Phone.Name, engine.Phone.IsQuiet);
    }

    readonly Lock _gate = new();
    readonly TreyOptions options;
    readonly Func<TreyOptions, TreyEngine> create;
    readonly Store store;
    readonly AdbServer? sharedAdb;
    SynchronizationContext? ui;
    volatile Session[] sessions = [];
    volatile Session active;
    volatile bool locked, disposed, anyCall;
    bool started, finding;
    TreyEngine Current => active.Engine;

    public bool AnyCallActive => sessions.Any(s => s.Engine.Phone.InCall || s.Engine.Phone.Call is not null);
    public event Action? CallStateChanged;

    /// <summary>Any phone, also one that is not selected, was connected, lost, paired, renamed or forgotten, or its quiet began or ended.</summary>
    public event Action? DevicesChanged;

    public TreyHub(TreyOptions options, Func<TreyOptions, TreyEngine>? factory = null)
    {
        this.options = options;
        ui = SynchronizationContext.Current;
        if (factory is null)
        {
            sharedAdb = new AdbServer(options.AdbPort ?? (options.OnlyEndpoints is null || options.Emulators ? 5037 : 0), options.Adb);
            create = o => new TreyEngine(o, sharedAdb);
        }
        else create = factory;
        store = new Store(options.DataFolder);
        var index = store.Load<Index>("devices.json");
        bool legacyShare = index?.Sharing is { } map && map.TryGetValue("legacy", out var ls) ? ls : true;
        active = Open("legacy", legacyShare);
        if (index?.Sharing != null)
        {
            foreach (var (id, share) in index.Sharing)
                if (Guid.TryParseExact(id, "N", out _)) Open(id, share, index.Folders?.GetValueOrDefault(id));
            active = sessions.FirstOrDefault(s => s.Id == index.Active && s.Engine.Peer != null)
                ?? sessions.FirstOrDefault(s => s.Engine.Peer != null)
                ?? sessions.FirstOrDefault(s => s.Id == index.Active)
                ?? active;
            // Only now: a name that is stored for one of them is not free for another.
            var unnamed = sessions.Where(s => s.Engine != Primary && s.Engine.Peer != null && s.Folder is null).ToArray();
            foreach (var s in unnamed) NameFolder(s);
            if (unnamed.Length > 0) Save();
        }
    }

    void Post(Action action)
    {
        if (ui is { } ctx && SynchronizationContext.Current != ctx) ctx.Post(_ => action(), null);
        else action();
    }

    void Save() { lock (_gate) SaveLocked(); }

    void SaveLocked() => store.Save("devices.json", new Index(
        active.Id,
        sessions.Where(s => s == active || s.Engine.Peer != null).ToDictionary(s => s.Id, s => s.Share),
        sessions.Where(s => s.Folder is not null && (s == active || s.Engine.Peer != null)).ToDictionary(s => s.Id, s => s.Folder!)));

    /// <summary>Where a further phone's files go, unless the owner chose another folder for it.</summary>
    string FolderOf(Session s) => Path.Combine(Primary.Settings.ReceivedFolder, s.Folder ?? s.Id);

    static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gives a further phone a folder with its name, for new files. What lies in the old one stays there.</summary>
    void NameFolder(Session s)
    {
        string root, before;
        lock (_gate)
        {
            root = Primary.Settings.ReceivedFolder;
            before = FolderOf(s);
            var name = Names.Clean(s.Engine.Phone.Name is { Length: > 0 } said ? said : "Phone");
            var pick = name;
            for (var n = 2; Taken(pick); n++) pick = $"{name} ({n})";
            s.Folder = pick;
        }
        MoveAlong(s.Engine, before, FolderOf(s));
        MoveAlong(s.Engine, Path.Combine(root, s.Id), FolderOf(s));

        bool Taken(string name)
        {
            var path = Path.Combine(root, name);
            return Path.Exists(path) || sessions.Any(o => o != s && (Same(o.Folder, name) || Same(o.Engine.Settings.ReceivedFolder, path)));
        }
    }

    Session CreateSession(string id, bool share, string? named = null)
    {
        var folder = sessions.Length == 0 ? "" : Path.Combine(Primary.Settings.ReceivedFolder, named ?? id);
        var engine = create(id == "legacy" ? options : options with
        {
            DataFolder = Path.Combine(options.DataFolder, "phones", id),
            DefaultReceivedFolder = folder
        });
        // Saved while it did not follow the first phone's folder yet.
        if (id != "legacy" && named is null) MoveAlong(engine, Path.Combine(options.DefaultReceivedFolder, id), folder);
        var s = new Session(id, engine, share, named);
        if (id != "legacy") engine.OwnFolders = () => [Path.Combine(Primary.Settings.ReceivedFolder, id), FolderOf(s)];
        engine.ClipboardAllowed = () => Eligible(s);
        sessions = [.. sessions, s];
        engine.PhoneChanged += () =>
        {
            if (disposed) return;
            bool paired = engine.Peer != null, was = s.Paired;
            s.Paired = paired;
            bool unnamed = paired && engine != Primary && (!was || s.Folder is null);
            if (unnamed) NameFolder(s);
            if (was && !paired)
            {
                s.Share = false;
                Session? next;
                lock (_gate)
                    next = s == active ? sessions.FirstOrDefault(x => x.Engine.Peer != null) : null;
                if (next is not null) SelectPhone(next.Id);
                else Save();
            }
            else if (paired && !was || unnamed) Save();
            bool callFlipped;
            lock (_gate)
            {
                var nowCall = AnyCallActive;
                callFlipped = nowCall != anyCall;
                if (callFlipped) anyCall = nowCall;
            }
            if (callFlipped) Post(() => { if (!disposed) CallStateChanged?.Invoke(); });
            var listed = (engine.Phone.State, engine.Phone.Name, engine.Phone.IsQuiet);
            if (listed != s.Listed)
            {
                s.Listed = listed;
                DevicesChanged?.Invoke();
            }
            if (s == active) PhoneChanged?.Invoke();
        };
        engine.TextArrived += (text, secret, isShare) => Receive(s, text, secret, isShare);
        engine.PictureArrived += picture => ReceivePicture(s, picture);
        engine.ItemChanged += (value) => { if (!disposed && s == active) ItemChanged?.Invoke(value); };
        engine.ItemRemoved += (value) => { if (!disposed && s == active) ItemRemoved?.Invoke(value); };
        engine.CodeArrived += (value) => { if (!disposed) CodeArrived?.Invoke(value with { DeviceId = id, Device = engine.Phone.Name }); };
        engine.ClipsChanged += () => { if (!disposed && s == active) ClipsChanged?.Invoke(); };
        engine.LinkArrived += (value) => { if (!disposed) LinkArrived?.Invoke(new PhoneLink(value, id, engine.Phone.Name)); };
        engine.PhoneCommandArrived += (value) => { if (!disposed && s == active) PhoneCommandArrived?.Invoke(value); };
        engine.ShotsChanged += () => { if (!disposed && s == active) ShotsChanged?.Invoke(); };
        engine.FoundChanged += () => { if (!disposed && s == active) FoundChanged?.Invoke(); };
        engine.PairingChanged += () => { if (!disposed && s == active) PairingChanged?.Invoke(); };
        engine.SettingsChanged += () => { if (!disposed && (s == active || engine == Primary)) SettingsChanged?.Invoke(); };
        return s;
    }

    Session Open(string id, bool share, string? named = null)
    {
        Session s;
        bool startNow, lockNow;
        lock (_gate)
        {
            s = CreateSession(id, share, named);
            startNow = started;
            lockNow = locked;
        }
        if (lockNow) s.Engine.Locked(true);
        if (startNow) s.Engine.Start();
        return s;
    }

    public IReadOnlyList<HubDevice> Devices => sessions.Where(s => s == active || s.Engine.Peer != null)
        .Select(s => new HubDevice(s.Id, s.Engine.Phone, s.Share)).ToArray();
    public string ActiveDeviceId => active.Id;

    /// <summary>Two or more phones are paired, so it has to be said which one is meant.</summary>
    public bool Several => sessions.Count(s => s.Engine.Peer != null) > 1;

    /// <summary>The phone that what is sent now goes to. Null while there is no other it could be mistaken for.</summary>
    public string? Recipient => active is var s && s.Engine.Peer != null && Several ? s.Engine.Phone.Name : null;

    /// <summary>A phone's own settings, also of one that is not selected. Null when there is no such phone.</summary>
    public TreySettings? SettingsOf(string id) => sessions.FirstOrDefault(s => s.Id == id)?.Engine.Settings;

    public string AddPhone()
    {
        Session slot;
        bool startNow = false, lockNow = false, reused = false;
        lock (_gate)
        {
            var existing = sessions.FirstOrDefault(s => s.Engine.Peer == null);
            if (existing is not null)
            {
                slot = existing;
                reused = slot != active;
                // Nobody agreed to share with the phone that comes now.
                if (reused) slot.Share = false;
            }
            else
            {
                slot = CreateSession(Guid.NewGuid().ToString("N"), false);
                startNow = started;
                lockNow = locked;
            }
        }
        if (reused) slot.Engine.Vacate();
        // Sharing is off in a slot whose phone was forgotten, and on in the first one while it never had any.
        if (!slot.Share)
        {
            slot.Folder = null;
            var own = slot.Engine == Primary ? Primary.Settings.ReceivedFolder : FolderOf(slot);
            slot.Engine.Update(WithLaptop(new TreySettings { ReceivedFolder = own }, Primary.Settings));
        }
        if (lockNow) slot.Engine.Locked(true);
        if (startNow) slot.Engine.Start();
        SelectPhone(slot.Id);
        return slot.Id;
    }

    public void SelectPhone(string id)
    {
        Session? prevFinding = null;
        Session next;
        bool wasFinding;
        lock (_gate)
        {
            next = sessions.Single(s => s.Id == id);
            if (active == next) return;
            wasFinding = finding;
            if (wasFinding) prevFinding = active;
            selection++;
            active = next;
            SaveLocked();
        }
        prevFinding?.Engine.StopFinding();
        if (wasFinding) next.Engine.StartFinding();
        Post(() =>
        {
            PhoneChanged?.Invoke();
            SettingsChanged?.Invoke();
            ShotsChanged?.Invoke();
            ClipsChanged?.Invoke();
            FoundChanged?.Invoke();
            PairingChanged?.Invoke();
        });
    }

    public void SetClipboardSharing(string id, bool on)
    {
        lock (_gate)
        {
            selection++;
            sessions.Single(s => s.Id == id).Share = on;
            SaveLocked();
        }
        Post(() => SettingsChanged?.Invoke());
    }

    // Setup scans the PC's ADB transports independently of the selected Trey session.
    public IPhoneSetup Setup => sessions[0].Engine.Setup;
    public void StartFinding() { finding = true; Current.StartFinding(); }
    public void StopFinding() { finding = false; Current.StopFinding(); }
    public void Start()
    {
        ui ??= SynchronizationContext.Current;
        started = true;
        foreach (var s in sessions) s.Engine.Start();
    }
    public void Nudge() { foreach (var s in sessions) s.Engine.Nudge(); }
    public void Locked(bool value)
    {
        selection++;
        locked = value;
        Post(() => SettingsChanged?.Invoke());
        foreach (var s in sessions) s.Engine.Locked(value);
    }

    long selection;
    public bool CanPull => Eligible(active) && Settings.TakeClipboard && Settings.PullClipboardOnPaste && Phone.Supports("clipboard-pull");

    const int LocalCopyGrace = 5000;

    /// <summary>Null also right after a copy on this laptop: that is what the owner wants to paste. localCopyAt is its Environment.TickCount64.</summary>
    public async Task<PulledClip?> PullAsync(long localCopyAt = long.MinValue / 2)
    {
        if (Environment.TickCount64 - localCopyAt < LocalCopyGrace) return null;
        var source = active;
        var revision = selection;
        if (!CanPull) return null;
        var result = await source.Engine.PullAsync();
        if (source != active || revision != selection || !CanPull) return null;
        if (result is { Secret: true, Text: { } text }) ProtectClip(text);
        return result;
    }

    /// <summary>To be called once a pulled clip is on this laptop's clipboard, so that no phone brings it back over a newer copy.</summary>
    public void Pulled(PulledClip clip)
    {
        foreach (var s in sessions) s.Engine.Pulled(clip);
    }

    bool Eligible(Session s) => !disposed && !locked && s.Share &&
        s.Engine.Phone is { State: LinkState.Connected, IsQuiet: false };
    /// <summary>What was passed on a moment ago, and to which phones another one's copy went.</summary>
    readonly Dictionary<string, (Session[] To, long At)> recent = [];

    /// <summary>Passes a copy on to the other phones, the same one once in 5 s. True when it only comes back from a phone it was passed on to.</summary>
    bool Relay(Session? source, string key, Action<TreyEngine> send)
    {
        var targets = sessions.Where(s => s != source && Eligible(s) && (source is not null || s.Engine.Settings.MirrorClipboard)).ToArray();
        lock (recent)
        {
            var now = Environment.TickCount64;
            foreach (var old in recent.Where(p => now - p.Value.At > 5000).ToArray()) recent.Remove(old.Key);
            if (source is not null && recent.TryGetValue(key, out var before)) return before.To.Contains(source);
            if (targets.Length > 0) recent[key] = (source is null ? [] : targets, now);
        }
        foreach (var s in targets) send(s.Engine);
        return false;
    }

    static string TextKey(string text) => "t" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    static string PictureKey(byte[] image) => "p" + Convert.ToHexString(SHA256.HashData(image));
    public void MirrorClipboard(string text) => Relay(null, TextKey(text), e => e.MirrorClipboard(text));
    void Receive(Session source, string text, bool secret, bool isShare = false)
    {
        if (!Eligible(source) || (!isShare && !source.Engine.Settings.TakeClipboard)) return;
        if (secret) ProtectClip(text);
        // What was shared was meant for this laptop, not for the clipboards of the other phones.
        if (!secret && !isShare && Relay(source, TextKey(text), e => e.RelayClipboard(text))) return;
        ClipboardArrived?.Invoke(text, secret);
    }

    public int PictureRoom => sessions.Max(s => Eligible(s) ? s.Engine.PictureRoom : 0);
    int RelayPictureRoom(Session? source) => sessions.Where(s => s != source && Eligible(s))
        .Select(s => s.Engine.RelayPictureLimit).DefaultIfEmpty(0).Max();
    public void MirrorPicture(byte[] image) => Relay(null, PictureKey(image), e => e.MirrorPicture(image));
    async void ReceivePicture(Session source, PhonePicture picture)
    {
        if (disposed) return;
        if (picture.Screenshot || picture.Capture || picture.IsPdf)
        {
            if (source == active) PictureArrived?.Invoke(picture);
            return;
        }
        if (!Eligible(source) || !source.Engine.Settings.TakeClipboard) return;
        try
        {
            var limit = RelayPictureRoom(source);
            var length = limit > 0 ? await Task.Run(() => new FileInfo(picture.Path).Length) : long.MaxValue;
            if (disposed || !Eligible(source) || !source.Engine.Settings.TakeClipboard) return;
            if (length <= limit)
            {
                var bytes = await File.ReadAllBytesAsync(picture.Path);
                if (disposed || !Eligible(source) || !source.Engine.Settings.TakeClipboard || Relay(source, PictureKey(bytes), e => e.RelayPicture(bytes))) return;
            }
            PictureArrived?.Invoke(picture);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { store.Log("clipboard image", e); }
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        try { await Task.WhenAll(sessions.Select(s => s.Engine.DisposeAsync().AsTask())); }
        finally { sharedAdb?.Dispose(); }
    }

    public PhoneInfo Phone => Current.Phone;
    public event Action? PhoneChanged;
    public IReadOnlyList<BarItem> Items => Current.Items;
    public event Action<BarItem>? ItemChanged;
    public event Action<string>? ItemRemoved;
    public void SendFiles(IReadOnlyList<string> paths) => Current.SendFiles(paths);
    public bool SendText(string text) => Current.SendText(text);
    void ProtectClip(string text)
    {
        foreach (var s in sessions) s.Engine.ProtectClip(text);
    }

    public bool SendSecret(string text)
    {
        if (!Current.SendSecret(text)) return false;
        ProtectClip(text);
        return true;
    }
    public event Action<string, bool>? ClipboardArrived;
    public event Action<PhonePicture>? PictureArrived;
    public event Action<PhoneCode>? CodeArrived;
    public void Ring(bool on) => Current.Ring(on);
    public void Cancel(string id) => Current.Cancel(id);
    public void Retry(string itemId) => Current.Retry(itemId);
    public void Remove(string itemId) => Current.Remove(itemId);
    public IReadOnlyList<ClipItem> RecentClips => Current.RecentClips;
    public event Action? ClipsChanged;
    public void RecordLocalClip(string text) => Current.RecordLocalClip(text);
    public void SendNote(string text) => Current.SendNote(text);
    public bool OpenLinkOnPhone(string url) => Current.OpenLinkOnPhone(url);
    public event Action<PhoneLink>? LinkArrived;
    public void Pin(string itemOrThingId, bool pinned) => Current.Pin(itemOrThingId, pinned);
    public void SetPhoneQuiet(long durationMs) => Current.SetPhoneQuiet(durationMs);
    public bool RequestPhoneCapture(bool scan) => Current.RequestPhoneCapture(scan);
    public void ReportLaptopState(int? battery, bool charging, bool mediaActive, bool playing, string? mediaTitle, bool muted) => Current.ReportLaptopState(battery, charging, mediaActive, playing, mediaTitle, muted);
    public event Action<string>? PhoneCommandArrived;
    public IReadOnlyList<Shot> Shots => Current.Shots;
    public event Action? ShotsChanged;
    public void LoadMoreShots() => Current.LoadMoreShots();
    public Task<string> FetchAsync(Shot shot, IProgress<double>? progress = null, CancellationToken cancel = default) => Current.FetchAsync(shot, progress, cancel);
    public Task<string> KeepAsync(Shot shot, CancellationToken cancel = default, string? batch = null, int batchOf = 1) => Current.KeepAsync(shot, cancel, batch, batchOf);
    public IReadOnlyList<FoundPhone> Found => Current.Found;
    public event Action? FoundChanged;
    public PairingState Pairing => Current.Pairing;
    public event Action? PairingChanged;
    public void Pair(FoundPhone phone) => Current.Pair(phone);
    public void PairAddress(string address) => Current.PairAddress(address);
    public void AnswerPairing(bool yes) => Current.AnswerPairing(yes);
    public void Forget() => Current.Forget();

    // What concerns the laptop and not a phone is kept with the first one, whichever is selected.
    TreyEngine Primary => sessions[0].Engine;
    static TreySettings WithLaptop(TreySettings phone, TreySettings laptop) => phone with
    {
        StartWithWindows = laptop.StartWithWindows, GlobalHotkeys = laptop.GlobalHotkeys,
        BarPosition = laptop.BarPosition, FollowPointer = laptop.FollowPointer,
    };

    static void MoveAlong(TreyEngine engine, string from, string to)
    {
        if (Same(engine.Settings.ReceivedFolder, from))
            engine.Update(engine.Settings with { ReceivedFolder = to });
    }

    public TreySettings Settings => WithLaptop(Current.Settings, Primary.Settings);
    public event Action? SettingsChanged;
    public void Update(TreySettings settings)
    {
        var folder = Primary.Settings.ReceivedFolder;
        Current.Update(settings);
        Primary.Update(WithLaptop(Primary.Settings, settings));
        // The folders of the other phones lie in the first one's, unless the owner chose another.
        if (Same(folder, Primary.Settings.ReceivedFolder)) return;
        foreach (var s in sessions.Skip(1))
        {
            MoveAlong(s.Engine, Path.Combine(folder, s.Id), FolderOf(s));
            MoveAlong(s.Engine, Path.Combine(folder, s.Folder ?? s.Id), FolderOf(s));
        }
    }
    public string TempFolder => Current.TempFolder;
}
