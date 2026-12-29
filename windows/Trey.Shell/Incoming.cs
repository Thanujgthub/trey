namespace Trey.Shell;

/// <summary>What was dropped or pasted: files (always real paths) or text, never both. Secret when a password manager marked it as private.
/// Skipped is how many of the files are gone or could not be read.</summary>
public sealed record Incoming(IReadOnlyList<string> Files, string? Text, bool Secret = false, int Skipped = 0)
{
    public static readonly Incoming Nothing = new([], null);
    public bool IsEmpty => Files.Count == 0 && string.IsNullOrEmpty(Text);
}
