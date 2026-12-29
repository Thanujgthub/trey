namespace Trey.Shell;

/// <summary>What the formats alone tell. Count is the number of things, 0 when only the drop will tell. Bytes null when unknown.
/// IsText when it is text or a link, IsLink when it is a link or, not being text, a picture with its address, IsFolder when all of it is folders.</summary>
public readonly record struct DropPeek(bool CanSend, int Count, long? Bytes, bool IsText, bool IsLink = false, bool IsFolder = false);
