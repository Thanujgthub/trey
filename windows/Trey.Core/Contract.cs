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
public sealed record PhoneCode(string Code, string From, string App, DateTimeOffset At);

/// <summary>A picture for this laptop's clipboard, as a file: copied on the phone, or a screenshot just taken there.
/// Offered is Environment.TickCount64 of when the phone told of it: fetching it takes a while.</summary>
public sealed record PhonePicture(string Path, byte[] Thumb, bool Screenshot, long Offered);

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

    /// <summary>So does a new screenshot there.</summary>
    public bool TakeScreenshots { get; init; } = true;
    public bool ShowCodes { get; init; } = true;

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

    /// <summary>Text or a link as an item on the bar. Also lands on the phone's clipboard.</summary>
    void SendText(string text);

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

    /// <summary>The phone's camera roll, newest first, as far as loaded.</summary>
    IReadOnlyList<Shot> Shots { get; }
    event Action? ShotsChanged;
    void LoadMoreShots();

    /// <summary>Gets the full file into the cache and returns its path. Asking twice shares one download.</summary>
    Task<string> FetchAsync(Shot shot, IProgress<double>? progress = null, CancellationToken cancel = default);

    /// <summary>Moves a fetched shot into the received folder, adds it to Items, returns its lasting path.</summary>
    Task<string> KeepAsync(Shot shot, CancellationToken cancel = default);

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
/// When Failed: "adb" (it is missing), "old" (Android before 10), "signer" (another Trey is installed), "refused" (the phone did not let it be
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
