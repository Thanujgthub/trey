namespace Trey.Shell;

/// <summary>Count is the number of things, Bytes null when unknown. IsText when it is text or a link, IsLink when it surely is a link, IsFolder when all of it is folders.</summary>
public readonly record struct DropPeek(bool CanSend, int Count, long? Bytes, bool IsText, bool IsLink = false, bool IsFolder = false);
