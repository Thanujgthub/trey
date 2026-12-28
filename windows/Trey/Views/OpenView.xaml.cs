using Microsoft.Win32;
using Trey.Shell;

namespace Trey.Views;

public partial class OpenView : UserControl
{
    const int MaxChips = 60;
    readonly Island bar;
    readonly ITrey trey;
    readonly PhotoStrip strip;
    readonly Dictionary<string, ItemChip> chips = [];

    internal OpenView(Island bar)
    {
        InitializeComponent();
        this.bar = bar;
        trey = bar.Trey;
        strip = new PhotoStrip(bar);
        StripHost.Content = strip;
        Ui.WheelSideways(Chips);
        Empty.Text = Words.EmptyRow;
        Ui.Name(Paste, Words.Paste, true);
        Ui.Name(Add, Words.Add, true);
        Ui.Name(Folder, Words.Folder, true);
        Ui.Name(Gear, Words.Settings, true);
        Paste.Click += (_, _) =>
        {
            var what = Incoming.Nothing;
            Os.Guard(() => what = Os.ReadClipboard(trey.TempFolder));
            if (what.IsEmpty) bar.Say(Words.NothingToPaste, null, true);
            else Os.Guard(() => bar.Send(what));
        };
        Add.Click += (_, _) => AddFiles();
        Folder.Click += (_, _) => Os.Guard(() =>
        {
            Directory.CreateDirectory(trey.Settings.ReceivedFolder);
            Os.Open(trey.Settings.ReceivedFolder);
        });
        Gear.Click += (_, _) => bar.ShowSettings(true);
        ShowPhone();
        ShowItems();
        ShowShots();
    }

    internal bool HasStrip => trey.Phone.State == LinkState.Connected && trey.Settings.ShowShots && trey.Shots.Count > 0;

    void AddFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = Words.Add };
        bar.Modal(() =>
        {
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) trey.SendFiles(dialog.FileNames);
        });
    }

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
        Canvas.SetTop(Row, has ? 158 : 60);
        Height = has ? 226 : 128;
        strip.Show(has ? trey.Shots : []);
    }

    /// <summary>One chip for each thing; more than three files sent together are one thing. Also refreshes the relative times.</summary>
    internal void ShowItems()
    {
        var things = trey.Items.GroupBy(i => i.Thing).Take(MaxChips).Select(g => (g.Key, Set: g.ToArray())).ToList();
        Empty.Visibility = things.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var keep = things.Select(t => t.Key).ToHashSet();
        foreach (var key in chips.Keys.Where(key => !keep.Contains(key)).ToList()) chips.Remove(key);
        var wanted = things.Select(t =>
        {
            if (!chips.TryGetValue(t.Key, out var chip)) chips[t.Key] = chip = new ItemChip(bar);
            chip.Show(t.Set);
            return chip;
        }).ToList();
        if (wanted.SequenceEqual(ChipPanel.Children.Cast<ItemChip>())) return;
        bool newFirst = wanted.Count > 0 && (ChipPanel.Children.Count == 0 || ChipPanel.Children[0] != wanted[0]);
        ChipPanel.Children.Clear();
        foreach (var chip in wanted) ChipPanel.Children.Add(chip);
        if (newFirst) Chips.ScrollToHorizontalOffset(0);
    }

    internal void Rewind()
    {
        Chips.ScrollToHorizontalOffset(0);
        strip.Rewind();
    }
}
