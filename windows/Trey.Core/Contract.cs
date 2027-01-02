using System.Text.Json.Serialization;

namespace Trey.Core;

public enum LinkState { Unpaired, Searching, Connected }

/// <summary>How the phone is reached right now. Wired is any wired network, Cable is USB through adb.</summary>
public enum Lane { None, Wifi, Wired, Cable, Remote }

public enum Direction { ToPhone, FromPhone }
public enum ItemKind { Photo, Video, Audio, File, Text, Link }
public enum ItemState { Waiting, Moving, Done, Failed }

/// <summary>What the owner of the phone wants but its system does not allow yet. The set-up by cable allows it.</summary>
[Flags]
public enum Lacks { Nothing = 0, Bar = 1, Copy = 2, Codes = 4 }

/// <summary>An active incoming call reported by the phone. Ephemeral, never written to disk.</summary>
public sealed record PhoneCall(string From, string App, DateTimeOffset At);

/// <summary>A non-secret text or link kept in RAM only for quick re-copying or sending.</summary>
public sealed record ClipItem(string Id, string Text, bool IsLink, Direction From, DateTimeOffset At);

/// <summary>The phone as the bar shows it. Battery is null until the phone said it.</summary>
public sealed record PhoneInfo(LinkState State, string? Name, int? Battery, bool Charging, Lane Lane, bool HasShots)
{
    /// <summary>A refusal the owner must act on: "unpaired" or "version" from the protocol, else null.</summary>
    public string? Trouble { get; init; }

    /// <summary>Version of Trey on the phone. Null until it was connected once since the start.</summary>
    public string? App { get; init; }

    public Lacks Lacks { get; init; }

    /// <summary>It makes a noise because this laptop is looking for it.</summary>
    public bool Rings { get; init; }

    /// <summary>Optional v1 capabilities advertised by the phone on the current link.</summary>
    public IReadOnlySet<string> Features { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Remaining timed quiet mode on the phone, in milliseconds (0 when active).</summary>
    public long QuietForMs { get; init; }

    /// <summary>Currently ringing incoming call on the phone, or null.</summary>
    public PhoneCall? Call { get; init; }

    /// <summary>True while a call is ringing or in progress on the phone.</summary>
    public bool InCall { get; init; }

    public bool IsQuiet => QuietForMs > 0;
    public bool Supports(string feature) => Features.Contains(feature);

    /// <summary>An older Trey on the phone does not know how.</summary>
    public bool CanRing => State == LinkState.Connected && Version.TryParse(App, out var has) && has >= new Version(1, 2);
}

/// <summary>One thing that crossed the bar or is about to. Immutable; a change arrives as a new record with the same Id.</summary>
public sealed record BarItem
{
    public required string Id { get; init; }
    public required Direction Direction { get; init; }
    public required ItemKind Kind { get; init; }
    public required string Name { get; init; }
    public required DateTimeOffset At { get; init; }
    public ItemState State { get; init; }
    public long Size { get; init; }
    public long Done { get; init; }
    public long BytesPerSecond { get; init; }

    /// <summary>A why-code from the protocol when State is Failed.</summary>
    public string? Why { get; init; }

    /// <summary>Going to the phone: the source file. From the phone: the final file, once Done.</summary>
    public string? Path { get; init; }

    public string? Text { get; init; }

    /// <summary>JPEG sent by the phone, kept as its own file. Null for things that start on the laptop.</summary>
    [JsonIgnore]
    public byte[]? Thumb { get; init; }

    /// <summary>Same value for things put on the bar in one move.</summary>
    public string? Batch { get; init; }

    /// <summary>How many things that move was about. The phone tells them one by one.</summary>
    public int BatchOf { get; init; } = 1;

    /// <summary>Kept on the bar holding shelf across scrolls, new transfers and auto-close.</summary>
    public bool Pinned { get; init; }

    /// <summary>Pin of the phone this item belongs to, for isolating queues across Forget/re-pair.</summary>
    public string? PeerPin { get; init; }

    /// <summary>More than three files sent together are one thing on the bar. This is its id: the batch or the item itself.</summary>
    [JsonIgnore]
    public string Thing => BatchOf > 3 && Batch is not null ? Batch : Id;
}

/// <summary>A photo or video in the phone's camera roll. Only the thumbnail is here until it is fetched.</summary>
public sealed record Shot(string Id, string Name, string Mime, long Size, DateTimeOffset Taken, int Width, int Height, TimeSpan Length, byte[] Thumb)
{
    public bool IsVideo => Mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A one-time code out of a message that just arrived on the phone. Digits only. Never written anywhere.</summary>
public sealed record PhoneCode(string Code, string From, string App, DateTimeOffset At)
{
    /// <summary>Id and name of the phone it came from. Null from an engine that knows only one.</summary>
    public string? DeviceId { get; init; }
    public string? Device { get; init; }
}

/// <summary>A web address the phone wants opened here, and the id and name of that phone.</summary>
public sealed record PhoneLink(string Url, string? DeviceId = null, string? Device = null);

    /// <summary>A picture for this laptop's clipboard, as a file: copied on the phone, captured on purpose, or a screenshot just taken there.
    /// Offered is Environment.TickCount64 of when the phone told of it: fetching it takes a while.</summary>
    public sealed record PhonePicture(string Path, byte[] Thumb, bool Screenshot, long Offered, bool Capture = false, bool IsPdf = false);

public sealed record FoundPhone(string Id, string Name, string Address, int Port);

public enum PairStep { Idle, Connecting, Compare, Done, Failed }

/// <summary>Why, when Failed: "closed", "version", "unreachable", "no" (somebody said no) or "timeout".</summary>
public sealed record PairingState(PairStep Step, string? PhoneName = null, string? Code = null, bool SaidYes = false, string? Why = null);

public sealed record TreySettings
{
    public required string ReceivedFolder { get; init; }
    public bool MirrorClipboard { get; init; } = true;
    public bool ShowShots { get; init; } = true;
    public bool StartWithWindows { get; init; } = true;

    /// <summary>What is copied on the phone goes on this laptop's clipboard.</summary>
    public bool TakeClipboard { get; init; } = true;

    /// <summary>Ctrl+V in any app asks the phone for its clipboard first. Off until the owner wants it: it takes the shortcut from every app.</summary>
    public bool PullClipboardOnPaste { get; init; }

    /// <summary>So does a new screenshot there.</summary>
    public bool TakeScreenshots { get; init; } = true;
    public bool ShowCodes { get; init; } = true;

    /// <summary>Automatically open incoming link.open URLs when Trey is already active and not quiet.</summary>
    public bool AutoOpenLinks { get; init; }

    /// <summary>Pause laptop media during incoming phone calls and resume after the call if Trey paused it.</summary>
    public bool PauseOnCalls { get; init; } = true;

    /// <summary>One-shot alerts when phone battery reaches 15% or 100%.</summary>
    public bool BatteryAlerts { get; init; } = true;

    /// <summary>Move the laptop bar to whichever monitor holds the pointer when idle.</summary>
    public bool FollowPointer { get; init; }

    /// <summary>Register Alt+Shift+S / P / T global shortcuts on Windows.</summary>
    public bool GlobalHotkeys { get; init; } = true;

    /// <summary>Allow the paired phone to control laptop media, volume mute, lock, or sleep.</summary>
    public bool AllowPhoneControl { get; init; }

    /// <summary>Place of the bar along the top edge, 0 left to 1 right.</summary>
    public double BarPosition { get; init; } = 0.5;
}

/// <summary>
/// Everything the bar needs from the engine. Members never block and never throw for network reasons.
/// Properties are immutable snapshots, safe from any thread. Events are posted to the
/// SynchronizationContext that was current when <see cref="Start"/> was called.
/// </summary>
public interface ITrey : IAsyncDisposable
{
    void Start();

    /// <summary>Something outside changed (woke up, unlocked, owner is looking): look for the phone right now.</summary>
    void Nudge();

    PhoneInfo Phone { get; }
    event Action? PhoneChanged;

    /// <summary>Newest first, at most 60 kept. Survives restarts.</summary>
    IReadOnlyList<BarItem> Items { get; }

    /// <summary>An item was added or changed. While moving at most 15 times a second per item.</summary>
    event Action<BarItem>? ItemChanged;
    event Action<string>? ItemRemoved;

    /// <summary>Files and folders. Works while the phone is away: they wait and go by themselves later.</summary>
    void SendFiles(IReadOnlyList<string> paths);

    /// <summary>Text or a link as an item on the bar. Also lands on the phone's clipboard. False when it can never go, like one that is too long.</summary>
    bool SendText(string text);

    /// <summary>The owner copied text here. Goes quietly to the phone's clipboard if connected and wanted; never queued.</summary>
    void MirrorClipboard(string text);

    /// <summary>Text its app marks as private, pasted on purpose: only to the phone's clipboard, never shown or kept. False when the phone is away.</summary>
    bool SendSecret(string text);

    /// <summary>The phone sent text for this laptop's clipboard. True when it is private.</summary>
    event Action<string, bool>? ClipboardArrived;

    /// <summary>The owner copied a picture here, PNG or JPEG. Goes quietly to the phone's clipboard, like text.</summary>
    void MirrorPicture(byte[] image);

    /// <summary>The most bytes such a picture may have now: 0 when none is wanted, fewer over a slow way.</summary>
    int PictureRoom { get; }

    event Action<PhonePicture>? PictureArrived;
    event Action<PhoneCode>? CodeArrived;

    /// <summary>While nobody can look at this laptop the phone keeps its codes.</summary>
    void Locked(bool locked);

    /// <summary>The phone rings until it is found, for a minute at most. <see cref="PhoneInfo.Rings"/> says whether it does.</summary>
    void Ring(bool on);

    IPhoneSetup Setup { get; }

    /// <summary>One thing, or with a batch id what is left of it.</summary>
    void Cancel(string id);
    void Retry(string itemId);
    void Remove(string itemId);

    /// <summary>Last 5 non-secret text/link clips kept in RAM only. Cleared on lock, unpair and exit.</summary>
    IReadOnlyList<ClipItem> RecentClips { get; }
    event Action? ClipsChanged;
    void RecordLocalClip(string text);

    /// <summary>Send a note (`how:"inbox"`) straight to the phone's bar items without touching either clipboard.</summary>
    void SendNote(string text);

    /// <summary>Ask the paired phone to open an HTTP(S) URL. False if invalid or peer cannot handle it.</summary>
    bool OpenLinkOnPhone(string url);
    event Action<PhoneLink>? LinkArrived;

    /// <summary>Pin or unpin an item/thing on the holding shelf (at most 4 pinned).</summary>
    void Pin(string itemOrThingId, bool pinned);

    /// <summary>Set timed quiet mode on the phone (e.g. 900_000, 3_600_000, or 0 to resume).</summary>
    void SetPhoneQuiet(long durationMs);

    /// <summary>Ask the phone to capture a photo or document scan for this laptop's clipboard.</summary>
    bool RequestPhoneCapture(bool scan);

    /// <summary>Report laptop battery and active media state to the phone.</summary>
    void ReportLaptopState(int? battery, bool charging, bool mediaActive, bool playing, string? mediaTitle, bool muted);

    /// <summary>Remote command from the paired phone: "play-pause", "next", "mute", "lock", or "sleep". Only raised when AllowPhoneControl is true.</summary>
    event Action<string>? PhoneCommandArrived;

    /// <summary>The phone's camera roll, newest first, as far as loaded.</summary>
    IReadOnlyList<Shot> Shots { get; }
    event Action? ShotsChanged;
    void LoadMoreShots();

    /// <summary>Gets the full file into the cache and returns its path. Asking twice shares one download.</summary>
    Task<string> FetchAsync(Shot shot, IProgress<double>? progress = null, CancellationToken cancel = default);

    /// <summary>Moves a fetched shot into the received folder, adds it to Items, returns its lasting path.
    /// Shots kept in one move share <paramref name="batch"/> and say how many they are.</summary>
    Task<string> KeepAsync(Shot shot, CancellationToken cancel = default, string? batch = null, int batchOf = 1);

    /// <summary>Phones that are showing their pairing screen.</summary>
    IReadOnlyList<FoundPhone> Found { get; }
    event Action? FoundChanged;
    void StartFinding();
    void StopFinding();

    PairingState Pairing { get; }
    event Action? PairingChanged;
    void Pair(FoundPhone phone);

    /// <summary>For networks where the phone does not show up by itself: "192.168.1.23" or "192.168.1.23:28740".</summary>
    void PairAddress(string address);
    void AnswerPairing(bool yes);
    void Forget();

    TreySettings Settings { get; }
    event Action? SettingsChanged;
    void Update(TreySettings settings);

    /// <summary>Folder for short-lived files (dropped browser images and the like). Cleaned by the engine.</summary>
    string TempFolder { get; }
}

/// <summary>NoPhone: nothing on the cable. NotAllowed: the phone asks whether this laptop may use USB debugging.</summary>
public enum SetupStep { NoPhone, NotAllowed, Ready, Working, Done, Failed }

public enum SetupPart { App, Copy, Bar, Codes, Awake }
public enum PartState { Waiting, Working, Done, Failed }

/// <param name="Why">
/// When Failed: "adb" (none runs and none is found; goes away by itself once there is one), "apk" (the phone app that came with Trey is missing or unreadable), "old" (Android before 10), "signer" (another Trey is installed), "refused" (the phone did not let it be
/// installed), "full", "guard" (the phone needs "Disable permission monitoring", and shows where), "restart" (that is on and it still refuses), "gone" (cable pulled), "other".
/// </param>
public sealed record SetupItem(SetupPart Part, PartState State, string? Why = null);

/// <summary>Items is empty until it was started. Failed: at least one item is; the others are done.</summary>
public sealed record SetupState(SetupStep Step, string? PhoneName, IReadOnlyList<SetupItem> Items);

/// <summary>The set-up by cable (section 11 of the protocol). Works without a paired phone.</summary>
public interface IPhoneSetup
{
    SetupState State { get; }

    /// <summary>Posted like the events of <see cref="ITrey"/>.</summary>
    event Action? Changed;

    /// <summary>While on, it looks for a phone on the cable about once a second.</summary>
    void Watch(bool on);

    /// <summary>From Ready, Done or Failed. Goes on when Watch is switched off.</summary>
    void Run();
}
