// Signatures only. The Shell builder replaces this file with real ones, one file per type.
#pragma warning disable CS0414, CS0067
using System.Windows;
using System.Windows.Media.Imaging;

namespace Trey.Shell;

/// <summary>What was dropped or pasted: files (always real paths) or text, never both.</summary>
public sealed record Incoming(IReadOnlyList<string> Files, string? Text)
{
    public static readonly Incoming Nothing = new([], null);
    public bool IsEmpty => Files.Count == 0 && string.IsNullOrEmpty(Text);
}

/// <summary>Count is the number of things, Bytes null when unknown. IsText when it is text or a link.</summary>
public readonly record struct DropPeek(bool CanSend, int Count, long? Bytes, bool IsText);

public static class DataReader
{
    /// <summary>Cheap look while the pointer is moving. Never extracts anything, never blocks.</summary>
    public static DropPeek Peek(IDataObject data) => throw new NotImplementedException();

    /// <summary>Full read. Things without a path (browser images, mail attachments, bitmaps) are written to tempFolder first.</summary>
    public static Incoming Read(IDataObject data, string tempFolder) => throw new NotImplementedException();

    /// <summary>Same for whatever is on the clipboard now.</summary>
    public static Incoming ReadClipboard(string tempFolder) => throw new NotImplementedException();
}

public static class FileDrag
{
    /// <summary>System drag of real files into any app. Copy only, never move. Returns after the drop or cancel; true when something took them.</summary>
    public static bool Start(DependencyObject source, IReadOnlyList<string> paths, BitmapSource? picture) => throw new NotImplementedException();
}

/// <summary>Create on the UI thread.</summary>
public sealed class ClipboardWatcher : IDisposable
{
    /// <summary>Plain text was copied by the owner. Not raised for our own writes or for content marked private (password managers).</summary>
    public event Action<string>? TextCopied;
    public void SetText(string text) => TextCopied?.Invoke(text);
    public void SetFiles(IReadOnlyList<string> paths) => throw new NotImplementedException();
    public void Dispose() { }
}

/// <summary>What the app in front does on the bar's screen.</summary>
public enum Front { Normal, Maximized, FullScreen }

/// <summary>Create on the UI thread. Changed comes on the UI thread.</summary>
public sealed class FrontWatcher : IDisposable
{
    public Front Front => Front.Normal;
    public event Action<Front>? Changed;
    public void Dispose() => Changed = null;
}

/// <summary>Resume from sleep, unlock, or the owner coming back.</summary>
public sealed class WakeWatcher : IDisposable
{
    public event Action? Woke;
    public void Dispose() => Woke = null;
}

public static class Startup
{
    /// <summary>Current user's Run key. Command line: "exe" --background.</summary>
    public static void SetAutostart(bool on) => throw new NotImplementedException();
    /// <summary>Explorer, right click, Send to, Trey.</summary>
    public static void EnsureSendTo() => throw new NotImplementedException();
}

/// <summary>One Trey per user. A second start hands over its arguments and leaves.</summary>
public sealed class SingleInstance : IDisposable
{
    /// <summary>Null when another Trey already runs; args were handed to it.</summary>
    public static SingleInstance? TryOwn(string[] args) => throw new NotImplementedException();
    /// <summary>Arguments from a later start. Comes on the thread pool.</summary>
    public event Action<string[]>? Called;
    public void Dispose() => Called = null;
}

public static class Files
{
    public static void Open(string pathOrLink) => throw new NotImplementedException();
    public static void ShowInFolder(string path) => throw new NotImplementedException();
    /// <summary>Explorer's own thumbnail, or its icon. Frozen, usable from any thread. Null when the file is gone.</summary>
    public static BitmapSource? Thumbnail(string path, int pixels) => throw new NotImplementedException();
}

public static class BarWindow
{
    /// <summary>Call once the window has a handle: above everything, not in taskbar or Alt+Tab, never takes focus.</summary>
    public static void Apply(Window window) => throw new NotImplementedException();
    /// <summary>Put it back above other topmost windows.</summary>
    public static void Raise(Window window) => throw new NotImplementedException();
}
