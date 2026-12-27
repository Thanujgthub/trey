namespace Trey.Core;

internal sealed record Source(string Path, string Dir);

/// <summary>What dropped files and folders expand to.</summary>
internal static class Sources
{
    static readonly EnumerationOptions Walk = new() { AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System, IgnoreInaccessible = true };
    static readonly string[] Junk = ["desktop.ini", "Thumbs.db"];

    public static IEnumerable<Source> Expand(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return []; }
        return Directory.Exists(full) ? Folder(new DirectoryInfo(full), "") : [new Source(full, "")];
    }

    static IEnumerable<Source> Folder(DirectoryInfo folder, string parent)
    {
        var name = folder.Name.TrimEnd('\\', ':');
        var dir = parent.Length == 0 ? name : parent + "/" + name;
        foreach (var file in folder.EnumerateFiles("*", Walk))
            if (!Junk.Contains(file.Name, StringComparer.OrdinalIgnoreCase)) yield return new Source(file.FullName, dir);
        foreach (var child in folder.EnumerateDirectories("*", Walk))
            foreach (var source in Folder(child, dir)) yield return source;
    }
}
