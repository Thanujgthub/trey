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
    public const string ForgotSub = "Open Trey there to connect again", AgainTitle = "Connect this phone?", AgainSub = "It does not know this laptop yet";
    public const string Connect = "Connect", Connecting = "Connecting", TypeAddress = "Type its address instead", AddressHint = "192.168.1.23", Address = "Phone address";
    public const string CompareTitle = "Same number on your phone?", Yes = "Yes, connect", No = "No", WaitingPhone = "Waiting for your phone";
    public const string Mirror = "Copy here, paste on phone", MirrorSub = "Text and pictures you copy on this laptop";
    public const string Take = "Copy on phone, paste here", TakeSub = "Text and pictures you copy on the phone";
    public const string Screenshots = "Phone screenshots", ScreenshotsSub = "A new one is ready to paste here";
    public const string Codes = "Codes from messages", CodesSub = "Shown here when one arrives. Click copies it";
    public const string NeedsCable = "Needs the set-up by cable", SetUpPhone = "Set up the phone", SetUpSub = "By cable, only once", SetUp = "Set up";
    public const string Screenshot = "Screenshot", ReadyToPaste = "Ready to paste", ScreenshotFromPhone = "Screenshot from your phone", PictureFromPhone = "Picture from your phone", PasteIt = "Paste it with Ctrl+V";
    public const string Ringing = "Ringing", Stop = "Stop", Ring = "Ring", RingPhone = "Ring the phone", StopRinging = "Stop ringing";
    public const string Shots = "Show phone photos", ShotsSub = "Newest first, nothing is saved until you use it", ShotsOff = "Switched off or not allowed on the phone";
    public const string Autostart = "Start with Windows", AutostartSub = "Connects by itself after a restart";
    public const string Received = "Received files", Change = "Change", Forget = "Forget", Sure = "Sure?", Quit = "Quit";
    public const string NothingToPaste = "Nothing to paste", CouldNotRead = "Could not read this", SaveFirst = "Save it as a file first", Gone = "Moved or deleted";
    public const string CouldNotCopy = "Could not copy", ClipboardBusy = "Another app is using the clipboard";
    public const string OnClipboard = "On the phone's clipboard", CouldNotSend = "Could not send this", Private = "••••••••";

    public const string OpenApp = "Open Trey", OpenTheWindow = "Open the window", ClipboardButton = "Clipboard", FilesButton = "Files";
    public const string AwayTitle = "It connects by itself", AwaySub = "Same Wi-Fi or the cable is enough. What you drop here goes when the phone is back.";
    public const string DeniedTitle = "Photos are off on the phone", DeniedSub = "Allow photos for Trey there and they show up here.";
    public const string ShotsSwitchedOff = "Phone photos are switched off", ShowThem = "Show them";
    public const string NoPhotos = "No photos yet", NoPhotosSub = "New ones on the phone show up here by themselves.";
    public const string ShowApk = "No cable? Show Trey.apk", SetUpByCable = "Not on the phone yet? Set it up with the cable";
    public const string Waits1 = "Waiting for the phone", Waits1Sub = "Use the cable you charge it with.", Look = "Look at the phone", LookSub = "Press Allow there.", ReadySub = "Trey does the rest.";
    public const string MayAsk = "The phone may ask whether to install it.";
    public const string OneTap = "One tap is left", OneTapSub = "The phone asks about device logs. Press Allow one-time access.", DebuggingOff = "USB debugging can be switched off again.";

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
        "gone" => "The cable came off. Plug it in and try again",
        "old" => "This phone needs Android 10 or newer",
        "adb" => "Part of Trey is missing on this laptop. Install it again",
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
    static (string? Thing, long Speed) pace;

    static string Rate(IReadOnlyList<BarItem> set)
    {
        var thing = set.FirstOrDefault()?.Thing;
        var speed = set.Select(i => i.BytesPerSecond).DefaultIfEmpty().Max();
        // Every file starts without a pace: until it has one, that of the file before it stays.
        if (speed > 0) pace = (thing, speed);
        else if (pace.Thing == thing) speed = pace.Speed;
        // Slower than that it is a heap of tiny files: their count says more.
        return speed >= 100_000 ? $", {Size(speed)}/s" : "";
    }

    public static string Moving(long done, long size, IReadOnlyList<BarItem> set) => $"{Percent(done, size)}%{Rate(set)}";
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
        return set.All(i => i.Kind == ItemKind.Photo) ? $"{total} photos" : set.All(i => i.Kind == ItemKind.Video) ? $"{total} videos" : Files(total);
    }

    static string Short(string link)
    {
        foreach (var start in new[] { "https://", "http://", "www." })
            if (link.StartsWith(start, StringComparison.OrdinalIgnoreCase)) link = link[start.Length..];
        return link.TrimEnd('/');
    }

    public static string DropInfo(DropPeek p, LinkState link)
    {
        var what = p.IsLink ? Link : p.IsText ? Text
            : p.IsFolder ? p.Count == 1 ? "1 folder" : $"{p.Count} folders"
            : p.Bytes is long b ? $"{Files(p.Count)}, {Size(b)}"
            : p.Count == 1 ? Files(1) : $"{p.Count} things";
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

    public static string Why(string? why, Direction direction) => why switch
    {
        "gone" => direction == Direction.FromPhone ? "No longer on the phone" : "Could not read this file",
        "full" => direction == Direction.FromPhone ? "This disk is full" : "The phone is full",
        "denied" => "No photo access on the phone",
        "unwritable" => "Could not save this file",
        _ => "Could not read this file",
    };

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
