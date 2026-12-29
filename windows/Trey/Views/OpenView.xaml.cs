namespace Trey.Views;

public partial class OpenView : UserControl
{
    /// <summary>What the row under the photos holds.</summary>
    internal enum Row { Things, Clips, Note }

    readonly Island bar;
    readonly ITrey trey;
    readonly PhotoStrip strip;
    readonly ChipRow chips;
    readonly ClipRow clips;
    readonly NoteRow note;
    Row row;
    Action? act;

    internal OpenView(Island bar)
    {
        InitializeComponent();
        this.bar = bar;
        trey = bar.Trey;
        strip = new PhotoStrip(bar);
        StripHost.Content = strip;
        chips = new ChipRow(bar, 18, 10);
        clips = new ClipRow(bar);
        note = new NoteRow(trey, () => ShowRow(Row.Things));
        RowHost.Content = chips;
        Ui.Name(Photo, Words.TakePhoto, true);
        Ui.Name(Write, Words.WriteNote, true);
        Ui.Name(Clips, Words.Clips, true);
        Ui.Name(Paste, Words.Paste, true);
        Ui.Name(Add, Words.Add, true);
        Ui.Name(Folder, Words.Folder, true);
        Ui.Name(Full, Words.OpenTheWindow, true);
        Ui.Name(Gear, Words.Settings, true);
        Act.Click += (_, _) => act?.Invoke();
        Photo.Click += (_, _) => bar.Capture(false);
        var camera = new ContextMenu();
        camera.Items.Add(Ui.Item(Words.TakePhoto, () => bar.Capture(false)));
        camera.Items.Add(Ui.Item(Words.ScanDocument, () => bar.Capture(true)));
        bar.Menu(Photo, camera);
        Write.Click += (_, _) => ShowRow(row == Row.Note ? Row.Things : Row.Note);
        Clips.Click += (_, _) => ShowRow(row == Row.Clips ? Row.Things : Row.Clips);
        Paste.Click += (_, _) => Shows.Paste(bar);
        Add.Click += (_, _) => Shows.AddFiles(bar, this);
        Folder.Click += (_, _) => Shows.OpenReceived(bar);
        Full.Click += (_, _) => bar.AskOpen();
        Gear.Click += (_, _) => bar.ShowSettings(true);
        ShowPhone();
        ShowItems();
        ShowShots();
    }

    internal bool HasStrip => trey.Phone.State == LinkState.Connected && trey.Settings.ShowShots && trey.Shots.Count > 0;

    /// <summary>It shows what was copied: nothing for a shared screen.</summary>
    internal bool Hidden => row == Row.Clips;

    internal void ShowPhone()
    {
        var p = trey.Phone;
        var said = bar.Calling ?? bar.Note;
        // Why something failed is longer.
        bool on = p.State == LinkState.Connected, room = said is not { Fail: true };
        Dot.Fill = on ? Ui.Brush("Live") : null;
        Dot.Stroke = on ? null : Ui.Brush("Ink3");
        PhoneName.Text = p.Name ?? "";
        // What is said for a moment needs the room.
        PhoneName.Visibility = said is null ? Visibility.Visible : Visibility.Collapsed;
        PhoneStatus.Text = said?.Line ?? Words.Header(p, trey.Settings.ShowShots);
        PhoneStatus.Foreground = Ui.Brush((said?.Fail ?? p.Trouble is not null) ? "Fail" : "Ink2");
        Paste.Visibility = If(on);
        Photo.Visibility = If(room && on && p.Supports("capture-clipboard"));
        Write.Visibility = If(room && on && p.Supports("text-inbox"));
        Clips.Visibility = If(room);
        // The button of what is said, else the link that was copied last.
        act = said is not null ? said.Act : Shows.Link(trey) is not null ? () => Shows.OpenOnPhone(bar) : null;
        Act.Visibility = If(act is not null);
        Act.Content = said?.Label ?? Words.OpenOnPhone;
        Ui.Name(Act, (string)Act.Content);
        ShowShots();
    }

    static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    internal void ShowShots()
    {
        bool has = HasStrip;
        StripHost.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetTop(RowHost, has ? 158 : 60);
        Height = has ? 226 : 128;
        strip.Show(has ? trey.Shots : []);
    }

    internal void ShowItems() => chips.ShowItems();

    internal void ShowClips()
    {
        if (row == Row.Clips) clips.Show();
        ShowPhone();
    }

    internal void ShowRow(Row now)
    {
        if (row == now) return;
        bool wrote = row == Row.Note;
        Swap(now);
        if (now == Row.Note)
        {
            bar.TakeKeys();
            note.Write();
        }
        else if (wrote) bar.GiveKeysBack();
        bar.Update();
    }

    void Swap(Row now)
    {
        row = now;
        if (now == Row.Clips)
        {
            clips.Masked = !bar.Protect(true);
            clips.Show();
        }
        else clips.Clear();
        RowHost.Content = now switch { Row.Clips => clips, Row.Note => note, _ => chips };
        Mark(Clips, now == Row.Clips);
        Mark(Write, now == Row.Note);
    }

    static void Mark(Button button, bool on)
    {
        if (on) button.Background = Ui.Brush("Fill2"); else button.ClearValue(BackgroundProperty);
    }

    internal void Rewind()
    {
        Swap(Row.Things);
        chips.Rewind();
        strip.Rewind();
    }
}
