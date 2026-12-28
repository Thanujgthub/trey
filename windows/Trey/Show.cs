using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Trey.Shell;

namespace Trey;

/// <summary>Whoever shows Trey: the bar and the window.</summary>
interface IShow
{
    ITrey Trey { get; }
    Note? Note { get; }
    void Say(string title, string? sub = null, bool fail = false, double seconds = 3);
    void Send(Incoming what);
    void Menu(FrameworkElement owner, ContextMenu context, Action<ContextMenu>? fill = null);
    void DragOut(DependencyObject source, IReadOnlyList<string> paths, BitmapSource? picture);
    void Modal(Action dialog);
    void ShowSettings(bool on);
    void ShowSetup(bool on);
    void TakeKeys();
}

/// <summary>Something short said for a moment.</summary>
sealed record Note(string Title, string? Sub, bool Fail)
{
    public string Line => Fail && Sub is not null ? $"{Title}. {Sub}" : Title;

    // A picture from the phone: what it looks like, the file that can be dragged out, and the button that puts it on the clipboard.
    public byte[]? Thumb { get; init; }
    public string? Path { get; init; }
    public Action? Copy { get; init; }

    /// <summary>It shows what was copied on the phone: that stays out of a shared screen.</summary>
    public bool Hidden { get; init; }

    /// <summary>For a screen reader, all of it, but never a password.</summary>
    public string Aloud => Sub is null or Words.Private ? Title : $"{Title}, {Sub}";
}

/// <summary>What the bar and the window do alike.</summary>
static class Shows
{
    /// <summary>A drag of our own is under way: neither the bar nor the window takes it.</summary>
    static bool dragging;
    static readonly HashSet<IShow> finding = [];

    /// <summary>StartFinding is one switch, and two want it.</summary>
    public static void Find(IShow who, bool on)
    {
        bool was = finding.Count > 0;
        if (on) finding.Add(who); else finding.Remove(who);
        if (was == finding.Count > 0) return;
        if (on) who.Trey.StartFinding(); else who.Trey.StopFinding();
    }

    /// <summary>Leaves is called with the icon of what goes, when something goes.</summary>
    public static void Deliver(IShow show, Incoming what, Action<string>? leaves = null)
    {
        if (what.IsEmpty) return;
        if (what.Secret)
        {
            bool sent = show.Trey.SendSecret(what.Text!);
            if (sent) leaves?.Invoke("Type");
            show.Say(sent ? Words.OnClipboard : Words.CouldNotSend, null, !sent);
            return;
        }
        leaves?.Invoke(what.Files.Count > 0 ? "File" : "Type");
        if (what.Files.Count > 0) show.Trey.SendFiles(what.Files);
        else show.Trey.SendText(what.Text!);
    }

    public static void Drag(DependencyObject source, IReadOnlyList<string> paths, BitmapSource? picture)
    {
        dragging = true;
        try { Os.Drag(source, paths, picture); }
        finally { dragging = false; }
    }

    /// <summary>False when there is nothing here to take.</summary>
    public static bool Offers(DragEventArgs e, out DropPeek peek)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        peek = default;
        if (dragging) return false;
        DropPeek seen = default;
        Os.Guard(() => seen = Os.Peek(e.Data));
        peek = seen;
        if (!seen.CanSend) return false;
        e.Effects = DragDropEffects.Copy;
        return true;
    }

    public static void Drop(IShow show, DragEventArgs e, Dispatcher dispatcher, Action done)
    {
        e.Handled = true;
        if (dragging) return;
        // Read now: a mail attachment or a picture from a browser is gone once this returns.
        var what = Incoming.Nothing;
        Os.Guard(() => what = Os.Read(e.Data, show.Trey.TempFolder));
        e.Effects = what.IsEmpty ? DragDropEffects.None : DragDropEffects.Copy;
        dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (what.IsEmpty) show.Say(Words.CouldNotRead, Words.SaveFirst, true);
            else Os.Guard(() => show.Send(what));
            done();
        });
    }

    public static void Paste(IShow show)
    {
        var what = Incoming.Nothing;
        Os.Guard(() => what = Os.ReadClipboard(show.Trey.TempFolder));
        if (what.IsEmpty) show.Say(Words.NothingToPaste, null, true);
        else Os.Guard(() => show.Send(what));
    }

    public static void AddFiles(IShow show, DependencyObject from)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = Words.Add };
        show.Modal(() =>
        {
            if (dialog.ShowDialog(Window.GetWindow(from)) == true) show.Trey.SendFiles(dialog.FileNames);
        });
    }

    public static void OpenReceived(IShow show) => Os.Guard(() =>
    {
        Directory.CreateDirectory(show.Trey.Settings.ReceivedFolder);
        Os.Open(show.Trey.Settings.ReceivedFolder);
    });
}

/// <summary>At most ten times a second: a folder of thousands of files makes thousands of changes.</summary>
sealed class Throttle(Action run)
{
    bool stale;
    long ran;

    public async void Ask()
    {
        if (stale) return;
        stale = true;
        if (ran + 100 - Environment.TickCount64 is > 0 and var wait) await Task.Delay((int)wait);
        // After clicks and frames: they come first when there is a lot to go through.
        await Dispatcher.Yield(DispatcherPriority.Background);
        stale = false;
        ran = Environment.TickCount64;
        run();
    }
}
