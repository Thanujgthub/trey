using System.Globalization;

namespace Trey;

/// <summary>Every string the owner can see.</summary>
static class Words
{
    public const string Looking = "Looking for it", ForgotYou = "The phone forgot this laptop", UpdateBoth = "Update Trey on both";
    public const string Paste = "Paste to phone", Add = "Add files", Folder = "Received folder", Settings = "Settings", Back = "Back";
    public const string EmptyRow = "Drop anything here. It lands on your phone.";
    public const string Waiting = "Goes when the phone is back", Next = "Up next";
    public const string Drop = "Drop to send", Text = "Text", Link = "Link";
    public const string Saved = "Saved. Drag it anywhere.", OnYourPhone = "On your phone", CopiedFromPhone = "Copied from phone", Copied = "Copied";
    public const string Open = "Open", Copy = "Copy", Show = "Show in folder", TryAgain = "Try again", Remove = "Remove", Cancel = "Cancel";
    public const string FindTitle = "Open Trey on your phone", FindSub = "It shows up here by itself when both are on the same Wi-Fi.";
    public const string Connect = "Connect", TypeAddress = "Type its address instead", AddressHint = "192.168.1.23", Address = "Phone address";
    public const string CompareTitle = "Same number on your phone?", Yes = "Yes, connect", No = "No", WaitingPhone = "Waiting for your phone";
    public const string Mirror = "Copy here, paste on phone", MirrorSub = "Text you copy on this laptop";
    public const string Shots = "Phone photos on the bar", ShotsSub = "Newest first, nothing is saved until you use it";
    public const string Autostart = "Start with Windows", AutostartSub = "Keeps the two connected";
    public const string Received = "Received files", Change = "Change", Forget = "Forget", Sure = "Sure?", Quit = "Quit";

    public static string App(string version) => "Trey " + version;

    public static string Via(Lane lane) => lane switch
    {
        Lane.Cable => "cable",
        Lane.Remote => "Tailscale",
        Lane.Wired => "network",
        _ => "Wi-Fi",
    };

    public static string Header(PhoneInfo p) =>
        p.Trouble == "unpaired" ? ForgotYou :
        p.Trouble == "version" ? UpdateBoth :
        p.State != LinkState.Connected ? Looking :
        p.Battery is int b ? $"{b}%, {Via(p.Lane)}" : Via(p.Lane);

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
    // Slower than that it is a heap of tiny files: their count says more.
    static string Rate(IEnumerable<BarItem> set) => set.Max(i => i.BytesPerSecond) is >= 100_000 and var speed ? $", {Size(speed)}/s" : "";
    public static string Moving(long done, long size, IEnumerable<BarItem> set) => $"{Percent(done, size)}%{Rate(set)}";
    public static string Count(int done, int total) => $"{done} of {total}";
    public static string Files(int count) => count == 1 ? "1 file" : $"{count} files";

    public static bool Unfinished(BarItem i) => i.State is ItemState.Moving or ItemState.Waiting;

    /// <summary>How many it will be: the phone tells its files one by one, but says at once how many are coming.</summary>
    public static int Total(IReadOnlyList<BarItem> set) =>
        set.GroupBy(i => i.Batch ?? i.Id).Sum(g => g.Any(Unfinished) ? Math.Max(g.Count(), g.Max(i => i.BatchOf)) : g.Count());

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
    public static string DropInfo(int count, long? bytes) => bytes is long b ? $"{Files(count)}, {Size(b)}" : Files(count);
    public static string Video(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    public static string Code(string code) => code.Length == 6 ? code[..3] + " " + code[3..] : code;

    public static string Why(BarItem i) => i.Why switch
    {
        "gone" => i.Direction == Direction.FromPhone ? "No longer on the phone" : "Could not read this file",
        "full" => i.Direction == Direction.FromPhone ? "This disk is full" : "The phone is full",
        "denied" => "Trey needs photo access on the phone",
        "unwritable" => "Could not save this file",
        _ => "Could not read this file",
    };

    public static string Status(IReadOnlyList<BarItem> set, bool connected)
    {
        var first = set[0];
        int total = Shown(set);
        int Are(ItemState state) => set.Count(i => i.State == state);
        if (Are(ItemState.Moving) > 0)
        {
            return total == 1 ? Moving(first.Done, first.Size, set) : Count(Are(ItemState.Done), total) + Rate(set);
        }
        if (Are(ItemState.Waiting) > 0) return connected ? Next : Waiting;
        if (Are(ItemState.Failed) is > 0 and var failed) return set.Count == 1 ? Why(first) : $"{failed} of {set.Count} failed";
        return (first.Direction == Direction.FromPhone ? "From phone, " : "On phone, ") + Ago(first.At);
    }

    public static string PairFailed(string? why) => why switch
    {
        "closed" => "Trey is not open on the phone. Open it and try again.",
        "version" => UpdateBoth + ".",
        "unreachable" => "Could not reach the phone.",
        "timeout" => "That took too long. Try again.",
        _ => "Not connected. Try again.",
    };

    public static string BarName(BarState state, PhoneInfo p) => "Trey, " + state switch
    {
        BarState.Drop => Drop,
        BarState.Find => FindTitle,
        BarState.Compare => CompareTitle,
        BarState.Settings => Settings,
        _ => p.State == LinkState.Connected ? $"{p.Name} connected, {Header(p)}" : "phone not connected",
    };
}
