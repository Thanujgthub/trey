namespace Trey.Shell;

/// <summary>Count is the number of things, Bytes null when unknown. IsText when it is text or a link.</summary>
public readonly record struct DropPeek(bool CanSend, int Count, long? Bytes, bool IsText);
