namespace Trey.Views;

public partial class OpenView : UserControl
{
    readonly Island bar;
    readonly ITrey trey;
    readonly PhotoStrip strip;
    readonly ChipRow chips;

    internal OpenView(Island bar)
    {
        InitializeComponent();
        this.bar = bar;
        trey = bar.Trey;
        strip = new PhotoStrip(bar);
        StripHost.Content = strip;
        chips = new ChipRow(bar, 18, 10);
        RowHost.Content = chips;
        Ui.Name(Paste, Words.Paste, true);
        Ui.Name(Add, Words.Add, true);
        Ui.Name(Folder, Words.Folder, true);
        Ui.Name(Full, Words.OpenTheWindow, true);
        Ui.Name(Gear, Words.Settings, true);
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

    internal void ShowPhone()
    {
        var p = trey.Phone;
        bool on = p.State == LinkState.Connected;
        Dot.Fill = on ? Ui.Brush("Live") : null;
        Dot.Stroke = on ? null : Ui.Brush("Ink3");
        PhoneName.Text = p.Name ?? "";
        PhoneStatus.Text = bar.Note?.Line ?? Words.Header(p, trey.Settings.ShowShots);
        PhoneStatus.Foreground = Ui.Brush((bar.Note?.Fail ?? p.Trouble is not null) ? "Fail" : "Ink2");
        Paste.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ShowShots();
    }

    internal void ShowShots()
    {
        bool has = HasStrip;
        StripHost.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetTop(RowHost, has ? 158 : 60);
        Height = has ? 226 : 128;
        strip.Show(has ? trey.Shots : []);
    }

    internal void ShowItems() => chips.ShowItems();

    internal void Rewind()
    {
        chips.Rewind();
        strip.Rewind();
    }
}
