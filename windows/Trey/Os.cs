using System.Windows.Media.Imaging;
using Trey.Shell;

namespace Trey;

/// <summary>Every call into Windows integration. Demo mode never reaches Trey.Shell.</summary>
static class Os
{
    public static bool Demo;
    public static ClipboardWatcher? Clipboard;

    public static DropPeek Peek(IDataObject data) => Demo ? new DropPeek(true, 3, 24L << 20, false) : DataReader.Peek(data);
    public static Incoming Read(IDataObject data, string temp) => Demo ? Incoming.Nothing : DataReader.Read(data, temp);
    public static Incoming ReadClipboard(string temp) => Demo ? Incoming.Nothing : DataReader.ReadClipboard(temp);
    public static void Open(string what) { if (!Demo) Guard(() => Files.Open(what)); }
    public static void ShowInFolder(string path) { if (!Demo) Guard(() => Files.ShowInFolder(path)); }
    public static void SetText(string text) { if (!Demo) Guard(() => Clipboard?.SetText(text)); }
    public static void SetFiles(IReadOnlyList<string> paths) { if (!Demo) Guard(() => Clipboard?.SetFiles(paths)); }
    public static BitmapSource? Thumbnail(string path, int pixels) => Demo ? null : Files.Thumbnail(path, pixels);

    public static void Drag(DependencyObject source, IReadOnlyList<string> paths, BitmapSource? picture)
    {
        if (!Demo) Guard(() => FileDrag.Start(source, paths, picture));
    }

    public static void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { App.Log(e); }
    }
}
