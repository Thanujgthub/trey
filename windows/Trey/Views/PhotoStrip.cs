using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Trey.Views;

/// <summary>Newest phone photos, sideways. Only the tiles in view, and a few either side, exist.</summary>
sealed class PhotoStrip : ScrollViewer
{
    const double Tile = 98, Pitch = 106, Pad = 18;
    readonly Island bar;
    readonly Canvas canvas = new() { Height = Tile, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Dictionary<string, PhotoTile> tiles = [];
    IReadOnlyList<Shot> shots = [];

    public PhotoStrip(Island bar)
    {
        this.bar = bar;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Focusable = false;
        Content = canvas;
        Ui.WheelSideways(this);
        ScrollChanged += (_, _) => Realise();
    }

    public void Show(IReadOnlyList<Shot> list)
    {
        shots = list;
        canvas.Width = list.Count == 0 ? 0 : Pad * 2 + list.Count * Pitch - 8;
        Realise();
    }

    public void Rewind() => ScrollToHorizontalOffset(0);

    void Realise()
    {
        double view = ViewportWidth > 0 ? ViewportWidth : 652;
        int first = Math.Max(0, (int)((HorizontalOffset - Pad) / Pitch) - 2);
        int last = Math.Min(shots.Count - 1, (int)((HorizontalOffset + view) / Pitch) + 2);
        var keep = new HashSet<string>();
        for (int i = first; i <= last; i++)
        {
            var shot = shots[i];
            keep.Add(shot.Id);
            if (!tiles.TryGetValue(shot.Id, out var tile))
            {
                tiles[shot.Id] = tile = new PhotoTile(bar, shot);
                canvas.Children.Add(tile);
            }
            Canvas.SetLeft(tile, Pad + i * Pitch);
        }
        foreach (var id in tiles.Keys.Where(id => !keep.Contains(id)).ToList())
        {
            canvas.Children.Remove(tiles[id]);
            tiles.Remove(id);
        }
        if (shots.Count > 0 && last >= shots.Count - 8) bar.Trey.LoadMoreShots();
    }
}

sealed class PhotoTile : Button
{
    readonly Island bar;
    readonly Shot shot;
    readonly Border line;
    readonly BitmapSource? picture;
    readonly DispatcherTimer rest = new() { Interval = TimeSpan.FromMilliseconds(120) };
    bool dragged;

    public PhotoTile(Island bar, Shot shot)
    {
        this.bar = bar;
        this.shot = shot;
        Width = Height = 98;
        Style = Ui.Res<Style>("Bare");
        picture = Decode(shot);
        var grid = new Grid();
        var back = new Border { CornerRadius = new CornerRadius(12), Background = picture is null ? Ui.Brush("Fill1") : new ImageBrush(picture) { Stretch = Stretch.UniformToFill } };
        grid.Children.Add(back);
        var hover = new Border { CornerRadius = new CornerRadius(12), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(1) };
        grid.Children.Add(hover);
        if (shot.IsVideo)
        {
            var length = Ui.Text(Words.Video(shot.Length), 11.5, FontWeights.Medium);
            length.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
            grid.Children.Add(new Border
            {
                Child = length, Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 0, 5, 1),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 6, 6),
            });
        }
        line = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Ui.Brush("Ink"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 4), Width = 0 };
        grid.Children.Add(line);
        Content = grid;
        Ui.Name(this, $"{shot.Name}, {Words.Size(shot.Size)}");
        MouseEnter += (_, _) => { hover.BorderBrush = Ui.Brush("Ink2"); rest.Start(); };
        MouseLeave += (_, _) => { hover.BorderBrush = Ui.Brush("Line"); rest.Stop(); };
        rest.Tick += async (_, _) => { rest.Stop(); await Fetch(); };
        PreviewMouseLeftButtonDown += (_, _) => dragged = false;
        Click += async (_, _) => { if (!dragged && await Keep() is string path) Os.Open(path); };
        Ui.Draggable(this, async () =>
        {
            dragged = true;
            var path = await Keep();
            if (path is null || !IsMouseCaptured || Mouse.LeftButton != MouseButtonState.Pressed) return;
            ReleaseMouseCapture();
            bar.DragOut(this, [path], picture);
        });
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item(Words.Open, async () => { if (await Keep() is string path) Os.Open(path); }));
        menu.Items.Add(Ui.Item(Words.Copy, async () => { if (await Keep() is string path) Os.SetFiles([path]); }));
        menu.Items.Add(Ui.Item(Words.Show, async () => { if (await Keep() is string path) Os.ShowInFolder(path); }));
        bar.Menu(this, menu);
    }

    /// <summary>Decoded at exactly the pixels shown: the short side fills the tile.</summary>
    static BitmapSource? Decode(Shot shot)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = new MemoryStream(shot.Thumb);
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (shot.Width > shot.Height) image.DecodePixelHeight = (int)Math.Ceiling(98 * Ui.Scale);
            else image.DecodePixelWidth = (int)Math.Ceiling(98 * Ui.Scale);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or FileFormatException) { return null; }
    }

    async Task<bool> Fetch()
    {
        try
        {
            var progress = new Progress<double>(p => line.Width = p < 1 ? 78 * p : 0);
            await bar.Trey.FetchAsync(shot, progress);
            line.Width = 0;
            return true;
        }
        catch (Exception e)
        {
            App.Log(e);
            line.Width = 78;
            line.Background = Ui.Brush("Fail");
            ToolTip = Words.Why(new BarItem { Id = shot.Id, Name = shot.Name, Kind = ItemKind.Photo, Direction = Direction.FromPhone, At = shot.Taken, Why = "gone" });
            return false;
        }
    }

    async Task<string?> Keep()
    {
        line.Background = Ui.Brush("Ink");
        if (!await Fetch()) return null;
        try { return await bar.Trey.KeepAsync(shot); }
        catch (Exception e) { App.Log(e); return null; }
    }
}
