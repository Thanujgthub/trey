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
    public static Hotkeys? Hotkeys;
    static (string What, long At) opened;

    /// <summary>Settings, Accessibility, Text size: 1 to 2.25.</summary>
    public static double TextSize => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", null) is int percent and > 100 ? percent / 100.0 : 1;

    public static DropPeek Peek(IDataObject data) => Demo ? new DropPeek(true, 3, 24L << 20, false) : DataReader.Peek(data);
    public static Task<Incoming> Take(IDataObject data, string temp) => Demo ? Task.FromResult(Incoming.Nothing) : DataReader.Take(data, temp);
    public static Incoming ReadClipboard(string temp) => Demo ? Incoming.Nothing : DataReader.ReadClipboard(temp);
    public static void ShowInFolder(string path) { if (!Demo) Guard(() => Files.ShowInFolder(path)); }

    /// <summary>Environment.TickCount64 when the owner last copied something here, in Trey or in any other app.</summary>
    public static long OwnerCopied = long.MinValue / 2;

    /// <summary>False when they are not on the clipboard, null when something copied since then stays there.</summary>
    public static async Task<bool?> SetFiles(IReadOnlyList<string> paths, bool fromPhone = false)
    {
        bool? set = Demo;
        try { if (!Demo) set = await ClipboardWatcher.SetFiles(paths, fromPhone); }
        catch (Exception e) { App.Log(e); }
        if (set == true && !fromPhone) OwnerCopied = Environment.TickCount64;
        return set;
    }

    /// <summary>Done once no app is in the middle of changing the clipboard: a dictation tool would paste what is put there now.</summary>
    public static Task Settled => Clipboard?.Settled ?? Task.CompletedTask;

    /// <summary>A JPEG of at most 1600 pixels without where it was taken. Null when it cannot be read.</summary>
    public static Task<string?> Smaller(string path, string temp) => Demo ? Task.FromResult<string?>(path) : Task.Run(() => SmallPicture.Make(path, temp));
    public static BitmapSource? Thumbnail(string path, int pixels) => Demo ? null : Files.Thumbnail(path, pixels);

    /// <summary>A double click opens it once.</summary>
    public static void Open(string what)
    {
        if (opened.What == what && Environment.TickCount64 - opened.At < 1000) return;
        opened = (what, Environment.TickCount64);
        if (!Demo) Guard(() => Files.Open(what));
    }

    /// <summary>For what came as a link from anywhere: never a file or a program. False when it is no web address.</summary>
    public static bool OpenWebUrl(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return false;
        Open(uri.AbsoluteUri);
        return true;
    }

    /// <summary>False when it is not on the clipboard.</summary>
    public static bool SetText(string text, bool secret = false, bool fromPhone = false)
    {
        bool set = Demo;
        if (!Demo) Guard(() => set = Clipboard?.SetText(text, secret, fromPhone) == true);
        if (set && !fromPhone) OwnerCopied = Environment.TickCount64;
        return set;
    }

    /// <summary>How many of them are gone and stayed behind.</summary>
    public static int Drag(DependencyObject source, IReadOnlyList<string> paths, BitmapSource? picture)
    {
        int gone = 0;
        if (!Demo) Guard(() => gone = FileDrag.Start(source, paths, picture));
        return gone;
    }

    public static void DragText(DependencyObject source, string text, bool link, bool masked)
    {
        if (!Demo) Guard(() => FileDrag.StartText(source, text, link, masked));
    }

    public static void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { App.Log(e); }
    }
}
