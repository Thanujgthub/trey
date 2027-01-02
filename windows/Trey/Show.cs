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
    void DuringDrag(Action drag);
    void Modal(Action dialog);
    void ShowSettings(bool on);
    void ShowSetup(bool on);
    void TakeKeys();
}

/// <summary>Something short said for a moment.</summary>
sealed record Note(string Title, string? Sub, bool Fail)
{
    public string Line => Fail && Sub is not null ? $"{Title}. {Sub}" : Title;

    // A picture from the phone: what it looks like and the file that can be dragged out.
    public byte[]? Thumb { get; init; }
    public string? Path { get; init; }
    public string? Icon { get; init; }

    /// <summary>Its button, if it has one.</summary>
    public Action? Act { get; init; }
    public string Label { get; init; } = Words.Copy;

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

    /// <summary>The phone that what is sent goes to, when there are several.</summary>
    public static string? Recipient(ITrey trey) => (trey as TreyHub)?.Recipient;

    static void SaySent(IShow show)
    {
        if (Recipient(show.Trey) is string to) show.Say(show.Trey.Phone.State == LinkState.Connected ? Words.SentTo(to) : Words.WaitingFor(to), seconds: 2);
    }

    /// <summary>Leaves is called with the icon of what goes, when something goes.</summary>
    public static void Deliver(IShow show, Incoming what, Action<string>? leaves = null)
    {
        if (what.IsEmpty) return;
        if (what.Secret)
        {
            bool sent = show.Trey.SendSecret(what.Text!);
            if (sent) leaves?.Invoke("Type");
            if (sent && Recipient(show.Trey) is string to) show.Say(Words.SentTo(to), Words.OnClipboard);
            else show.Say(sent ? Words.OnClipboard : Words.CouldNotSend, null, !sent);
            return;
        }
        if (what.Files.Count == 0 && !show.Trey.SendText(what.Text!))
        {
            show.Say(Words.CouldNotSend, null, true);
            return;
        }
        leaves?.Invoke(what.Files.Count > 0 ? "File" : "Type");
        if (what.Files.Count > 0) show.Trey.SendFiles(what.Files);
        SaySent(show);
    }

    static void Drag(IShow show, Action drag)
    {
        dragging = true;
        try { show.DuringDrag(drag); }
        finally { dragging = false; }
    }

    public static void DragOut(this IShow show, DependencyObject source, IReadOnlyList<string> paths, BitmapSource? picture)
    {
        int gone = 0;
        Drag(show, () => gone = Os.Drag(source, paths, picture));
        if (gone > 0) show.Say(Words.LeftOut(gone), Words.Gone, true);
    }

    public static void DragText(this IShow show, DependencyObject source, string text, bool link, bool masked = false) =>
        Drag(show, () => Os.DragText(source, text, link, masked));

    /// <summary>The web address that was copied last, when the phone can open it.</summary>
    public static string? Link(ITrey trey) =>
        trey.Phone is { State: LinkState.Connected } phone && phone.Supports("link-open") && trey.RecentClips.FirstOrDefault() is { IsLink: true } clip ? clip.Text.Trim() : null;

    public static void OpenOnPhone(IShow show)
    {
        if (Link(show.Trey) is not string url) return;
        bool sent = show.Trey.OpenLinkOnPhone(url);
        show.Say(sent ? Words.OpensOnPhone : Words.CouldNotSend, null, !sent);
    }

    const int Shelf = 4;

    public static void Pin(IShow show, string thing, bool on)
    {
        if (on && show.Trey.Items.Where(i => i.Pinned && i.Thing != thing).Select(i => i.Thing).Distinct().Count() >= Shelf) show.Say(Words.ShelfFull, Words.UnpinOne, true);
        else show.Trey.Pin(thing, on);
    }

    public static async void CopySmaller(IShow show, string path)
    {
        if (await Os.Smaller(path, show.Trey.TempFolder) is not string small) show.Say(Words.CouldNotShrink, null, true);
        else if (await Os.SetFiles([small]) is true) show.Say(Words.Copied, Words.PasteIt);
        else show.Say(Words.CouldNotCopy, Words.ClipboardBusy, true);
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

    public static async void Drop(DragEventArgs e, IShow show, Action<Incoming> send, Action done)
    {
        e.Handled = true;
        if (dragging) return;
        // Taken now: a mail attachment or a picture from a browser is gone once this returns.
        var taking = Task.FromResult(Incoming.Nothing);
        Os.Guard(() => taking = Os.Take(e.Data, show.Trey.TempFolder));
        e.Effects = taking.IsCompletedSuccessfully && taking.Result.IsEmpty ? DragDropEffects.None : DragDropEffects.Copy;
        // The app it came from waits until this has returned.
        await Dispatcher.Yield(DispatcherPriority.Background);
        var what = Incoming.Nothing;
        try { what = await taking; }
        catch (Exception x) { App.Log(x); }
        if (what.IsEmpty) show.Say(Words.CouldNotRead, what.Skipped > 0 ? Words.Gone : Words.SaveFirst, true);
        else Os.Guard(() => send(what));
        LeftOut(show, what);
        done();
    }

    static void LeftOut(IShow show, Incoming what)
    {
        if (!what.IsEmpty && what.Skipped > 0) show.Say(Words.LeftOut(what.Skipped), Words.GoneOrLocked, true);
    }

    public static void Paste(IShow show)
    {
        var what = Incoming.Nothing;
        Os.Guard(() => what = Os.ReadClipboard(show.Trey.TempFolder));
        if (what.IsEmpty) show.Say(what.Skipped > 0 ? Words.CouldNotRead : Words.NothingToPaste, what.Skipped > 0 ? Words.Gone : null, true);
        else Os.Guard(() => show.Send(what));
        LeftOut(show, what);
    }

    public static void AddFiles(IShow show, DependencyObject from)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = Words.Add };
        show.Modal(() =>
        {
            if (dialog.ShowDialog(Window.GetWindow(from)) != true) return;
            show.Trey.SendFiles(dialog.FileNames);
            SaySent(show);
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
