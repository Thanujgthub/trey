using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Trey.Views;

/// <summary>Newest phone photos, sideways. Only the tiles in view, and a few either side, exist.</summary>
sealed class PhotoStrip : ScrollViewer
{
    // Six whole tiles and a piece of the seventh, so it shows that there is more.
    public const double Tile = 92;
    const double Gap = 8, Pitch = Tile + Gap, Pad = 18;
    readonly IShow bar;
    readonly Canvas canvas = new() { Height = Tile, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Dictionary<string, PhotoTile> tiles = [];
    IReadOnlyList<Shot> shots = [];
    double scale;

    public PhotoStrip(IShow bar)
    {
        this.bar = bar;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Focusable = false;
        // One stop for the Tab key, or it would go through the whole camera roll. The arrow keys go from photo to photo.
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        Content = canvas;
        Ui.Wheel(this);
        ScrollChanged += (_, _) => Realise();
    }

    public void Show(IReadOnlyList<Shot> list)
    {
        shots = list;
        canvas.Width = list.Count == 0 ? 0 : Pad * 2 + list.Count * Pitch - Gap;
        Realise();
    }

    public void Rewind() => ScrollToHorizontalOffset(0);

    void Realise()
    {
        if (scale != Ui.Scale)
        {
            // Their pictures are decoded for the pixels of one scale.
            scale = Ui.Scale;
            tiles.Clear();
            canvas.Children.Clear();
        }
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
                tiles[shot.Id] = tile = new PhotoTile(bar, shot, Tile, Ui.Scale);
                canvas.Children.Add(tile);
            }
            Canvas.SetLeft(tile, Pad + i * Pitch);
        }
        // One the owner waits for stays, however far it is scrolled away.
        foreach (var id in tiles.Keys.Where(id => !keep.Contains(id) && !(tiles[id].Asked && shots.Any(s => s.Id == id))).ToList())
        {
            canvas.Children.Remove(tiles[id]);
            tiles.Remove(id);
        }
        if (shots.Count > 0 && last >= shots.Count - 8) bar.Trey.LoadMoreShots();
    }
}

sealed class PhotoTile : Button
{
    readonly IShow bar;
    readonly Shot shot;
    readonly Border line, shade;
    readonly TextBlock part = Ui.Text(Words.Part(0), 13, FontWeights.SemiBold);
    readonly Border back = new() { CornerRadius = new CornerRadius(12) };
    readonly double scale;
    public const long PrefetchLimit = 32L << 20;
    readonly Border? badge;
    readonly bool exact;
    BitmapSource? picture;
    int made;
    readonly DispatcherTimer rest = new() { Interval = TimeSpan.FromMilliseconds(120) };
    bool dragged;

    /// <summary>The owner wants it now, it is not fetched ahead.</summary>
    public bool Asked { get; private set; }

    public string Id => shot.Id;

    public bool Selected
    {
        set
        {
            if (badge is null) return;
            badge.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            System.Windows.Automation.AutomationProperties.SetItemStatus(this, value ? Words.Selected : "");
        }
    }

    /// <summary>Exact: the picture is made for the very pixels of the tile and copied, not resampled, in every frame.</summary>
    public PhotoTile(IShow bar, Shot shot, double size, double scale, PhotoGrid? owner = null)
    {
        this.bar = bar;
        this.shot = shot;
        this.scale = scale;
        exact = owner is not null;
        Width = Height = size;
        Style = Ui.Res<Style>("Bare");
        Decode();
        var grid = new Grid();
        if (picture is null)
        {
            var kind = Ui.Icon(shot.IsVideo ? "Video" : "Image", 22);
            kind.Brush = Ui.Brush("Ink3");
            back.Child = kind;
        }
        grid.Children.Add(back);
        var hover = new Border { CornerRadius = new CornerRadius(12), BorderBrush = Ui.Brush("Line"), BorderThickness = new Thickness(1) };
        grid.Children.Add(hover);
        if (shot.IsVideo && shot.Length > TimeSpan.Zero)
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
        part.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        part.HorizontalAlignment = HorizontalAlignment.Center;
        part.VerticalAlignment = VerticalAlignment.Center;
        shade = new Border { Child = part, Background = new SolidColorBrush(Color.FromArgb(115, 0, 0, 0)), CornerRadius = new CornerRadius(12), Visibility = Visibility.Collapsed };
        grid.Children.Add(shade);
        if (owner is not null)
        {
            var tick = Ui.Icon("Check", 16);
            tick.Brush = Brushes.Black;
            badge = new Border
            {
                Child = tick, Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Ui.Brush("Ink"),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8, 8, 0, 0), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            };
            grid.Children.Add(badge);
        }
        Content = grid;
        Ui.Name(this, $"{shot.Name}, {Words.Size(shot.Size)}");
        // Fetched while the pointer rests on it, so a drag starts at once. A long video only when it is asked for.
        MouseEnter += (_, _) => { hover.BorderBrush = Ui.Brush("Ink2"); if (shot.Size < PrefetchLimit) rest.Start(); };
        MouseLeave += (_, _) => { hover.BorderBrush = Ui.Brush("Line"); rest.Stop(); };
        rest.Tick += async (_, _) => { rest.Stop(); await Fetch(); };
        PreviewMouseLeftButtonDown += (_, _) => dragged = false;
        // Enter after a drag is a click of its own.
        PreviewKeyDown += (_, _) => dragged = false;
        Click += async (_, _) =>
        {
            if (dragged || owner?.Clicked(shot, Keyboard.Modifiers) == true) return;
            if (await Keep() is string path) Os.Open(path);
        };
        bool Held() => IsMouseCaptured && Mouse.LeftButton == MouseButtonState.Pressed;
        Ui.Draggable(this, async () =>
        {
            dragged = true;
            bool smaller = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            IReadOnlyList<string> paths;
            if (owner?.Selected(Id) == true && owner.SelectedCount > 1) paths = await Wait(owner.SelectedFiles(smaller, Held, p => part.Text = Words.Part(p)));
            else
            {
                var path = smaller && !shot.IsVideo ? await Small() : await Keep(held: Held);
                if (path is null) return;
                paths = [path];
            }
            if (paths.Count == 0 || !Held()) return;
            ReleaseMouseCapture();
            bar.DragOut(this, paths, picture);
        });
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item(Words.Open, async () => { if (await Keep() is string path) Os.Open(path); }));
        menu.Items.Add(Ui.Item(Words.Copy, async () =>
        {
            if (owner?.Selected(Id) == true) owner.CopySelection();
            else if (await Keep() is string path) _ = Os.SetFiles([path]);
        }));
        if (!shot.IsVideo) menu.Items.Add(Ui.Item(Words.CopySmaller, async () => { if (await Keep(false) is string path) Shows.CopySmaller(bar, path); }));
        menu.Items.Add(Ui.Item(Words.Show, async () => { if (await Keep() is string path) Os.ShowInFolder(path); }));
        bar.Menu(this, menu);
    }

    /// <summary>Makes the picture for the size the tile has now.</summary>
    public void Decode()
    {
        int pixels = (int)Math.Round(Width * scale);
        if (pixels == made) return;
        made = pixels;
        picture = Ui.Picture(shot.Thumb, pixels);
        back.Background = picture is null ? Ui.Brush("Fill1") : new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        if (exact) RenderOptions.SetBitmapScalingMode(back, BitmapScalingMode.NearestNeighbor);
    }

    /// <summary>Null when it is here, else why not.</summary>
    async Task<string?> Fetch()
    {
        line.Background = Ui.Brush("Ink");
        ToolTip = null;
        try
        {
            await bar.Trey.FetchAsync(shot, new Progress<double>(p =>
            {
                part.Text = Words.Part(p);
                line.Width = p < 1 && shade.Visibility != Visibility.Visible ? (Width - 20) * p : 0;
            }));
            line.Width = 0;
            return null;
        }
        catch (Exception e)
        {
            App.Log(e);
            line.Width = Width - 20;
            line.Background = Ui.Brush("Fail");
            var why = Words.Why((e as IOException)?.Message, Direction.FromPhone);
            ToolTip = why;
            return why;
        }
    }

    /// <summary>For a drag with Shift: a smaller copy, and nothing in the received folder.</summary>
    async Task<string?> Small()
    {
        if (await Keep(false) is not string path) return null;
        var small = await Os.Smaller(path, bar.Trey.TempFolder);
        if (small is null) bar.Say(Words.CouldNotShrink, null, true);
        return small;
    }

    /// <summary>The tile stays and says how far it is while the owner waits.</summary>
    async Task<T> Wait<T>(Task<T> work)
    {
        Asked = true;
        if (await Task.WhenAny(work, Task.Delay(250)) != work)
        {
            line.Width = 0;
            shade.Visibility = Visibility.Visible;
        }
        try { return await work; }
        finally
        {
            shade.Visibility = Visibility.Collapsed;
            Asked = false;
        }
    }

    /// <summary>Its file: in the received folder, or only fetched.</summary>
    /// <param name="held">False when a drag was let go meanwhile: then it is not kept.</param>
    async Task<string?> Keep(bool lasting = true, Func<bool>? held = null)
    {
        var why = await Wait(Fetch());
        // The phone went away in between: a viewer that opens minutes later only startles.
        if (!IsLoaded || why is null && held?.Invoke() == false) return null;
        try { if (why is null) return await (lasting ? bar.Trey.KeepAsync(shot) : bar.Trey.FetchAsync(shot)); }
        catch (Exception e)
        {
            App.Log(e);
            why = Words.Why(e);
        }
        bar.Say(why, null, true);
        return null;
    }
}
