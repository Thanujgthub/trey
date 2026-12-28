namespace Trey.Core;

/// <summary>Never trust a name from outside (section 7).</summary>
internal static class Names
{
    const int Longest = 180;
    static readonly string[] Reserved =
        ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", .. Enumerable.Range(0, 10).SelectMany(i => new[] { "COM" + i, "LPT" + i }), "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³"];

    public static string Clean(string name)
    {
        var last = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        // Direction overrides can make "gpj.exe" read as "exe.jpg".
        var clean = new string([.. last.Where(c => !char.IsControl(c) && !"<>:\"|?*".Contains(c) && c is not (>= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069'))]).TrimEnd('.', ' ');
        if (clean.Length > Longest)
        {
            var ext = Path.GetExtension(clean);
            if (ext.Length > 20) ext = "";
            var keep = Longest - ext.Length;
            if (char.IsHighSurrogate(clean[keep - 1])) keep--;
            clean = (clean[..keep] + ext).TrimEnd('.', ' ');
        }
        if (clean.Length == 0) return "file";
        var stem = clean.Split('.')[0].TrimEnd(' ');
        return Reserved.Contains(stem, StringComparer.OrdinalIgnoreCase) ? "_" + clean : clean;
    }

    /// <summary>Moves a file into the folder under a clean free name and returns where it went.</summary>
    public static string MoveInto(string source, string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var clean = Clean(name);
        var ext = Path.GetExtension(clean);
        var stem = clean[..^ext.Length];
        for (var n = 0; ; n++)
        {
            var target = Path.Combine(folder, n == 0 ? clean : $"{stem} ({n}){ext}");
            if (File.Exists(target) || Directory.Exists(target)) continue;
            try { File.Move(source, target); return target; }
            catch (IOException) when (File.Exists(target) && File.Exists(source)) { }
        }
    }

    /// <summary>As a browser marks a download: Office opens it protected, and Windows asks before it runs a program.</summary>
    public static void Mark(string file)
    {
        try { File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        // Drives that are not NTFS have no place for it.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    static readonly Dictionary<string, string> Mimes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png", [".gif"] = "image/gif", [".webp"] = "image/webp",
        [".heic"] = "image/heic", [".bmp"] = "image/bmp", [".mp4"] = "video/mp4", [".mov"] = "video/quicktime", [".mkv"] = "video/x-matroska",
        [".webm"] = "video/webm", [".avi"] = "video/x-msvideo", [".mp3"] = "audio/mpeg", [".m4a"] = "audio/mp4", [".wav"] = "audio/wav",
        [".flac"] = "audio/flac", [".ogg"] = "audio/ogg", [".pdf"] = "application/pdf", [".txt"] = "text/plain", [".zip"] = "application/zip",
        [".apk"] = "application/vnd.android.package-archive",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
    };

    public static string Mime(string name) => Mimes.GetValueOrDefault(Path.GetExtension(name), "application/octet-stream");

    public static ItemKind Kind(string mime) => mime.Split('/')[0] switch
    {
        "image" => ItemKind.Photo,
        "video" => ItemKind.Video,
        "audio" => ItemKind.Audio,
        _ => ItemKind.File,
    };
}
