namespace Trey.Shell;

/// <summary>What was dropped or pasted: files (always real paths) or text, never both.</summary>
public sealed record Incoming(IReadOnlyList<string> Files, string? Text)
{
    public static readonly Incoming Nothing = new([], null);
    public bool IsEmpty => Files.Count == 0 && string.IsNullOrEmpty(Text);
}
