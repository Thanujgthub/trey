using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Trey.Shell;

namespace Trey;

/// <summary>Every call into Windows integration. Demo mode never reaches Trey.Shell.</summary>
static class Os
{
    public static bool Demo;
    public static ClipboardWatcher? Clipboard;
    public static WakeWatcher? Wake;
    static (string What, long At) opened;

    /// <summary>Settings, Accessibility, Text size: 1 to 2.25.</summary>
    public static double TextSize => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", null) is int percent and > 100 ? percent / 100.0 : 1;

    public static DropPeek Peek(IDataObject data) => Demo ? new DropPeek(true, 3, 24L << 20, false) : DataReader.Peek(data);
    public static Incoming Read(IDataObject data, string temp) => Demo ? Incoming.Nothing : DataReader.Read(data, temp);
    public static Incoming ReadClipboard(string temp) => Demo ? Incoming.Nothing : DataReader.ReadClipboard(temp);
    public static void ShowInFolder(string path) { if (!Demo) Guard(() => Files.ShowInFolder(path)); }

    /// <summary>Environment.TickCount64 when the owner last copied something here, in Trey or in any other app.</summary>
    public static long OwnerCopied = long.MinValue / 2;

    /// <summary>False when they are not on the clipboard, null when something copied since then stays there.</summary>
    public static async Task<bool?> SetFiles(IReadOnlyList<string> paths, bool fromPhone = false)
    {
        if (!fromPhone) OwnerCopied = Environment.TickCount64;
        if (Demo) return true;
        try { return await ClipboardWatcher.SetFiles(paths); }
        catch (Exception e) { App.Log(e); return false; }
    }
    public static BitmapSource? Thumbnail(string path, int pixels) => Demo ? null : Files.Thumbnail(path, pixels);

    /// <summary>A double click opens it once.</summary>
    public static void Open(string what)
    {
        if (opened.What == what && Environment.TickCount64 - opened.At < 1000) return;
        opened = (what, Environment.TickCount64);
        if (!Demo) Guard(() => Files.Open(what));
    }

    /// <summary>False when it is not on the clipboard.</summary>
    public static bool SetText(string text, bool secret = false, bool fromPhone = false)
    {
        if (!fromPhone) OwnerCopied = Environment.TickCount64;
        bool set = Demo;
        if (!Demo) Guard(() => set = Clipboard?.SetText(text, secret) == true);
        return set;
    }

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
