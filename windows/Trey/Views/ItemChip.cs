using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Trey.Views;

/// <summary>One thing that crossed: picture or kind, name, where it is.</summary>
sealed class ItemChip : Button
{
    readonly Island bar;
    readonly Border well = new() { Width = 34, Height = 34, CornerRadius = new CornerRadius(9) };
    readonly TextBlock name = Ui.Text("", 12.5, FontWeights.Medium);
    readonly TextBlock status = Ui.Text("", 11.5, FontWeights.Normal, "Ink2");
    readonly Icon mark = Ui.Icon("Check", 11);
    readonly Button cancel = new() { Width = 22, Height = 22, Margin = new Thickness(0, 4, 4, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };
    BarItem item = null!;
    string? pictured;
    DispatcherTimer? copied;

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
        cancel.Click += (_, e) => { e.Handled = true; bar.Trey.Cancel(item.Id); };
        var grid = new Grid();
        grid.Children.Add(row);
        grid.Children.Add(cancel);
        Content = grid;
        MouseEnter += (_, _) => Cancelable();
        MouseLeave += (_, _) => cancel.Visibility = Visibility.Collapsed;
        Click += (_, _) => Activate();
        Ui.Draggable(this, () =>
        {
            if (Here(item) is not string path) return;
            ReleaseMouseCapture();
            bar.DragOut(this, [path], (well.Background as ImageBrush)?.ImageSource as BitmapSource);
        });
        bar.Menu(this, new ContextMenu(), Fill);
    }

    static string? Here(BarItem i) => i.State != ItemState.Moving && i.Path is string p && (File.Exists(p) || Directory.Exists(p)) ? p : null;

    void Cancelable() => cancel.Visibility = IsMouseOver && item.State is ItemState.Moving or ItemState.Waiting ? Visibility.Visible : Visibility.Collapsed;

    void Activate()
    {
        if (item.Kind == ItemKind.Text && item.Text is string text)
        {
            Os.SetText(text);
            status.Text = Words.Copied;
            copied ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            copied.Tick += Restore;
            copied.Start();
        }
        else if (item.Kind == ItemKind.Link && item.Text is string link) Os.Open(link);
        else if (Here(item) is string path) Os.Open(path);
    }

    void Restore(object? s, EventArgs e)
    {
        copied!.Stop();
        copied.Tick -= Restore;
        status.Text = Words.Status(item);
    }

    void Fill(ContextMenu menu)
    {
        menu.Items.Clear();
        var i = item;
        if (i.Text is not null || Here(i) is not null)
        {
            menu.Items.Add(Ui.Item(Words.Open, () => { if (i.Kind == ItemKind.Text) Os.SetText(i.Text ?? ""); else Activate(); }));
            menu.Items.Add(Ui.Item(Words.Copy, () => { if (i.Text is string t) Os.SetText(t); else if (Here(i) is string p) Os.SetFiles([p]); }));
        }
        if (Here(i) is string path) menu.Items.Add(Ui.Item(Words.Show, () => Os.ShowInFolder(path)));
        if (i.State == ItemState.Failed) menu.Items.Add(Ui.Item(Words.TryAgain, () => bar.Trey.Retry(i.Id)));
        menu.Items.Add(Ui.Item(Words.Remove, () => bar.Trey.Remove(i.Id)));
    }

    public void Show(BarItem i)
    {
        item = i;
        name.Text = i.Name;
        bool failed = i.State == ItemState.Failed;
        if (copied?.IsEnabled != true) status.Text = Words.Status(i);
        status.Foreground = mark.Brush = Ui.Brush(failed ? "Fail" : "Ink2");
        mark.Data = Ui.Res<Geometry>(failed ? "Icon.TriangleAlert" : i.Direction == Direction.FromPhone ? "Icon.ArrowDown" : i.State == ItemState.Moving ? "Icon.ArrowUp" : "Icon.Check");
        mark.Visibility = i.State == ItemState.Waiting ? Visibility.Collapsed : Visibility.Visible;
        Ui.Name(this, $"{i.Name}, {Words.Status(i)}");
        Cancelable();
        var key = $"{i.Kind} {i.Path} {i.Thumb?.Length}";
        if (key == pictured) return;
        pictured = key;
        Picture(well, i);
    }

    /// <summary>The thumbnail the phone sent, else Explorer's, else the icon of its kind.</summary>
    public static async void Picture(Border well, BarItem i)
    {
        int pixels = (int)Math.Ceiling(well.Width * Ui.Scale);
        well.Background = Ui.Brush("Fill1");
        well.Child = Ui.Icon(KindIcon(i.Kind));
        BitmapSource? image = null;
        try
        {
            if (i.Thumb is byte[] bytes) image = Square(bytes, pixels);
            else if (i.Path is string path && i.Text is null) image = await Task.Run(() => Os.Thumbnail(path, pixels));
        }
        catch (Exception e) { App.Log(e); }
        if (image is null) return;
        well.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        well.Child = null;
    }

    static BitmapSource Square(byte[] bytes, int pixels)
    {
        var frame = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        bool wide = frame.PixelWidth > frame.PixelHeight;
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = new MemoryStream(bytes);
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (wide) image.DecodePixelHeight = pixels; else image.DecodePixelWidth = pixels;
        image.EndInit();
        image.Freeze();
        return image;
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
