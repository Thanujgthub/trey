using System.Globalization;
using Trey.Shell;

namespace Trey;

/// <summary>Every string the owner can see.</summary>
static class Words
{
    public const string Looking = "Looking for it", ForgotYou = "The phone forgot this laptop", UpdateBoth = "Update Trey on both";
    public const string Paste = "Paste to phone", Add = "Add files", Folder = "Received folder", Settings = "Settings", Back = "Back";
    public const string EmptyRow = "Drop anything here. It lands on your phone.";
    public const string Waiting = "Goes when the phone is back", WaitingFirst = "Goes once a phone is connected", WaitingFrom = "Comes when the phone is back", Next = "Up next";
    public const string Drop = "Drop to send", Text = "Text", Link = "Link";
    public const string Saved = "Saved. Drag it anywhere.", OnYourPhone = "On your phone", CopiedFromPhone = "Copied from phone", Copied = "Copied";
    public const string Open = "Open", Copy = "Copy", Show = "Show in folder", TryAgain = "Try again", Remove = "Remove", Cancel = "Cancel";
    public const string FindTitle = "Open Trey on your phone", FindSub = "It shows up here by itself when both are on the same Wi-Fi.";
    public const string FindApart = "Some Wi-Fi keeps devices apart. Use the phone's hotspot or the cable.";
    public const string PlatformTools = "Get Android SDK Platform-Tools", Selected = "Selected";
    public const string ForgotSub = "Open Trey there to connect again", AgainTitle = "Connect this phone?", AgainSub = "It does not know this laptop yet";
    public const string Connect = "Connect", Connecting = "Connecting", TypeAddress = "Type its address instead", AddressHint = "192.168.1.23", Address = "Phone address";
    public const string CompareTitle = "Same number on your phone?", Yes = "Yes, connect", No = "No", WaitingPhone = "Waiting for your phone";
    public const string Mirror = "Copy here, paste on phone", MirrorSub = "Text and pictures you copy on this laptop";
    public const string Take = "Copy on phone, paste here", TakeSub = "Text and pictures you copy on the phone";
    public const string Screenshots = "Phone screenshots", ScreenshotsSub = "A new one is ready to paste here";
    public const string Codes = "Codes from messages", CodesSub = "Shown here when one arrives. Click copies it";
    public const string NeedsCable = "Needs Set up on the laptop", SetUpPhone = "Set up the phone", SetUpSub = "From this laptop, only once", SetUp = "Set up";
    public const string Screenshot = "Screenshot", ReadyToPaste = "Ready to paste", ScreenshotFromPhone = "Screenshot from your phone", PictureFromPhone = "Picture from your phone", PasteIt = "Paste it with Ctrl+V";
    public const string Ringing = "Ringing", Stop = "Stop", Ring = "Ring", RingPhone = "Ring the phone", StopRinging = "Stop ringing";
    public const string Shots = "Show phone photos", ShotsSub = "Newest first, nothing is saved until you use it", ShotsOff = "Switched off or not allowed on the phone";
    public const string Autostart = "Start with Windows", AutostartSub = "Connects by itself after a restart";
    public const string Received = "Received files", Change = "Change", Forget = "Forget", Sure = "Sure?", Quit = "Quit";
    public const string NothingToPaste = "Nothing to paste", NothingSelected = "Nothing is selected", CouldNotRead = "Could not read this", SaveFirst = "Save it as a file first", Gone = "Moved or deleted";
    public const string CouldNotCopy = "Could not copy", ClipboardBusy = "Another app is using the clipboard";
    public const string OpenOnPhone = "Open on phone", OpensOnPhone = "Opens on your phone", LinkFromPhone = "Link from your phone";
    public const string PinHere = "Pin here", PinOnBar = "Pin on bar", Unpin = "Unpin", ShelfFull = "Four things are pinned already", UnpinOne = "Unpin one first";
    public const string Clips = "Copied lately", NoClips = "What you copy shows up here", SendAsNote = "Send as note";
    public const string WriteNote = "Write a note", NoteHint = "Write or dictate, Enter sends";
    public const string TakePhoto = "Take photo on phone", ScanDocument = "Scan document on phone", WaitingCamera = "Waiting for phone camera", NoCamera = "The phone cannot do that now";
    public const string Photo = "Photo", Scan = "Scan", ReadyAsFile = "Ready to paste as a file", PhotoFromPhone = "Photo from your phone", ScanFromPhone = "Scan from your phone";
    public const string Quiet15 = "Quiet for 15 min", Quiet60 = "Quiet for 1 hour", EndQuiet = "End quiet";
    public const string IncomingCall = "Incoming call", ChargeIt = "Time to charge it", BatteryFull = "The phone is fully charged", Unplug = "You can unplug it";
    public const string CopySmaller = "Copy smaller", CouldNotShrink = "Could not make it smaller", GettingPhoto = "Getting the last photo";
    public const string GoneOrLocked = "Moved, deleted or in use";
    public const string AutoOpen = "Open links from the phone", AutoOpenSub = "In your browser, without asking first";
    public const string PauseCalls = "Pause music for calls", PauseCallsSub = "It goes on after the call";
    public const string Battery = "Battery of the phone", BatterySub = "Says when it is low or full";
    public const string Follow = "Bar follows the pointer", FollowSub = "To the screen you are using";
    public const string Shortcuts = "Shortcuts in every app", ShortcutsSub = "Alt+Shift with S send, P photo, T bar";
    public const string ShortcutsTip = "Alt+Shift+S sends what is selected in Explorer, or what was copied\nAlt+Shift+P puts the phone's last photo on the clipboard\nAlt+Shift+T opens and closes the bar";
    public const string Control = "Phone controls this laptop", ControlSub = "Music, sound, lock and sleep";

    public static string SentTo(string phone) => "Sent to " + phone;
    public static string WaitingFor(string phone) => "Waiting for " + phone;
    public static string LinkFrom(string phone) => "Link from " + phone;
    public static string LeftOut(int count) => count == 1 ? "1 file was left out" : $"{count} files were left out";
    public static string BatteryLow(int percent) => $"The phone is at {percent}%";
    public static string ShortcutsTaken(string letters) => $"Another app has Alt+Shift+{string.Join(" and ", letters.ToCharArray())}";
    public static string ClipFrom(ClipItem clip) => (clip.From == Direction.FromPhone ? "On the phone, " : "Here, ") + Ago(clip.At);
    public static string Caller(PhoneCall call) => string.Join(", ", new[] { call.From, call.App }.Where(s => s.Length > 0));

    /// <summary>Of a web address, where it leads. In plain letters, so that no other alphabet can look like a name that is known.</summary>
    public static string Site(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? Short(uri.IdnHost) : Link;

    public const string OnClipboard = "On the phone's clipboard", CouldNotSend = "Could not send this", Private = "••••••••";

    public const string OpenApp = "Open Trey", OpenTheWindow = "Open the window", ClipboardButton = "Clipboard", FilesButton = "Files";
    public const string AwayTitle = "It connects by itself", AwaySub = "Same Wi-Fi or the cable is enough. What you drop here goes when the phone is back.";
    public const string DeniedTitle = "Photos are off on the phone", DeniedSub = "Allow photos for Trey there and they show up here.";
    public const string ShotsSwitchedOff = "Phone photos are switched off", ShowThem = "Show them";
    public const string NoPhotos = "No photos yet", NoPhotosSub = "New ones on the phone show up here by themselves.";
    public const string ShowApk = "Install it by hand? Show Trey.apk", SetUpByCable = "Not on the phone yet? Set it up from here";
    public const string Waits1 = "Waiting for the phone", Waits1Sub = "Use the cable you charge it with, or connect with wireless debugging.", Look = "Look at the phone", LookSub = "Press Allow there.", ReadySub = "Trey does the rest.";
    public const string SetupOffline = "Phone is offline", SetupOfflineSub = "Reconnect the cable or toggle wireless debugging, then try again.";
    public const string SetupAuthorizing = "Waiting for authorization", SetupAuthorizingSub = "Keep the phone unlocked while it checks this laptop.";
    public const string SetupUnavailable = "Phone is not ready", SetupUnavailableSub = "Unlock the phone and return to the normal Android screen.";
    public const string SetupError = "Could not reach the phone", SetupErrorSub = "Check the cable or wireless debugging connection.";
    public const string SetupViaUsb = "USB debugging", SetupViaWifi = "Wireless debugging (Wi-Fi)";
    public const string WirelessToggle = "Use wireless debugging (Wi-Fi)";
    public const string WirelessHide = "Hide wireless debugging";
    public const string WirelessPairTitle = "Pair with code (first time)";
    public const string WirelessPairHint = "192.168.1.23:37123";
    public const string WirelessCodeHint = "6-digit code";
    public const string WirelessPair = "Pair";
    public const string WirelessConnectTitle = "Connect endpoint";
    public const string WirelessConnectHint = "192.168.1.23:41235";
    public const string WirelessConnect = "Connect";
    public const string MayAsk = "The phone may ask whether to install it.";
    public const string OneTap = "One tap is left", OneTapSub = "The phone asks about device logs. Press Allow one-time access.", DebuggingOff = "USB debugging can be switched off again.";
    public const string WirelessOff = "Switch Wireless debugging off now. Trey does not need it any more.";
    public const string OldPatch = "The Android security patch on this device is older than May 2026. Use a USB cable for the set-up, not Wireless debugging.";

    public static readonly (string Title, string Sub)[] Steps =
    [
        ("Switch on developer options", "On the phone: Settings, About device, Version. Tap Version number seven times."),
        ("Switch on USB debugging", "Search for it in Settings. On realme, OnePlus and OPPO also switch on \"Disable permission monitoring\"."),
        ("Plug in the cable", "The phone asks whether this laptop may do that. Press Allow."),
    ];

    public static string Name(SetupPart part) => part switch
    {
        SetupPart.App => App(Trey.App.Version),
        SetupPart.Copy => "Copy there, paste here",
        SetupPart.Bar => "The bar at its edge",
        SetupPart.Codes => "Codes",
        _ => "Stays connected",
    };

    public static string SetupFailed(string? why) => why switch
    {
        "signer" => "Remove the Trey that is on the phone, then try again",
        "refused" => "The phone did not let Trey be installed. Look at it and try again",
        "full" => "The phone is full",
        "guard" => "On the phone, switch on \"Disable permission monitoring\" in the developer options. Trey then goes on by itself",
        "restart" => "The phone still refuses. Restart it, then try again",
        "gone" => "The connection was lost. Reconnect and try again",
        "offline" => "The phone went offline. Reconnect USB or wireless debugging and try again",
        "unauthorized" => "The phone stopped allowing debugging. Unlock it, allow this laptop, and try again",
        "old" => "This phone needs Android 10 or newer",
        "adb" => "The set-up needs adb from Google, and it is not on this laptop. Put its files in a folder \"adb\" beside Trey.exe, then try again",
        "apk" => "The phone app that came with Trey is missing or cannot be read. Install Trey on this laptop again",
        _ => "That did not work. Try again",
    };

    /// <summary>The phone has something the cable can give it: a permission, or a newer Trey.</summary>
    public static bool NeedsSetUp(PhoneInfo p) =>
        p.State == LinkState.Connected && (p.Lacks != Lacks.Nothing || Version.TryParse(p.App, out var has) && has < Version.Parse(Trey.App.Version));

    public static string App(string version) => "Trey " + version;

    public static string Via(Lane lane) => lane switch
    {
        Lane.Cable => "cable",
        Lane.Remote => "Tailscale",
        Lane.Wired => "network",
        _ => "Wi-Fi",
    };

    public static string Header(PhoneInfo p, bool shots = false) =>
        p.Trouble == "unpaired" ? ForgotYou :
        p.Trouble == "version" ? UpdateBoth :
        p.State != LinkState.Connected ? Looking :
        (p.Battery is int b ? $"{b}%, {Via(p.Lane)}" : Via(p.Lane)) + (shots && !p.HasShots ? ", photos off on the phone" : "");

    /// <summary>Title and second line of the pairing panel: no phone yet, one that forgot this laptop, or one that never knew it.</summary>
    public static (string Title, string Sub) Find(PhoneInfo p) =>
        p.State == LinkState.Unpaired ? (FindTitle, FindSub) : p.Trouble == "unpaired" ? (ForgotYou, ForgotSub) : (AgainTitle, AgainSub);

    public static string ConnectedOver(PhoneInfo p) => p.State != LinkState.Connected ? Looking : "Connected over " + Via(p.Lane);

    public static string Ago(DateTimeOffset at)
    {
        var now = DateTimeOffset.Now;
        var span = now - at;
        if (span.TotalMinutes < 1) return "just now";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} min";
        if (at.LocalDateTime.Date == now.LocalDateTime.Date) return $"{(int)span.TotalHours} h";
        if (at.LocalDateTime.Date == now.LocalDateTime.Date.AddDays(-1)) return "yesterday";
        return at.LocalDateTime.ToString("d MMM", CultureInfo.InvariantCulture);
    }

    public static string Size(long bytes)
    {
        string[] units = ["KB", "MB", "GB", "TB"];
        double v = Math.Max(bytes, 0) / 1024.0;
        int u = 0;
        while (v >= 999.5 && u < units.Length - 1) { v /= 1024; u++; }
        return v.ToString(v < 10 && u > 0 ? "0.#" : "0", CultureInfo.InvariantCulture) + " " + units[u];
    }

    public static int Percent(long done, long size) => size <= 0 ? 0 : (int)Math.Clamp(done * 100 / size, 0, 100);
    static (string? Thing, long Speed, long At) pace;

    static string Rate(IReadOnlyList<BarItem> set)
    {
        var thing = set.FirstOrDefault()?.Thing;
        var speed = set.Select(i => i.BytesPerSecond).DefaultIfEmpty().Max();
        var now = Environment.TickCount64;
        // Every file of a batch starts without a pace: until it has one, that of the file before it stays. Not for long, and a single file without one stands still.
        if (speed > 0) pace = (thing, speed, now);
        else if (pace.Thing == thing && now - pace.At < 2000 && set[0].BatchOf > 1) speed = pace.Speed;
        // Slower than that it is a heap of tiny files: their count says more.
        return speed >= 100_000 ? $", {Size(speed)}/s" : "";
    }

    public static string Moving(long done, long size, IReadOnlyList<BarItem> set)
    {
        var line = $"{Percent(done, size)}%{Rate(set)}";
        // Core measures half a second before giving a speed and resets it after a stall.
        // Never estimate from a previous file's pace, or for one member of a batch.
        if (set is [{ State: ItemState.Moving, BatchOf: 1, BytesPerSecond: >= 100_000 } item])
        {
            double seconds = (size - done) / (double)item.BytesPerSecond;
            if (seconds >= 60) line += $", {Math.Ceiling(seconds / 60)} min";
        }
        return line;
    }

    public static string Photos(int count) => $"{count} photos";
    public static string Count(int done, int total) => $"{done} of {total}";
    public static string Files(int count) => count == 1 ? "1 file" : $"{count} files";

    public static bool Unfinished(BarItem i) => i.State is ItemState.Moving or ItemState.Waiting;

    /// <summary>Under way, also between two files of a batch.</summary>
    public static bool Runs(IEnumerable<BarItem> set, LinkState link) =>
        set.Any(i => i.State == ItemState.Moving || i.State == ItemState.Waiting && link == LinkState.Connected) || set.GroupBy(i => i.Thing).Any(Growing);

    // A batch comes on the list file by file, and a small one can be done before the next is there.
    static bool Growing(IGrouping<string, BarItem> thing) =>
        thing.First() is { BatchOf: > 3 } newest && (DateTimeOffset.Now - newest.At).TotalSeconds is >= 0 and < 1 && thing.Count() < newest.BatchOf;

    /// <summary>How many it will be: the phone tells its files one by one, but says at once how many are coming.</summary>
    public static int Total(IReadOnlyList<BarItem> set) =>
        set.GroupBy(i => i.Batch ?? i.Id).Sum(g => g.Any(Unfinished) || Growing(g) ? Math.Max(g.Count(), g.Max(i => i.BatchOf)) : g.Count());

    static int Shown(IReadOnlyList<BarItem> set) => set.Count > 1 || set[0].BatchOf > 3 ? Total(set) : 1;

    public static string Title(IReadOnlyList<BarItem> set)
    {
        int total = Shown(set);
        if (total == 1) return set[0].Kind == ItemKind.Link ? Short(set[0].Name) : set[0].Name;
        return set.All(i => i.Kind == ItemKind.Photo) ? Photos(total) : set.All(i => i.Kind == ItemKind.Video) ? $"{total} videos" : Files(total);
    }

    static string Short(string link)
    {
        foreach (var start in new[] { "https://", "http://", "www." })
            if (link.StartsWith(start, StringComparison.OrdinalIgnoreCase)) link = link[start.Length..];
        return link.TrimEnd('/');
    }

    /// <param name="to">The phone it goes to, when there are several. First, so that a long line does not cut it off.</param>
    public static string DropInfo(DropPeek p, LinkState link, string? to)
    {
        var what = p.IsLink ? p.IsText ? Link : "Link or picture" : p.IsText ? Text
            : p.Count == 0 ? "Files"
            : p.IsFolder ? p.Count == 1 ? "1 folder" : $"{p.Count} folders"
            : p.Bytes is long b ? $"{Files(p.Count)}, {Size(b)}"
            : p.Count == 1 ? Files(1) : $"{p.Count} things";
        if (to is not null) what = $"To {to}. {what}";
        return link == LinkState.Connected ? what : $"{what}. {Waits(Direction.ToPhone, link)}";
    }

    static string Waits(Direction direction, LinkState link) =>
        link == LinkState.Connected ? Next : direction == Direction.FromPhone ? WaitingFrom : link == LinkState.Unpaired ? WaitingFirst : Waiting;

    /// <summary>What there is to see of a longer text.</summary>
    public static string Line(string text)
    {
        var line = text.TrimStart().Split('\n', 2)[0].TrimEnd();
        return line.Length > 100 ? line[..100] : line;
    }

    public static string Part(double part) => part.ToString("0%", CultureInfo.InvariantCulture);
    public static string Video(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    public static string Code(string code) => code.Length is 4 or 6 or 8 ? code.Insert(code.Length / 2, " ") : code;

    /// <summary>For when Windows does not keep the bar out of a shared screen.</summary>
    public static string Dots(string code) => string.Concat(Code(code).Select(c => c == ' ' ? ' ' : '•'));

    public static string Why(string? why, Direction direction) => why switch
    {
        "gone" => direction == Direction.FromPhone ? "No longer on the phone" : "Could not read this file",
        "full" => direction == Direction.FromPhone ? "This disk is full" : "The phone is full",
        "denied" => "No photo access on the phone",
        "unwritable" => "Could not save this file",
        "corrupt" => "Damaged on the way. Try again",
        _ => "Could not read this file",
    };

    /// <summary>Of a photo that could not be fetched or kept. What the phone and the pipe do not name is this laptop's own trouble with the file.</summary>
    public static string Why(Exception e) =>
        Why(e is IOException { Message: "gone" or "full" or "denied" or "corrupt" or "unreadable" or "bad" } ? e.Message : "unwritable", Direction.FromPhone);

    public static string Status(IReadOnlyList<BarItem> set, LinkState link)
    {
        var first = set[0];
        int total = Shown(set);
        int Are(ItemState state) => set.Count(i => i.State == state);
        if (Are(ItemState.Moving) > 0 || Are(ItemState.Done) > 0 && Runs(set, link))
        {
            return total == 1 ? Moving(first.Done, first.Size, set) : Count(Are(ItemState.Done), total) + Rate(set);
        }
        if (set.FirstOrDefault(i => i.State == ItemState.Waiting) is { } waiting) return Waits(waiting.Direction, link);
        if (Are(ItemState.Failed) is > 0 and var failed)
            return set.Select(i => i.State == ItemState.Failed ? Why(i.Why, i.Direction) : null).Distinct().ToList() is [{ } same] ? same : $"{failed} of {set.Count} failed";
        return (first.Direction == Direction.FromPhone ? "From phone, " : "On phone, ") + Ago(first.At);
    }

    /// <summary>Second line in Live once nothing of it moves any more.</summary>
    public static string Ended(IReadOnlyList<BarItem> set, LinkState link) =>
        set.Any(i => i.State != ItemState.Done) ? Status(set, link)
        : set[0].Direction == Direction.ToPhone ? OnYourPhone
        : set[0].Path is not null ? Saved : Status(set, link);

    public static string PairFailed(string? why) => why switch
    {
        "closed" => "Trey is not open on the phone. Open it and try again.",
        "version" => UpdateBoth + ".",
        "unreachable" => "Could not reach the phone.",
        "timeout" => "That took too long. Try again.",
        _ => "Not connected. Try again.",
    };

    public static string BarName(BarState state, PhoneInfo p, bool missed) => "Trey, " + state switch
    {
        BarState.Drop => Drop,
        BarState.Find => Find(p).Title,
        BarState.Compare => CompareTitle,
        BarState.Settings => Settings,
        _ => (p.State == LinkState.Connected ? $"{p.Name} connected, {Header(p)}" : "phone not connected") + (missed ? ", something did not arrive" : ""),
    };
}
