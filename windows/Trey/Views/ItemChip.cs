using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Trey.Views;

/// <summary>One thing that crossed, or several files sent together: picture or kind, name, where it is.</summary>
sealed class ItemChip : Button
{
    readonly IShow bar;
    readonly Border well = new() { Width = 34, Height = 34, CornerRadius = new CornerRadius(9) };
    readonly TextBlock name = Ui.Text("", 12.5, FontWeights.Medium);
    readonly TextBlock status = Ui.Text("", 11.5, FontWeights.Normal, "Ink2");
    readonly Icon mark = Ui.Icon("Check", 11), pin = Ui.Icon("Pin", 11);
    readonly Button cancel = new() { Margin = new Thickness(0, 4, 4, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    readonly DispatcherTimer flash = new();
    IReadOnlyList<BarItem> set = [];
    string? pictured, title;

    public ItemChip(IShow bar)
    {
        this.bar = bar;
        Height = 48;
        Margin = new Thickness(0, 0, 8, 0);
        Style = Ui.Res<Style>("Chip");
        status.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        name.MaxWidth = 170;
        name.HorizontalAlignment = HorizontalAlignment.Left;
        status.MaxWidth = 200;
        mark.Margin = new Thickness(0, 1, 4, 0);
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        pin.Margin = new Thickness(0, 1, 4, 0);
        pin.Brush = Ui.Brush("Ink2");
        line.Children.Add(pin);
        line.Children.Add(mark);
        line.Children.Add(status);
        var text = new StackPanel { Margin = new Thickness(9, 0, 12, 1), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(name);
        text.Children.Add(line);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 0, 0, 0) };
        row.Children.Add(well);
        row.Children.Add(text);
        cancel.Style = Ui.Res<Style>("IconButton");
        cancel.Width = cancel.Height = 24;
        cancel.Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A));
        cancel.Content = Ui.Icon("X", 12);
        Ui.Name(cancel, Words.Cancel, true);
        cancel.Click += (_, e) =>
        {
            e.Handled = true;
            bar.Trey.Cancel(set[0].Thing);
        };
        var grid = new Grid();
        grid.Children.Add(row);
        grid.Children.Add(cancel);
        Content = grid;
        MouseEnter += (_, _) => Cancelable();
        MouseLeave += (_, _) => Cancelable();
        IsKeyboardFocusWithinChanged += (_, _) => Cancelable();
        Click += (_, _) => Activate();
        flash.Tick += (_, _) => { flash.Stop(); Show(set); };
        Ui.Draggable(this, () =>
        {
            if (set is [{ Kind: ItemKind.Text or ItemKind.Link, Text: string text } item])
            {
                ReleaseMouseCapture();
                bar.DragText(this, text, item.Kind == ItemKind.Link);
                return;
            }
            var paths = Named(set);
            if (paths.Count == 0) return;
            ReleaseMouseCapture();
            bar.DragOut(this, paths, (well.Background as ImageBrush)?.ImageSource as BitmapSource);
        });
        bar.Menu(this, new ContextMenu(), Fill);
    }

    /// <summary>The files that should be on this laptop.</summary>
    public static IReadOnlyList<string> Named(IEnumerable<BarItem> set) => [.. set.Where(i => i.State != ItemState.Moving).Select(i => i.Path).OfType<string>()];

    /// <summary>Those of them that still are.</summary>
    static IReadOnlyList<string> Paths(IEnumerable<BarItem> set) => [.. Named(set).Where(p => File.Exists(p) || Directory.Exists(p))];

    void Cancelable() => cancel.Visibility = (IsMouseOver || IsKeyboardFocusWithin) && set.Any(Words.Unfinished) ? Visibility.Visible : Visibility.Collapsed;

    void Activate()
    {
        var first = set[0];
        if (first.Kind == ItemKind.Text && first.Text is string text) CopyText(text);
        else if (first.Kind == ItemKind.Link && first.Text is string link) Os.OpenWebUrl(link);
        else if (Paths(set) is { Count: > 0 } paths) { if (set.Count > 1) Os.ShowInFolder(paths[0]); else Os.Open(paths[0]); }
        else if (set.Any(i => i.State != ItemState.Moving && i.Path is not null)) Flash(Words.Gone, 2);
    }

    void CopyText(string text)
    {
        if (Os.SetText(text)) Flash(Words.Copied, 1);
        else bar.Say(Words.CouldNotCopy, Words.ClipboardBusy, true);
    }

    /// <summary>Stands in the place of the status for a moment.</summary>
    void Flash(string text, double seconds)
    {
        flash.Stop();
        flash.Interval = TimeSpan.FromSeconds(seconds);
        flash.Start();
        status.Text = text;
        mark.Visibility = Visibility.Collapsed;
    }

    void Fill(ContextMenu menu)
    {
        menu.Items.Clear();
        var (now, first, paths) = (set, set[0], Paths(set));
        if (now.Count == 1 && first.Kind != ItemKind.Text && (first.Text is not null || paths.Count > 0)) menu.Items.Add(Ui.Item(Words.Open, Activate));
        if (first.Text is string text) menu.Items.Add(Ui.Item(Words.Copy, () => CopyText(text)));
        else if (paths.Count > 0)
        {
            menu.Items.Add(Ui.Item(Words.Copy, () =>
            {
                _ = Os.SetFiles(paths);
                if (Named(now).Count - paths.Count is > 0 and var gone) bar.Say(Words.LeftOut(gone), Words.Gone, true);
            }));
            if (now.Count == 1 && first.Kind == ItemKind.Photo) menu.Items.Add(Ui.Item(Words.CopySmaller, () => Shows.CopySmaller(bar, paths[0])));
            menu.Items.Add(Ui.Item(Words.Show, () => Os.ShowInFolder(paths[0])));
        }
        if (now.Any(i => i.State == ItemState.Failed))
            menu.Items.Add(Ui.Item(Words.TryAgain, () => { foreach (var i in now.Where(i => i.State == ItemState.Failed)) bar.Trey.Retry(i.Id); }));
        bool pinned = now.Any(i => i.Pinned);
        menu.Items.Add(Ui.Item(pinned ? Words.Unpin : Words.PinOnBar, () => Shows.Pin(bar, first.Thing, !pinned)));
        menu.Items.Add(Ui.Item(Words.Remove, () => bar.Trey.Remove(first.Thing)));
    }

    public void Show(IReadOnlyList<BarItem> things)
    {
        set = things;
        var first = things[0];
        var (whole, line) = (Words.Title(things), Words.Status(things, bar.Trey.Phone.State));
        if (whole != title)
        {
            title = whole;
            name.Text = first.Kind is ItemKind.Text or ItemKind.Link ? whole : Ui.Middle(whole, name.MaxWidth);
            ToolTip = name.Text == whole ? null : whole;
        }
        bool busy = things.Any(Words.Unfinished), failed = !busy && things.Any(i => i.State == ItemState.Failed);
        pin.Visibility = things.Any(i => i.Pinned) ? Visibility.Visible : Visibility.Collapsed;
        status.Foreground = mark.Brush = Ui.Brush(failed ? "Fail" : "Ink2");
        mark.Data = Ui.Res<Geometry>(failed ? "Icon.TriangleAlert" : first.Direction == Direction.FromPhone ? "Icon.ArrowDown" : busy ? "Icon.ArrowUp" : "Icon.Check");
        if (!flash.IsEnabled)
        {
            status.Text = line;
            mark.Visibility = things.All(i => i.State == ItemState.Waiting) ? Visibility.Collapsed : Visibility.Visible;
        }
        Ui.Name(this, $"{whole}, {line}");
        Cancelable();
        // The first one stays the picture of its batch while the others follow.
        var face = things[^1];
        var key = $"{face.Id} {face.Path} {face.Thumb?.Length} {Ui.Scale}";
        if (key == pictured) return;
        pictured = key;
        Picture(well, face);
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
