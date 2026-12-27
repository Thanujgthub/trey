using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Trey.Views;

/// <summary>One thing that crossed, or several files sent together: picture or kind, name, where it is.</summary>
sealed class ItemChip : Button
{
    readonly Island bar;
    readonly Border well = new() { Width = 34, Height = 34, CornerRadius = new CornerRadius(9) };
    readonly TextBlock name = Ui.Text("", 12.5, FontWeights.Medium);
    readonly TextBlock status = Ui.Text("", 11.5, FontWeights.Normal, "Ink2");
    readonly Icon mark = Ui.Icon("Check", 11);
    readonly Button cancel = new() { Margin = new Thickness(0, 4, 4, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    readonly DispatcherTimer copied = new() { Interval = TimeSpan.FromSeconds(1) };
    IReadOnlyList<BarItem> set = [];
    string? pictured;

    public ItemChip(Island bar)
    {
        this.bar = bar;
        Height = 48;
        Margin = new Thickness(0, 0, 8, 0);
        Style = Ui.Res<Style>("Chip");
        status.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        name.MaxWidth = 170;
        status.MaxWidth = 200;
        mark.Margin = new Thickness(0, 1, 4, 0);
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(mark);
        line.Children.Add(status);
        var text = new StackPanel { Margin = new Thickness(9, 0, 12, 1), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(name);
        text.Children.Add(line);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 0, 0, 0) };
        row.Children.Add(well);
        row.Children.Add(text);
        cancel.Style = Ui.Res<Style>("IconButton");
        cancel.Width = cancel.Height = 22;
        cancel.Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A));
        cancel.Content = Ui.Icon("X", 12);
        Ui.Name(cancel, Words.Cancel, true);
        cancel.Click += (_, e) =>
        {
            e.Handled = true;
            foreach (var i in set.Where(Unfinished)) bar.Trey.Cancel(i.Id);
        };
        var grid = new Grid();
        grid.Children.Add(row);
        grid.Children.Add(cancel);
        Content = grid;
        MouseEnter += (_, _) => Cancelable();
        MouseLeave += (_, _) => cancel.Visibility = Visibility.Collapsed;
        Click += (_, _) => Activate();
        copied.Tick += (_, _) => { copied.Stop(); Show(set); };
        Ui.Draggable(this, () =>
        {
            var paths = Paths(set);
            if (paths.Count == 0) return;
            ReleaseMouseCapture();
            bar.DragOut(this, paths, (well.Background as ImageBrush)?.ImageSource as BitmapSource);
        });
        bar.Menu(this, new ContextMenu(), Fill);
    }

    static bool Unfinished(BarItem i) => i.State is ItemState.Moving or ItemState.Waiting;

    /// <summary>The files that are on this laptop now.</summary>
    public static IReadOnlyList<string> Paths(IEnumerable<BarItem> set) =>
        [.. set.Where(i => i.State != ItemState.Moving).Select(i => i.Path).OfType<string>().Where(p => File.Exists(p) || Directory.Exists(p))];

    void Cancelable() => cancel.Visibility = IsMouseOver && set.Any(Unfinished) ? Visibility.Visible : Visibility.Collapsed;

    void Activate()
    {
        var first = set[0];
        if (first.Kind == ItemKind.Text && first.Text is string text)
        {
            Os.SetText(text);
            status.Text = Words.Copied;
            copied.Start();
        }
        else if (first.Kind == ItemKind.Link && first.Text is string link) Os.Open(link);
        else if (Paths(set) is { Count: > 0 } paths) { if (set.Count > 1) Os.ShowInFolder(paths[0]); else Os.Open(paths[0]); }
    }

    void Fill(ContextMenu menu)
    {
        menu.Items.Clear();
        var (now, first, paths) = (set, set[0], Paths(set));
        if (now.Count == 1 && first.Kind != ItemKind.Text && (first.Text is not null || paths.Count > 0)) menu.Items.Add(Ui.Item(Words.Open, Activate));
        if (first.Text is string text) menu.Items.Add(Ui.Item(Words.Copy, () => Os.SetText(text)));
        else if (paths.Count > 0)
        {
            menu.Items.Add(Ui.Item(Words.Copy, () => Os.SetFiles(paths)));
            menu.Items.Add(Ui.Item(Words.Show, () => Os.ShowInFolder(paths[0])));
        }
        if (now.Any(i => i.State == ItemState.Failed))
            menu.Items.Add(Ui.Item(Words.TryAgain, () => { foreach (var i in now.Where(i => i.State == ItemState.Failed)) bar.Trey.Retry(i.Id); }));
        menu.Items.Add(Ui.Item(Words.Remove, () => { foreach (var i in now) bar.Trey.Remove(i.Id); }));
    }

    public void Show(IReadOnlyList<BarItem> things)
    {
        set = things;
        var first = things[0];
        name.Text = Words.Title(things);
        var line = Words.Status(things, bar.Trey.Phone.State == LinkState.Connected);
        if (!copied.IsEnabled) status.Text = line;
        bool busy = things.Any(Unfinished), failed = !busy && things.Any(i => i.State == ItemState.Failed);
        status.Foreground = mark.Brush = Ui.Brush(failed ? "Fail" : "Ink2");
        mark.Data = Ui.Res<Geometry>(failed ? "Icon.TriangleAlert" : first.Direction == Direction.FromPhone ? "Icon.ArrowDown" : busy ? "Icon.ArrowUp" : "Icon.Check");
        mark.Visibility = things.All(i => i.State == ItemState.Waiting) ? Visibility.Collapsed : Visibility.Visible;
        Ui.Name(this, $"{name.Text}, {line}");
        Cancelable();
        var key = $"{first.Id} {first.Path} {first.Thumb?.Length}";
        if (key == pictured) return;
        pictured = key;
        Picture(well, first);
    }

    /// <summary>The thumbnail the phone sent, else Explorer's, else the icon of its kind.</summary>
    public static async void Picture(Border well, BarItem i)
    {
        int pixels = (int)Math.Ceiling(well.Width * Ui.Scale);
        well.Tag = i;
        well.Background = Ui.Brush("Fill1");
        well.Child = Ui.Icon(KindIcon(i.Kind));
        BitmapSource? image = null;
        try
        {
            if (i.Thumb is byte[] bytes) image = Ui.Picture(bytes, pixels);
            else if (i.Path is string path && i.Text is null) image = await Task.Run(() => Os.Thumbnail(path, pixels));
        }
        catch (Exception e) { App.Log(e); }
        // The well may show something else by now.
        if (image is null || well.Tag != (object)i) return;
        well.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        well.Child = null;
    }

    public static string KindIcon(ItemKind kind) => kind switch
    {
        ItemKind.Photo => "Image",
        ItemKind.Video => "Video",
        ItemKind.Audio => "Music",
        ItemKind.Text => "Type",
        ItemKind.Link => "Link",
        _ => "FileText",
    };
}
