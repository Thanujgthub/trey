using System.Windows.Input;
using System.Windows.Threading;

namespace Trey.Views;

/// <summary>Newest phone photos, downwards. Only the rows in view, and a few either side, exist.</summary>
sealed class PhotoGrid : ScrollViewer
{
    const double Least = 148, Gap = 8, Side = 28, Around = 2;
    readonly IShow show;
    readonly double top;
    readonly Canvas canvas = new() { Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Top };
    readonly Dictionary<string, PhotoTile> tiles = [];
    IReadOnlyList<Shot> shots = [];
    double scale, tile, pitch, left, first;
    int columns = 3;
    // While the window is being sized the pictures are stretched; they are made again once it rests.
    readonly DispatcherTimer resized = new() { Interval = TimeSpan.FromMilliseconds(150) };

    /// <summary>Top is where the first row starts: the bar lies over what is above it.</summary>
    public PhotoGrid(IShow show, double top)
    {
        this.show = show;
        this.top = top;
        Style = Ui.Res<Style>("Upright");
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Focusable = false;
        // One stop for the Tab key, or it would go through the whole camera roll. The arrow keys go from photo to photo.
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        Content = canvas;
        Ui.Wheel(this, true);
        ScrollChanged += (_, _) => Realise();
        SizeChanged += (_, _) =>
        {
            Lay();
            resized.Stop();
            resized.Start();
        };
        resized.Tick += (_, _) =>
        {
            resized.Stop();
            foreach (var t in tiles.Values) t.Decode();
        };
        PreviewKeyDown += Walk;
        // One reached by the keyboard must not stay under the bar.
        GotKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is PhotoTile t && InputManager.Current.MostRecentInputDevice is KeyboardDevice) Reveal(Canvas.GetTop(t));
        };
    }

    protected override void OnDpiChanged(DpiScale old, DpiScale now)
    {
        base.OnDpiChanged(old, now);
        Lay();
    }

    /// <summary>From photo to photo. By itself WPF only knows those that exist and scrolls line by line.</summary>
    void Walk(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not PhotoTile from) return;
        int at = 0, end = shots.Count - 1, page = Math.Max(1, (int)((ViewportHeight - first) / pitch)) * columns;
        while (at < end && shots[at].Id != from.Id) at++;
        int? to = e.Key switch
        {
            Key.Left => at - 1,
            Key.Right => at + 1,
            Key.Up => at < columns ? at : at - columns,
            Key.Down => at / columns == end / columns ? at : at + columns,
            Key.PageUp => at - page,
            Key.PageDown => at + page,
            Key.Home => 0,
            Key.End => end,
            _ => null,
        };
        if (to is not int i || end < 0) return;
        e.Handled = true;
        i = Math.Clamp(i, 0, end);
        Reveal(first + i / columns * pitch);
        // Only now the row is there.
        UpdateLayout();
        if (tiles.TryGetValue(shots[i].Id, out var next)) next.Focus();
    }

    /// <summary>Scrolls no further than needed to have the row that starts at y in view.</summary>
    void Reveal(double y)
    {
        if (y - VerticalOffset < first) ScrollToVerticalOffset(y - first);
        else if (y + pitch > VerticalOffset + ViewportHeight) ScrollToVerticalOffset(y + pitch - ViewportHeight);
    }

    public void Show(IReadOnlyList<Shot> list)
    {
        shots = list;
        Lay();
    }

    void Lay()
    {
        if (ActualWidth <= 0) return;
        double s = Ui.ScaleAt(this), gap = Math.Round(Gap * s) / s, inner = ActualWidth - 2 * Side;
        columns = Math.Max(3, (int)((inner + Gap) / (Least + Gap)));
        tile = Math.Floor((inner - (columns - 1) * gap) / columns * s) / s;
        pitch = tile + gap;
        left = Math.Round((ActualWidth - columns * pitch + gap) / 2 * s) / s;
        first = Math.Round(top * s) / s;
        int rows = (shots.Count + columns - 1) / columns;
        canvas.Height = rows == 0 ? 0 : first + rows * pitch - gap + Side;
        Realise();
    }

    void Realise()
    {
        if (pitch <= 0) return;
        if (Ui.ScaleAt(this) is var now && scale != now)
        {
            // Their pictures are decoded for the pixels of one scale.
            scale = now;
            tiles.Clear();
            canvas.Children.Clear();
        }
        double view = ViewportHeight > 0 ? ViewportHeight : ActualHeight;
        int from = Math.Max(0, (int)((VerticalOffset - first) / pitch - Around) * columns);
        int last = Math.Min(shots.Count - 1, ((int)((VerticalOffset + view - first) / pitch + Around) + 1) * columns - 1);
        var keep = new HashSet<string>();
        for (int i = from; i <= last; i++) Put(i, keep);
        // One the owner waits for stays, however far it is scrolled away, and the one that has the keyboard.
        foreach (var id in tiles.Keys.Where(id => !keep.Contains(id) && !(shots.Count > 0 && (tiles[id].Asked || tiles[id].IsKeyboardFocused))).ToList())
        {
            canvas.Children.Remove(tiles[id]);
            tiles.Remove(id);
        }
        if (shots.Count > 0 && last >= shots.Count - 2 * columns) show.Trey.LoadMoreShots();
    }

    void Put(int i, HashSet<string> keep)
    {
        var shot = shots[i];
        keep.Add(shot.Id);
        if (!tiles.TryGetValue(shot.Id, out var t))
        {
            tiles[shot.Id] = t = new PhotoTile(show, shot, tile, scale, true);
            canvas.Children.Add(t);
        }
        t.Width = t.Height = tile;
        t.TabIndex = i;
        Canvas.SetLeft(t, left + i % columns * pitch);
        Canvas.SetTop(t, first + i / columns * pitch);
    }
}
