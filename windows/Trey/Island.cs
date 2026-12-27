using System.Diagnostics;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Trey.Shell;
using Trey.Views;

namespace Trey;

enum BarState { Hidden, Tucked, Rest, Live, Drop, Open, Find, Compare, Settings }

/// <summary>The bar itself: decides its state in one place, moves the shape, shows the right view.</summary>
sealed class Island : Grid
{
    public const double CanvasWidth = 720, CanvasHeight = 420;

    public ITrey Trey { get; }
    public BarState State { get; private set; } = BarState.Hidden;
    public double WindowLeft { get; private set; }
    public event Action? Moved;
    /// <summary>Seconds between drawn frames, collected only while measuring.</summary>
    public List<double>? FrameTimes;
    /// <summary>Stills and films call Step themselves.</summary>
    public bool Manual;

    double screen;
    readonly System.Windows.Shapes.Path fill = new() { Fill = Brushes.Black }, hair = new() { StrokeThickness = 1, IsHitTestVisible = false };
    readonly Grid content = new();
    readonly Spring w = new(64), h = new(0), r = new(4), s = new(3), cx = new(CanvasWidth / 2), lift = new(0);
    readonly Border ghost = new() { Width = 56, Height = 56, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };

    readonly Canvas tucked = new() { Width = 64, Height = 5 }, rest = new() { Width = 104, Height = 28 };
    readonly Rectangle tuckedLine = new() { Width = 26, Height = 2, RadiusX = 1, RadiusY = 1 };
    readonly Ellipse restDot = new() { Width = 7, Height = 7, StrokeThickness = 1.2 };
    readonly Icon restPhone = Ui.Icon("Smartphone", 14);
    readonly TextBlock restBattery = Ui.Text("", 12.5, FontWeights.SemiBold);
    readonly StackPanel restRow = new() { Orientation = Orientation.Horizontal };
    readonly OpenView open;
    readonly DropView drop = new();
    readonly LiveView live;
    readonly PairView pair;
    readonly SettingsView settings;
    readonly Dictionary<FrameworkElement, double> alpha = [];
    FrameworkElement? shown;
    double shownFor;

    bool wantOpen, wantSettings, dragOver, dragOut, modal, finding, hooked, leaving;
    double leaveT;
    Front front = Front.Normal;
    ContextMenu? menu;

    readonly Dictionary<string, ItemState> seen = [];
    readonly HashSet<string> crossing = [];
    DateTime holdUntil, clipUntil;
    string? clip;

    readonly DispatcherTimer openTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    readonly DispatcherTimer closeTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly DispatcherTimer holdTimer = new();
    readonly DispatcherTimer dragGone = new() { Interval = TimeSpan.FromMilliseconds(80) };
    readonly DispatcherTimer minute = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly DispatcherTimer menuWatch = new() { Interval = TimeSpan.FromMilliseconds(60) };

    public Island(ITrey trey, double screenWidth)
    {
        Trey = trey;
        screen = screenWidth;
        Width = CanvasWidth;
        Height = CanvasHeight;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        UseLayoutRounding = true;
        System.Windows.Documents.TextElement.SetFontFamily(this, Ui.Res<FontFamily>("Font"));
        System.Windows.Documents.TextElement.SetForeground(this, Brushes.White);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        hair.Stroke = Ui.Brush("Line");

        open = new OpenView(this);
        live = new LiveView(this);
        pair = new PairView(this);
        settings = new SettingsView(this);

        Canvas.SetLeft(tuckedLine, 19);
        Canvas.SetTop(tuckedLine, 1);
        tucked.Children.Add(tuckedLine);
        restBattery.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        restBattery.Margin = new Thickness(7, 0, 0, 1);
        restPhone.Margin = new Thickness(10, 0, 0, 0);
        restDot.VerticalAlignment = restPhone.VerticalAlignment = restBattery.VerticalAlignment = VerticalAlignment.Center;
        restRow.Children.Add(restDot);
        restRow.Children.Add(restPhone);
        restRow.Children.Add(restBattery);
        restRow.Height = 28;
        restRow.HorizontalAlignment = HorizontalAlignment.Center;
        var restBox = new Grid { Width = 104, Height = 28 };
        restBox.Children.Add(restRow);
        rest.Children.Add(restBox);

        foreach (var view in new FrameworkElement[] { tucked, rest, live, drop, open, pair, settings })
        {
            view.HorizontalAlignment = HorizontalAlignment.Left;
            view.VerticalAlignment = VerticalAlignment.Top;
            view.RenderTransform = new TranslateTransform();
            view.Visibility = Visibility.Collapsed;
            alpha[view] = 0;
            content.Children.Add(view);
        }
        ghost.RenderTransformOrigin = new Point(0.5, 0.5);
        content.Children.Add(ghost);
        Children.Add(fill);
        Children.Add(content);
        Children.Add(hair);

        foreach (var item in trey.Items)
        {
            seen[item.Id] = item.State;
            if (item.State == ItemState.Moving) crossing.Add(item.Id);
        }

        openTimer.Tick += (_, _) => { openTimer.Stop(); SetOpen(true); };
        closeTimer.Tick += (_, _) => CloseIfGone();
        holdTimer.Tick += (_, _) => { holdTimer.Stop(); Update(); };
        dragGone.Tick += (_, _) => { dragGone.Stop(); dragOver = false; Update(); };
        minute.Tick += (_, _) => open.ShowItems();
        menuWatch.Tick += (_, _) => WatchMenu();

        trey.PhoneChanged += () => { open.ShowPhone(); settings.Show(); ShowItems(); };
        trey.ShotsChanged += () => { open.ShowShots(); Update(); };
        trey.ItemChanged += OnItem;
        trey.ItemRemoved += id => { seen.Remove(id); crossing.Remove(id); ShowItems(); };
        trey.FoundChanged += Update;
        trey.PairingChanged += Update;
        trey.SettingsChanged += () => { settings.Show(); open.ShowShots(); Update(); };
        trey.ClipboardArrived += text =>
        {
            Os.SetText(text);
            clip = text;
            clipUntil = DateTime.UtcNow.AddSeconds(2);
            Update();
        };

        MouseEnter += (_, _) => Pointer(true);
        MouseLeave += (_, _) => Pointer(false);
        MouseLeftButtonDown += Pressed;
        MouseMove += Dragged;
        MouseLeftButtonUp += Released;
        AllowDrop = true;
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += (_, _) => dragGone.Start();
        Drop += OnDrop;
        var own = new ContextMenu();
        own.Items.Add(Ui.Item(Words.Settings, () => ShowSettings(true)));
        own.Items.Add(Ui.Item(Words.Quit, Application.Current.Shutdown));
        Menu(this, own);
        ContextMenuOpening += (_, _) =>
        {
            bool small = State is BarState.Tucked or BarState.Rest;
            ContextMenuService.SetPlacement(this, small ? PlacementMode.Relative : PlacementMode.MousePoint);
            ContextMenuService.SetHorizontalOffset(this, small ? cx.Value - 80 : 0);
            ContextMenuService.SetVerticalOffset(this, small ? h.Target + 6 : 0);
        };

        Update();
        cx.Jump(); // appear in place; only the height drops out of the edge
    }

    public void Resize(double screenWidth)
    {
        screen = screenWidth;
        Update();
    }

    // ---- the one place that decides ----

    BarState Decide()
    {
        if (dragOver || leaving && State == BarState.Drop) return BarState.Drop;
        if (front == Front.FullScreen) return BarState.Hidden;
        if (Trey.Pairing.Step == PairStep.Compare) return BarState.Compare;
        if (wantOpen) return wantSettings ? BarState.Settings : Trey.Phone.State == LinkState.Unpaired ? BarState.Find : BarState.Open;
        if (LiveNow()) return BarState.Live;
        return front == Front.Maximized ? BarState.Tucked : BarState.Rest;
    }

    bool LiveNow()
    {
        var now = DateTime.UtcNow;
        if (now >= clipUntil) clip = null;
        bool moving = Trey.Items.Any(i => i.State == ItemState.Moving && crossing.Contains(i.Id));
        // The pointer resting on a finished one keeps it, so it can be dragged away.
        bool held = now < holdUntil || IsMouseOver && State == BarState.Live || dragOut && State == BarState.Live;
        if (!moving && !held && clip is null) crossing.Clear();
        return clip is not null || crossing.Count > 0 && (moving || held);
    }

    public void Update()
    {
        var state = Decide();
        bool changed = state != State;
        if (changed)
        {
            if (state is BarState.Open && State is not BarState.Settings) { open.Rewind(); open.ShowItems(); Trey.Nudge(); }
            if (state != BarState.Find) pair.Typing(false);
            minute.IsEnabled = state == BarState.Open;
            State = state;
        }
        bool wantFind = state == BarState.Find;
        if (wantFind != finding)
        {
            finding = wantFind;
            if (finding) Trey.StartFinding(); else Trey.StopFinding();
        }

        var p = Trey.Phone;
        bool on = p.State == LinkState.Connected;
        tuckedLine.Fill = Ui.Brush(on ? "Live" : "Ink3");
        restDot.Fill = on ? Ui.Brush("Live") : null;
        restDot.Stroke = on ? null : Ui.Brush("Ink3");
        restPhone.Brush = Ui.Brush(on ? "Ink" : "Ink3");
        restBattery.Text = on && p.Battery is int b ? b.ToString() : "";
        restBattery.Visibility = restBattery.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        FrameworkElement? view = state switch
        {
            BarState.Tucked => tucked,
            BarState.Rest => rest,
            BarState.Live => live,
            BarState.Drop => drop,
            BarState.Open => open,
            BarState.Find or BarState.Compare => pair,
            BarState.Settings => settings,
            _ => null,
        };
        if (state == BarState.Live) live.Show([.. Trey.Items.Where(i => crossing.Contains(i.Id))], clip);
        if (view == pair) pair.Show(state == BarState.Compare);
        if (view != shown)
        {
            shown = view;
            shownFor = 0;
            if (view is not null) view.Visibility = Visibility.Visible;
        }

        var (width, height, radius, shoulder) = state switch
        {
            BarState.Tucked => (64.0, 5.0, 4.0, 3.0),
            BarState.Rest => (104, 28, 13, 7),
            BarState.Live => (348, 64, 24, 10),
            BarState.Drop => (400, 148, 28, 12),
            BarState.Open => (652, open.Height, 28, 12),
            BarState.Find or BarState.Compare => (420, pair.Height, 28, 12),
            BarState.Settings => (460, settings.Height, 28, 12),
            _ => (64, 0, 4, 3),
        };
        // Opening has a little bounce, closing has none.
        bool growing = width * height > w.Target * h.Target;
        if (width != w.Target || height != h.Target)
            foreach (var spring in new[] { w, h, r, s, cx }) spring.Tune(growing ? 0.34 : 0.26, growing ? 0.86 : 1.0);
        w.Target = width;
        h.Target = height;
        r.Target = radius;
        s.Target = shoulder;
        Place(width, shoulder);

        System.Windows.Automation.AutomationProperties.SetName(this, Words.BarName(state, p));
        var until = new[] { holdUntil, clipUntil }.Where(t => t > DateTime.UtcNow).DefaultIfEmpty().Min();
        holdTimer.Stop();
        if (until != default)
        {
            holdTimer.Interval = until - DateTime.UtcNow + TimeSpan.FromMilliseconds(15);
            holdTimer.Start();
        }
        Animate();
    }

    void Place(double width, double shoulder)
    {
        double center = (moving ?? Trey.Settings.BarPosition) * screen, half = width / 2 + shoulder;
        double left = Snapped(Math.Clamp(center - CanvasWidth / 2, 0, Math.Max(0, screen - CanvasWidth)));
        cx.Target = Math.Clamp(center, half, Math.Max(half, screen - half)) - left;
        if (left == WindowLeft) return;
        // The window jumps, the bar stays where it was on screen and springs from there.
        cx.Value += WindowLeft - left;
        WindowLeft = left;
        Moved?.Invoke();
    }

    static double Snapped(double v) => Math.Round(v * Ui.Scale) / Ui.Scale;

    // ---- motion ----

    static bool Reduced => !SystemParameters.ClientAreaAnimation;
    TimeSpan lastFrame;
    readonly Stopwatch frameClock = new();

    void Animate()
    {
        Draw(0);
        if (hooked || Manual || Settled) return;
        hooked = true;
        lastFrame = default;
        CompositionTarget.Rendering += Frame;
    }

    bool Settled => w.AtRest && h.AtRest && r.AtRest && s.AtRest && cx.AtRest && lift.AtRest && !leaving && alpha.All(a => a.Value == (a.Key == shown ? 1 : 0));

    void Frame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == lastFrame) return;
        double dt = lastFrame == default ? 1 / 144.0 : Math.Min((now - lastFrame).TotalSeconds, 0.05);
        if (FrameTimes is not null)
        {
            if (lastFrame != default) FrameTimes.Add(frameClock.Elapsed.TotalMilliseconds);
            frameClock.Restart();
        }
        lastFrame = now;
        Step(dt);
        if (!Settled) return;
        hooked = false;
        CompositionTarget.Rendering -= Frame;
    }

    public void Step(double dt)
    {
        if (leaving) Leave(dt);
        foreach (var spring in new[] { w, h, r, s, cx, lift })
            if (Reduced) spring.Jump(); else spring.Step(dt);
        Draw(dt);
    }

    /// <summary>Everything at its resting place at once, for still pictures.</summary>
    public void Snap()
    {
        foreach (var spring in new[] { w, h, r, s, cx, lift }) spring.Jump();
        shownFor = 1;
        Draw(1);
    }

    void Draw(double dt)
    {
        fill.Data = content.Clip = Notch.Build(cx.Value, w.Value, h.Value, r.Value, s.Value, true);
        hair.Data = Notch.Build(cx.Value, w.Value, h.Value, r.Value, s.Value, false, 0.4);
        shownFor += dt;
        live.Lift = lift.Value;
        foreach (var view in alpha.Keys.ToList())
        {
            double a = alpha[view];
            // In: 140 ms after a 50 ms wait, rising 6. Out: 80 ms.
            a = view == shown ? (shownFor > 0.05 ? Math.Min(1, a + dt / 0.14) : a) : Math.Max(0, a - dt / 0.08);
            alpha[view] = a;
            double eased = 1 - (1 - a) * (1 - a);
            view.Opacity = eased;
            view.IsHitTestVisible = view == shown;
            if (a == 0 && view != shown) view.Visibility = Visibility.Collapsed;
            var move = (TranslateTransform)view.RenderTransform;
            move.X = Snapped(cx.Value - view.Width / 2);
            move.Y = view == shown && !Reduced ? Snapped(6 * (1 - eased)) : 0;
        }
    }

    // ---- leaving through the edge ----

    void Send(Incoming what, BitmapSource? picture)
    {
        if (what.IsEmpty) return;
        Fly(picture, what.Files.Count > 0 ? "File" : "Type");
        if (what.Files.Count > 0) Trey.SendFiles(what.Files);
        else Trey.SendText(what.Text!);
    }

    public void Send(Incoming what) => Send(what, null);

    public void Fly(BitmapSource? picture, string icon)
    {
        if (Reduced) return;
        ghost.Background = picture is null ? new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33)) : new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        ghost.Child = picture is null ? Ui.Icon(icon, 24) : null;
        ghost.Visibility = Visibility.Visible;
        leaving = true;
        leaveT = 0;
        Leave(0);
        Update();
    }

    void Leave(double dt)
    {
        leaveT += dt;
        double t = Math.Min(1, leaveT / 0.26), eased = t * t * t;
        double from = Math.Max(8, h.Target / 2 - 28), y = from - (from + 60) * eased, k = 1 - 0.28 * t;
        var move = new TransformGroup();
        move.Children.Add(new ScaleTransform(k, k));
        move.Children.Add(new TranslateTransform(cx.Value - 28, y));
        ghost.RenderTransform = move;
        if (t < 1) return;
        leaving = false;
        ghost.Visibility = Visibility.Collapsed;
        Update();
        h.Velocity += 180; // the 4 px bump
    }

    // ---- items ----

    void OnItem(BarItem item)
    {
        bool known = seen.TryGetValue(item.Id, out var before);
        seen[item.Id] = item.State;
        if (item.State == ItemState.Moving) crossing.Add(item.Id);
        else if ((!known || before != item.State) && item.State is ItemState.Done or ItemState.Failed && !wantOpen)
        {
            crossing.Add(item.Id);
            bool came = item.Direction == Direction.FromPhone;
            var until = DateTime.UtcNow.AddSeconds(came || item.State == ItemState.Failed ? 5 : 2);
            if (until > holdUntil) holdUntil = until;
            if (came && item.State == ItemState.Done && !Reduced)
            {
                lift.Tune(0.34, 0.86);
                lift.Value = -56;
            }
        }
        ShowItems();
    }

    bool stale;

    /// <summary>Once for all changes since the last frame: a folder of thousands of files makes thousands of them.</summary>
    void ShowItems()
    {
        if (stale) return;
        stale = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            stale = false;
            if (State == BarState.Open) open.ShowItems();
            Update();
        });
    }

    // ---- pointer ----

    bool Held => menu is not null || dragOut || modal;

    public void Pointer(bool over)
    {
        openTimer.Stop();
        closeTimer.Stop();
        if (over)
        {
            // A finished transfer must stay as it is under the pointer, or it could not be dragged out.
            bool finished = State == BarState.Live && !Trey.Items.Any(i => i.State == ItemState.Moving);
            if (!wantOpen && !finished && down is null) openTimer.Start();
        }
        else closeTimer.Start();
    }

    void CloseIfGone()
    {
        if (Held) return;
        closeTimer.Stop();
        if (IsMouseOver || pair.IsKeyboardFocusWithin) return;
        if (State == BarState.Live) holdUntil = DateTime.UtcNow.AddSeconds(0.4);
        SetOpen(false);
    }

    int menuAway;

    /// <summary>The bar never takes the focus, so its menus do not see clicks in other apps.</summary>
    void WatchMenu()
    {
        if (menu is null) return;
        bool clicked = GetAsyncKeyState(1) != 0 | GetAsyncKeyState(2) != 0;
        // While a menu is open it has the mouse, so WPF says that the pointer is over it wherever it is.
        GetCursorPos(out var p);
        Point at = new(p.X, p.Y), inMenu = menu.PointFromScreen(at);
        if (new Rect(menu.RenderSize).Contains(inMenu) || fill.Data.FillContains(PointFromScreen(at))) menuAway = 0;
        else if (clicked || ++menuAway > 25) menu.IsOpen = false;
    }

    public void SetOpen(bool on)
    {
        wantOpen = on;
        if (!on) wantSettings = false;
        Update();
    }

    public void ShowSettings(bool on)
    {
        wantSettings = on;
        if (on) wantOpen = true;
        settings.Show();
        Update();
    }

    public void SetFront(Front value)
    {
        front = value;
        if (value != Front.Normal && !IsMouseOver) wantOpen = wantSettings = false;
        Update();
    }

    public void Menu(FrameworkElement owner, ContextMenu context, Action<ContextMenu>? fill = null)
    {
        owner.ContextMenu = context;
        if (fill is not null) owner.ContextMenuOpening += (_, _) => fill(context);
        context.Opened += (_, _) =>
        {
            openTimer.Stop();
            menu = context;
            menuAway = 0;
            menuWatch.Start();
        };
        context.Closed += (_, _) =>
        {
            menu = null;
            menuWatch.Stop();
            if (!IsMouseOver) closeTimer.Start();
        };
    }

    public void Modal(Action dialog)
    {
        modal = true;
        try { dialog(); }
        finally
        {
            modal = false;
            if (!IsMouseOver) closeTimer.Start();
        }
    }

    public void DragOut(DependencyObject source, IReadOnlyList<string> paths, BitmapSource? picture)
    {
        dragOut = true;
        try { Os.Drag(source, paths, picture); }
        finally
        {
            dragOut = false;
            Update();
            if (!IsMouseOver) closeTimer.Start();
        }
    }

    // ---- click and sideways move ----

    double? down, moving;
    double downCenter;

    // WPF's own mouse position is relative to the window, which moves during the drag.
    struct Pixel { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetCursorPos(out Pixel point);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    static double ScreenX() { GetCursorPos(out var p); return p.X / Ui.Scale; }

    void Pressed(object sender, MouseButtonEventArgs e)
    {
        // The open bar is moved by its header.
        if (State is not (BarState.Tucked or BarState.Rest) && e.GetPosition(this).Y > 48) return;
        down = ScreenX();
        downCenter = cx.Value + WindowLeft;
        openTimer.Stop();
        CaptureMouse();
    }

    void Dragged(object sender, MouseEventArgs e)
    {
        if (down is not double from || e.LeftButton != MouseButtonState.Pressed) return;
        double delta = ScreenX() - from;
        if (moving is null && Math.Abs(delta) < 6) return;
        moving = Math.Clamp((downCenter + delta) / screen, 0, 1);
        Place(w.Target, s.Target);
        cx.Jump();
        Draw(0);
    }

    void Released(object sender, MouseButtonEventArgs e)
    {
        bool wasDown = down is not null;
        down = null;
        if (wasDown) ReleaseMouseCapture();
        if (moving is double place)
        {
            Trey.Update(Trey.Settings with { BarPosition = place });
            moving = null;
        }
        else if (!wantOpen) { openTimer.Stop(); SetOpen(true); }
    }

    // ---- drop ----

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        dragGone.Stop();
        if (dragOut) return;
        DropPeek peek = default;
        Os.Guard(() => peek = Os.Peek(e.Data));
        if (!peek.CanSend) return;
        e.Effects = DragDropEffects.Copy;
        drop.Show(peek.IsText ? Words.Text : Words.DropInfo(peek.Count, peek.Bytes));
        if (dragOver) return;
        dragOver = true;
        Update();
    }

    public void ShowDrop(string info)
    {
        drop.Show(info);
        dragOver = true;
        Update();
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        dragGone.Stop();
        if (dragOut) return;
        // Read now: a mail attachment or a picture from a browser is gone once this returns.
        var what = Incoming.Nothing;
        Os.Guard(() => what = Os.Read(e.Data, Trey.TempFolder));
        e.Effects = what.IsEmpty ? DragDropEffects.None : DragDropEffects.Copy;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Os.Guard(() => Send(what));
            dragOver = false;
            Update();
        });
    }
}
