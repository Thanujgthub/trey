using System.Security.Cryptography;
using System.Text;

namespace Trey.Core;

public sealed record PulledClip(string? Text, bool Secret, byte[]? Image);
public sealed record HubDevice(string Id, PhoneInfo Phone, bool ShareClipboard);

/// <summary>One persistent session per phone. Selection changes the bar and explicit actions only.</summary>
public sealed class TreyHub : ITrey
{
    sealed record Index(string Active, Dictionary<string, bool> Sharing);
    sealed class Session(string id, TreyEngine engine, bool share)
    {
        public readonly string Id = id;
        public readonly TreyEngine Engine = engine;
        public volatile bool Share = share;
        public bool Paired = engine.Peer != null;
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
                if (Guid.TryParseExact(id, "N", out _)) Open(id, share);
            active = sessions.FirstOrDefault(s => s.Id == index.Active && s.Engine.Peer != null)
                ?? sessions.FirstOrDefault(s => s.Engine.Peer != null)
                ?? sessions.FirstOrDefault(s => s.Id == index.Active)
                ?? active;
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
        sessions.Where(s => s == active || s.Engine.Peer != null).ToDictionary(s => s.Id, s => s.Share)));

    Session CreateSession(string id, bool share)
    {
        var engine = create(id == "legacy" ? options : options with
        {
            DataFolder = Path.Combine(options.DataFolder, "phones", id),
            DefaultReceivedFolder = Path.Combine(options.DefaultReceivedFolder, id)
        });
        var s = new Session(id, engine, share);
        engine.ClipboardAllowed = () => Eligible(s);
        sessions = [.. sessions, s];
        engine.PhoneChanged += () =>
        {
            if (disposed) return;
            if (s.Paired && engine.Peer == null)
            {
                s.Share = false;
                s.Paired = false;
                Session? next;
                lock (_gate)
                    next = s == active ? sessions.FirstOrDefault(x => x.Engine.Peer != null) : null;
                if (next is not null) SelectPhone(next.Id);
                else Save();
            }
            s.Paired = engine.Peer != null;
            bool callFlipped;
            lock (_gate)
            {
                var nowCall = AnyCallActive;
                callFlipped = nowCall != anyCall;
                if (callFlipped) anyCall = nowCall;
            }
            if (callFlipped) Post(() => { if (!disposed) CallStateChanged?.Invoke(); });
            if (s == active) PhoneChanged?.Invoke();
        };
        engine.TextArrived += (text, secret, isShare) => Receive(s, text, secret, isShare);
        engine.PictureArrived += picture => ReceivePicture(s, picture);
        engine.ItemChanged += (value) => { if (!disposed && s == active) ItemChanged?.Invoke(value); };
        engine.ItemRemoved += (value) => { if (!disposed && s == active) ItemRemoved?.Invoke(value); };
        engine.CodeArrived += (value) => { if (!disposed && s == active) CodeArrived?.Invoke(value); };
        engine.ClipsChanged += () => { if (!disposed && s == active) ClipsChanged?.Invoke(); };
        engine.LinkArrived += (value) => { if (!disposed && s == active) LinkArrived?.Invoke(value); };
        engine.PhoneCommandArrived += (value) => { if (!disposed && s == active) PhoneCommandArrived?.Invoke(value); };
        engine.ShotsChanged += () => { if (!disposed && s == active) ShotsChanged?.Invoke(); };
        engine.FoundChanged += () => { if (!disposed && s == active) FoundChanged?.Invoke(); };
        engine.PairingChanged += () => { if (!disposed && s == active) PairingChanged?.Invoke(); };
        engine.SettingsChanged += () => { if (!disposed && s == active) SettingsChanged?.Invoke(); };
        return s;
    }

    Session Open(string id, bool share)
    {
        Session s;
        bool startNow, lockNow;
        lock (_gate)
        {
            s = CreateSession(id, share);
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
    public string AddPhone()
    {
        Session slot;
        bool startNow = false, lockNow = false;
        lock (_gate)
        {
            var existing = sessions.FirstOrDefault(s => s.Engine.Peer == null);
            if (existing is not null) slot = existing;
            else
            {
                slot = CreateSession(Guid.NewGuid().ToString("N"), false);
                startNow = started;
                lockNow = locked;
            }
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

    public async Task<PulledClip?> PullAsync()
    {
        var source = active;
        var revision = selection;
        if (!CanPull) return null;
        var result = await source.Engine.PullAsync();
        if (source != active || revision != selection || !CanPull) return null;
        if (result is { Secret: true, Text: { } text }) ProtectClip(text);
        return result;
    }

    bool Eligible(Session s) => !disposed && !locked && s.Share &&
        s.Engine.Phone is { State: LinkState.Connected, IsQuiet: false };
    readonly Dictionary<string, long> recent = [];
    bool Echo(string key)
    {
        lock (recent)
        {
            var now = Environment.TickCount64;
            foreach (var old in recent.Where(p => now - p.Value > 5000).ToArray()) recent.Remove(old.Key);
            return !recent.TryAdd(key, now);
        }
    }

    static string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    public void MirrorClipboard(string text) => Relay(null, text);
    void Receive(Session source, string text, bool secret, bool isShare = false)
    {
        if (!Eligible(source) || (!isShare && !source.Engine.Settings.TakeClipboard)) return;
        if (secret) ProtectClip(text);
        if (secret || Relay(source, text)) ClipboardArrived?.Invoke(text, secret);
    }
    bool Relay(Session? source, string text)
    {
        var targets = sessions.Where(s => s != source && Eligible(s) && (source is not null || s.Engine.Settings.MirrorClipboard)).ToArray();
        if (source is null && targets.Length == 0) return false;
        if (Echo("t" + Digest(Encoding.UTF8.GetBytes(text)))) return false;
        foreach (var s in targets)
            if (source is not null) s.Engine.RelayClipboard(text);
            else s.Engine.MirrorClipboard(text);
        return true;
    }

    public int PictureRoom => sessions.Max(s => Eligible(s) ? s.Engine.PictureRoom : 0);
    int RelayPictureRoom(Session? source) => sessions.Where(s => s != source && Eligible(s))
        .Select(s => s.Engine.RelayPictureLimit).DefaultIfEmpty(0).Max();
    public void MirrorPicture(byte[] image) => RelayPicture(null, image);
    bool RelayPicture(Session? source, byte[] image)
    {
        var targets = sessions.Where(s => s != source && Eligible(s) && (source is not null || s.Engine.Settings.MirrorClipboard)).ToArray();
        if (source is null && targets.Length == 0) return false;
        if (Echo("p" + Digest(image))) return false;
        foreach (var s in targets)
            if (source is not null) s.Engine.RelayPicture(image);
            else s.Engine.MirrorPicture(image);
        return true;
    }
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
                if (disposed || !Eligible(source) || !source.Engine.Settings.TakeClipboard || !RelayPicture(source, bytes)) return;
            }
            PictureArrived?.Invoke(picture);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { store.Log("clipboard image", e); }
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        await Task.WhenAll(sessions.Select(s => s.Engine.DisposeAsync().AsTask()));
        sharedAdb?.Dispose();
    }

    public PhoneInfo Phone => Current.Phone;
    public event Action? PhoneChanged;
    public IReadOnlyList<BarItem> Items => Current.Items;
    public event Action<BarItem>? ItemChanged;
    public event Action<string>? ItemRemoved;
    public void SendFiles(IReadOnlyList<string> paths) => Current.SendFiles(paths);
    public void SendText(string text) => Current.SendText(text);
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
    public event Action<string>? LinkArrived;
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
    public TreySettings Settings => Current.Settings;
    public event Action? SettingsChanged;
    public void Update(TreySettings settings) => Current.Update(settings);
    public string TempFolder => Current.TempFolder;
}
