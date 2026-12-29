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
    // Selection belongs to the camera roll, not to the short-lived tiles.
    readonly Dictionary<string, (CancellationTokenSource Stop, long Ahead)> selected = [];
    string? anchor;
    // Ctrl+C goes on whatever is selected afterwards.
    CancellationTokenSource? copying;
    public int SelectedCount => selected.Count;
    public event Action? SelectionChanged;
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
        Unloaded += (_, _) =>
        {
            ClearSelection();
            copying?.Cancel();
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

    /// <param name="lost">The link is gone for now, the photos are not.</param>
    public void Show(IReadOnlyList<Shot> list, bool lost = false)
    {
        if (!lost && !ReferenceEquals(shots, list) && (anchor is not null || selected.Count > 0))
        {
            var ids = list.Select(s => s.Id).ToHashSet();
            if (anchor is not null && !ids.Contains(anchor)) anchor = null;
            foreach (var id in selected.Keys.Where(id => !ids.Contains(id)).ToArray()) Deselect(id);
        }
        shots = list;
        Lay();
    }

    public bool Selected(string id) => selected.ContainsKey(id);

    void Deselect(string id)
    {
        if (!selected.Remove(id, out var one)) return;
        one.Stop.Cancel();
        one.Stop.Dispose();
    }

    public void ClearSelection()
    {
        anchor = null;
        if (selected.Count == 0) return;
        foreach (var id in selected.Keys.ToArray()) Deselect(id);
        RefreshSelection();
    }

    void RefreshSelection()
    {
        foreach (var tile in tiles.Values) tile.Selected = Selected(tile.Id);
        SelectionChanged?.Invoke();
    }

    // Only the button's completed click reaches here. Shift held during a drag still means a smaller JPEG.
    public bool Clicked(Shot shot, ModifierKeys keys)
    {
        // Deleted on the phone while its tile was still there.
        if (!shots.Any(s => s.Id == shot.Id)) return true;
        bool toggle = keys.HasFlag(ModifierKeys.Control), range = keys.HasFlag(ModifierKeys.Shift);
        var previous = anchor;
        anchor = shot.Id;
        if (!toggle && !range)
        {
            ClearSelection();
            anchor = shot.Id;
            return false;
        }
        if (range)
        {
            var list = shots.ToList();
            int to = list.FindIndex(s => s.Id == shot.Id), from = list.FindIndex(s => s.Id == previous);
            if (to < 0) return true;
            if (from < 0) from = to;
            // The next range starts at the same photo, as in Explorer.
            else anchor = previous;
            var span = list.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1);
            if (!toggle)
            {
                var keep = span.Select(s => s.Id).ToHashSet();
                foreach (var id in selected.Keys.Where(id => !keep.Contains(id)).ToArray()) Deselect(id);
            }
            foreach (var s in span) SelectShot(s);
        }
        else if (Selected(shot.Id)) Deselect(shot.Id);
        else SelectShot(shot);
        RefreshSelection();
        return true;
    }

    async void SelectShot(Shot shot)
    {
        if (Selected(shot.Id)) return;
        // All that is fetched ahead together stays under the limit, however many are selected.
        bool ahead = selected.Values.Sum(s => s.Ahead) + shot.Size <= PhotoTile.PrefetchLimit;
        var stop = new CancellationTokenSource();
        selected[shot.Id] = (stop, ahead ? shot.Size : 0);
        if (!ahead) return;
        try { await show.Trey.FetchAsync(shot, cancel: stop.Token); }
        catch (OperationCanceledException) { }
        catch (Exception e) { App.Log(e); } // A drag or copy retries and reports any failure.
    }

    public async void CopySelection()
    {
        if (!shots.Any(s => Selected(s.Id))) return;
        var asked = Environment.TickCount64;
        copying?.Cancel();
        var mine = copying = new CancellationTokenSource();
        try
        {
            var paths = await SelectedFiles(false, copy: mine.Token);
            // Something copied since then is what the owner wants to paste.
            if (paths.Count > 0 && Os.OwnerCopied <= asked && await Os.SetFiles(paths) is false)
                show.Say(Words.CouldNotCopy, Words.ClipboardBusy, true);
        }
        finally
        {
            if (copying == mine) copying = null;
            mine.Dispose();
        }
    }

    /// <summary>The files of what is selected now, without those that cannot be had.</summary>
    /// <param name="held">False when the mouse was let go meanwhile: then nothing is kept.</param>
    /// <param name="part">How much of them is here.</param>
    /// <param name="copy">For a copy: only this stops it, not another selection.</param>
    public async Task<IReadOnlyList<string>> SelectedFiles(bool smaller, Func<bool>? held = null, Action<double>? part = null, CancellationToken copy = default)
    {
        var group = shots.Where(s => Selected(s.Id)).Select(s => (Shot: s, Stop: copy.CanBeCanceled ? copy : selected[s.Id].Stop.Token)).ToArray();
        var errors = new List<Exception>();
        bool Stopped() => !IsLoaded || group.All(g => g.Stop.IsCancellationRequested);
        async Task<string?> Try(Func<Task<string>> get)
        {
            try { return await get(); }
            catch (Exception e)
            {
                if (e is not OperationCanceledException) App.Log(e);
                errors.Add(e);
                return null;
            }
        }
        int here = 0;
        part?.Invoke(0);
        // Everything is here before the first is kept: letting go early leaves nothing in the received folder.
        var paths = await Task.WhenAll(group.Select(async g =>
        {
            var path = await Try(() => show.Trey.FetchAsync(g.Shot, cancel: g.Stop));
            part?.Invoke((double)++here / group.Length);
            return path;
        }));
        if (Stopped() || paths.Any(p => p is not null) && held?.Invoke() == false) return [];
        // Smaller copies of photos never come on the list.
        bool Keeps(int i) => paths[i] is not null && !(smaller && !group[i].Shot.IsVideo);
        int kept = Enumerable.Range(0, group.Length).Count(Keeps);
        string? batch = kept > 1 ? "b-" + Guid.NewGuid().ToString("N") : null;
        paths = await Task.WhenAll(group.Select((g, i) => Keeps(i) ? Try(() => show.Trey.KeepAsync(g.Shot, g.Stop, batch, kept)) : Task.FromResult(paths[i])));
        // Decode one full-size photo at a time, even for a long range.
        if (smaller)
            for (int i = 0; i < group.Length; i++)
            {
                if (group[i].Shot.IsVideo || paths[i] is not string path) continue;
                if (await Os.Smaller(path, show.Trey.TempFolder) is not string jpeg)
                {
                    show.Say(Words.CouldNotShrink, null, true);
                    return [];
                }
                paths[i] = jpeg;
            }
        if (Stopped()) return [];
        string[] whole = [.. paths.OfType<string>()];
        // One that was only taken out of the selection is no failure, unless the others came.
        if (whole.Length > 0 && errors.Count > 0 || errors.Exists(e => e is not OperationCanceledException))
            show.Say(Words.LeftOut(errors.Count), errors.Find(e => e is not OperationCanceledException) is { } why ? Words.Why(why) : null, true);
        return whole;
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
        // One the owner waits for stays, however far it is scrolled away, and the one that has the keyboard. Not when it was deleted on the phone.
        foreach (var id in tiles.Keys.Where(id => !keep.Contains(id) && !((tiles[id].Asked || tiles[id].IsKeyboardFocused) && shots.Any(s => s.Id == id))).ToList())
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
            tiles[shot.Id] = t = new PhotoTile(show, shot, tile, scale, this) { Selected = Selected(shot.Id) };
            canvas.Children.Add(t);
        }
        t.Width = t.Height = tile;
        t.TabIndex = i;
        Canvas.SetLeft(t, left + i % columns * pitch);
        Canvas.SetTop(t, first + i / columns * pitch);
    }
}
