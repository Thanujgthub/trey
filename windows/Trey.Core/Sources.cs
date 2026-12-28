namespace Trey.Core;

internal sealed record Source(string Path, string Dir);

/// <summary>What dropped files and folders expand to.</summary>
internal static class Sources
{
    static readonly EnumerationOptions Walk = new() { AttributesToSkip = FileAttributes.System, IgnoreInaccessible = true };
    static readonly string[] Junk = ["desktop.ini", "Thumbs.db"];

    public static IEnumerable<Source> Expand(string path)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException) { return []; }
        return Directory.Exists(full) ? Folder(new DirectoryInfo(full), "") : [new Source(full, "")];
    }

    /// <summary>Links could lead in circles. OneDrive marks its files the same way, but they lead nowhere else.</summary>
    static bool IsLink(FileSystemInfo i) => i.Attributes.HasFlag(FileAttributes.ReparsePoint) && i.LinkTarget is not null;

    static IEnumerable<Source> Folder(DirectoryInfo folder, string parent)
    {
        var name = folder.Name.TrimEnd('\\', ':');
        var dir = parent.Length == 0 ? name : parent + "/" + name;
        foreach (var file in folder.EnumerateFiles("*", Walk))
            if (!Junk.Contains(file.Name, StringComparer.OrdinalIgnoreCase) && !IsLink(file)) yield return new Source(file.FullName, dir);
        foreach (var child in folder.EnumerateDirectories("*", Walk))
            if (!IsLink(child))
                foreach (var source in Folder(child, dir)) yield return source;
    }
}
