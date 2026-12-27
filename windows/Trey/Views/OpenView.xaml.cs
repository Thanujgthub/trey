using Microsoft.Win32;

namespace Trey.Views;

public partial class OpenView : UserControl
{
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
        Paste.Click += (_, _) => Os.Guard(() => bar.Send(Os.ReadClipboard(trey.TempFolder)));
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
        PhoneStatus.Text = Words.Header(p);
        PhoneStatus.Foreground = Ui.Brush(p.Trouble is null ? "Ink2" : "Fail");
        Paste.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ShowShots();
    }

    internal void ShowShots()
    {
        bool has = HasStrip;
        StripHost.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetTop(Row, has ? 164 : 60);
        Height = has ? 232 : 128;
        strip.Show(has ? trey.Shots : []);
    }

    /// <summary>Also refreshes the relative times.</summary>
    internal void ShowItems()
    {
        var items = trey.Items;
        Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var keep = items.Select(i => i.Id).ToHashSet();
        foreach (var id in chips.Keys.Where(id => !keep.Contains(id)).ToList()) chips.Remove(id);
        var wanted = items.Select(i =>
        {
            if (!chips.TryGetValue(i.Id, out var chip)) chips[i.Id] = chip = new ItemChip(bar);
            chip.Show(i);
            return chip;
        }).ToList();
        if (wanted.SequenceEqual(ChipPanel.Children.Cast<ItemChip>())) return;
        bool newFirst = wanted.Count > 0 && (ChipPanel.Children.Count == 0 || ChipPanel.Children[0] != wanted[0]);
        ChipPanel.Children.Clear();
        foreach (var chip in wanted) ChipPanel.Children.Add(chip);
        if (newFirst) Chips.ScrollToHorizontalOffset(0);
    }

    internal void ShowItem(BarItem item)
    {
        if (chips.TryGetValue(item.Id, out var chip)) chip.Show(item);
        else ShowItems();
    }

    internal void Rewind()
    {
        Chips.ScrollToHorizontalOffset(0);
        strip.Rewind();
    }
}
