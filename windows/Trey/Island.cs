using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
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
sealed class Island : Grid, IShow
{
    public const double CanvasWidth = 720, CanvasHeight = 496;

    public ITrey Trey { get; }
    public BarState State { get; private set; } = BarState.Hidden;
    public double WindowLeft { get; private set; }
    public event Action? Moved;
    /// <summary>Seconds between drawn frames, collected only while measuring.</summary>
    public List<double>? FrameTimes;
    /// <summary>Stills and films call Step themselves.</summary>
    public bool Manual;

    double screen;
    readonly System.Windows.Shapes.Path fill = new(), hair = new() { StrokeThickness = 1, IsHitTestVisible = false };
    readonly Grid content = new();
    readonly Spring w = new(64), h = new(0), r = new(4), s = new(3), cx = new(CanvasWidth / 2), lift = new(0);
    readonly Border ghost = new() { Width = 56, Height = 56, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };

    readonly Canvas tucked = new() { Width = 64, Height = 5 }, rest = new() { Width = 104, Height = 28 };
    readonly Rectangle tuckedLine = new() { Width = 26, Height = 2, RadiusX = 1, RadiusY = 1 };
    readonly Ellipse restDot = new() { Width = 7, Height = 7, StrokeThickness = 1.2 };
    readonly Icon restPhone = Ui.Icon("Smartphone", 14);
    readonly TextBlock restBattery = Ui.Text("", 12.5, FontWeights.SemiBold);
    readonly Icon restZap = Ui.Icon("Zap", 11);
    readonly StackPanel restRow = new() { Orientation = Orientation.Horizontal };
    readonly OpenView open;
    readonly DropView drop = new();
    readonly LiveView live;
    readonly PairView pair;
    readonly SettingsView settings;
    readonly Dictionary<FrameworkElement, double> alpha = [];
    FrameworkElement? shown;
    double shownFor;

    bool wantOpen, wantSettings, dragOver, dragOut, modal, hooked, leaving;
    double leaveT;
    Front front = Front.Normal;
    ContextMenu? menu;

    readonly Dictionary<string, ItemState> seen = [];
    /// <summary>BarItem.Thing of what Live shows, and of what is told as soon as nothing of it moves.</summary>
    readonly HashSet<string> crossing = [], due = [];
    /// <summary>Failed since the bar was last open.</summary>
    readonly HashSet<string> missed = [];
    IReadOnlyList<BarItem> crossed = [];
    bool running, again;
    DateTime holdUntil, noteUntil;
    public Note? Note { get; private set; }
    double noteFor;
    /// <summary>The one-time code on the bar, or waiting for it: until codeUntil.</summary>
    PhoneCode? code;
    DateTime codeUntil;
    bool codeShown, codeCopied, codeFailed, excluded, refused;
    int arrivals;
    /// <summary>"Open Trey" was asked for, with true on its set-up page.</summary>
    public event Action<bool>? OpenAsked;
    /// <summary>Keeps the bar out of screenshots and shared screens. False when Windows does not do it.</summary>
    public Func<bool, bool>? Hide;
    /// <summary>What was copied on the phone, so the window can say it too.</summary>
    public event Action<string, string?, bool, double>? Heard;
    bool windowInFront;
    public bool WindowInFront
    {
        set
        {
            if (windowInFront == value) return;
            windowInFront = value;
            Update();
        }
    }
    readonly Throttle items;

    readonly DispatcherTimer openTimer = new();
    readonly DispatcherTimer closeTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly DispatcherTimer holdTimer = new();
    readonly DispatcherTimer dragGone = new() { Interval = TimeSpan.FromMilliseconds(80) };
    readonly DispatcherTimer minute = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly DispatcherTimer menuWatch = new() { Interval = TimeSpan.FromMilliseconds(30) };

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
        fill.Fill = SystemParameters.HighContrast ? Brushes.Black : Ui.Brush("GlassSurface");
        hair.Stroke = SystemParameters.HighContrast ? Brushes.White : Ui.Brush("GlassEdge");

        open = new OpenView(this);
        live = new LiveView(this);
        pair = new PairView(this);
        settings = new SettingsView(this);
        items = new Throttle(() =>
        {
            if (State == BarState.Open) open.ShowItems();
            Update();
        });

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
        restZap.Brush = Ui.Brush("Live");
        restZap.Margin = new Thickness(4, 0, 0, 0);
        restZap.VerticalAlignment = VerticalAlignment.Center;
        restRow.Children.Add(restZap);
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
            if (item.State == ItemState.Moving) crossing.Add(item.Thing);
        }

        openTimer.Tick += (_, _) => { openTimer.Stop(); SetOpen(true); };
        closeTimer.Tick += (_, _) => CloseIfGone();
        holdTimer.Tick += (_, _) => { holdTimer.Stop(); Update(); };
        dragGone.Tick += (_, _) => { dragGone.Stop(); dragOver = false; Update(); };
        minute.Tick += (_, _) => open.ShowItems();
        menuWatch.Tick += (_, _) => WatchMenu();

        trey.PhoneChanged += () => { PhoneSays(); open.ShowPhone(); settings.Show(); ShowItems(); };
        trey.ShotsChanged += () => { open.ShowShots(); Update(); };
        trey.ItemChanged += OnItem;
        trey.ItemRemoved += id => { seen.Remove(id); missed.Remove(id); ShowItems(); };
        trey.FoundChanged += Update;
        trey.PairingChanged += () => { again &= trey.Pairing.Step != PairStep.Done; Update(); };
        trey.SettingsChanged += () => { settings.Show(); open.ShowPhone(); Update(); };
        trey.ClipboardArrived += (text, secret) => Copy(text, secret, 2);
        trey.PictureArrived += picture => Arrived(picture, picture.Screenshot || picture.Capture ? 5 : 2);
        trey.CodeArrived += OnCode;
        trey.LinkArrived += link => LinkCame(link);
        if (trey is TreyHub hub) hub.DevicesChanged += ShowWaitingLink;
        trey.ClipsChanged += open.ShowClips;

        MouseEnter += (_, _) => Pointer(true);
        MouseLeave += (_, _) => Pointer(false);
        MouseLeftButtonDown += Pressed;
        MouseMove += Dragged;
        MouseLeftButtonUp += Released;
        LostMouseCapture += (_, e) => { if (e.OriginalSource == this) LetGo(); };
        AllowDrop = true;
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += (_, _) => dragGone.Start();
        Drop += OnDrop;
        var own = new ContextMenu();
        own.Items.Add(Ui.Item(Words.OpenApp, () => AskOpen()));
        var ring = Ui.Item(Words.RingPhone, () => trey.Ring(!trey.Phone.Rings));
        own.Items.Add(ring);
        var photo = Ui.Item(Words.TakePhoto, () => Capture(false));
        var scan = Ui.Item(Words.ScanDocument, () => Capture(true));
        var quiet15 = Ui.Item(Words.Quiet15, () => trey.SetPhoneQuiet(900_000));
        var quiet60 = Ui.Item(Words.Quiet60, () => trey.SetPhoneQuiet(3_600_000));
        var endQuiet = Ui.Item(Words.EndQuiet, () => trey.SetPhoneQuiet(0));
        foreach (var item in new[] { photo, scan, quiet15, quiet60, endQuiet }) own.Items.Add(item);
        own.Items.Add(Ui.Item(Words.Settings, () => ShowSettings(true)));
        own.Items.Add(Ui.Item(Words.Quit, Application.Current.Shutdown));
        Menu(this, own);
        ContextMenuOpening += (_, _) =>
        {
            ring.Header = trey.Phone.Rings ? Words.StopRinging : Words.RingPhone;
            static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
            var phone = trey.Phone;
            bool on = phone.State == LinkState.Connected, quiets = on && phone.Supports("phone-quiet");
            ring.Visibility = If(phone.CanRing);
            photo.Visibility = scan.Visibility = If(on && phone.Supports("capture-clipboard"));
            quiet15.Visibility = quiet60.Visibility = If(quiets && !phone.IsQuiet);
            endQuiet.Visibility = If(quiets && phone.IsQuiet);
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
        open.ShowShots();
        Update();
    }

    // ---- the one place that decides ----

    BarState Decide()
    {
        if (dragOver || leaving && State == BarState.Drop) return BarState.Drop;
        if (front == Front.FullScreen) return BarState.Hidden;
        if (Trey.Pairing.Step == PairStep.Compare && (wantOpen || !windowInFront)) return BarState.Compare;
        if (wantOpen)
            return wantSettings ? BarState.Settings
                : again || Trey.Phone is { State: LinkState.Unpaired } or { Trouble: "unpaired" } ? BarState.Find : BarState.Open;
        if (LiveNow()) return BarState.Live;
        return front == Front.Maximized ? BarState.Tucked : BarState.Rest;
    }

    bool LiveNow()
    {
        crossed = [.. Trey.Items.Where(i => crossing.Contains(i.Thing))];
        running = Words.Runs(crossed, Trey.Phone.State);
        // The pointer resting on a finished one keeps it, so it can be dragged away.
        bool held = DateTime.UtcNow < holdUntil || IsMouseOver && State == BarState.Live || dragOut && State == BarState.Live;
        if (!running && !held && Note is null) crossing.Clear();
        return code is not null || Calling is not null || Note is not null || Trey.Phone.Rings || crossed.Count > 0 && (running || held);
    }

    public void Update()
    {
        var p = Trey.Phone;
        if (code is not null && DateTime.UtcNow >= codeUntil)
        {
            code = null;
            // What waited behind it has not been seen yet.
            if (Note is not null) noteUntil = DateTime.UtcNow.AddSeconds(noteFor);
        }
        // A note stays behind a code, and under the pointer when something can be dragged out of it.
        if (Note is not null && DateTime.UtcNow >= noteUntil && !(State == BarState.Live && (code is not null || Note.Path is not null && (IsMouseOver || dragOut))))
        {
            Note = null;
            open.ShowPhone();
            // Links of several phones may have waited, and only one is shown at a time.
            if (alerts.Values.Any(a => a.WaitingLink is not null)) Dispatcher.BeginInvoke(ShowWaitingLink);
        }
        Settle();
        // Stays until the bar closes: what was found comes and goes. The cable also shows a phone that is known.
        again = wantOpen && p.State == LinkState.Searching && (again || Trey.Found.Any(f => f.Id != "cable"));
        var state = Decide();
        bool changed = state != State;
        if (changed)
        {
            if (state is BarState.Open)
            {
                if (State is not BarState.Settings) { open.Rewind(); Trey.Nudge(); }
                open.ShowItems();
            }
            if (state != BarState.Find) pair.Typing(false);
            static bool Closed(BarState s) => s is BarState.Hidden or BarState.Tucked or BarState.Rest or BarState.Live;
            if (Closed(state)) GiveKeysBack();
            else if (Closed(State)) pair.Opened();
            if (state == BarState.Compare) Tell($"{Words.CompareTitle} {Words.Code(Trey.Pairing.Code ?? "")}");
            minute.IsEnabled = state == BarState.Open;
            State = state;
        }
        if (state == BarState.Live && code is not null && !codeShown)
        {
            // Its time runs from when it can be seen. A pointer already resting there opens nothing.
            codeShown = true;
            codeUntil = DateTime.UtcNow.AddSeconds(40);
            openTimer.Stop();
            Tell($"{Words.Code(code.Code)}, {code.From}, {code.App}");
        }
        bool wantFind = state == BarState.Find || state == BarState.Open && p.State == LinkState.Searching;
        Shows.Find(this, wantFind);

        if (state is BarState.Open or BarState.Find) missed.Clear();
        bool on = p.State == LinkState.Connected, fail = missed.Count > 0;
        tuckedLine.Fill = Ui.Brush(fail ? "Fail" : on ? "Live" : "Ink3");
        restDot.Fill = fail || on ? tuckedLine.Fill : null;
        restDot.Stroke = fail || on ? null : Ui.Brush("Ink3");
        restPhone.Brush = Ui.Brush(on ? "Ink" : "Ink3");
        restBattery.Text = on && p.Battery is int b ? $"{b}%" : "";
        restBattery.Foreground = Ui.Brush(!p.Charging && p.Battery <= Low ? "Fail" : "Ink");
        restZap.Visibility = on && p.Charging ? Visibility.Visible : Visibility.Collapsed;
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
        if (state == BarState.Live)
        {
            var said = Calling ?? Note;
            // Before it is drawn: digits that Windows would show to others are not even written.
            bool secret = code is null ? said?.Hidden == true : !codeCopied;
            live.Masked = secret && !Protect(true);
            if (code is null) live.Show(crossed, running, said, p.Rings);
            else if (codeCopied) live.Show(crossed, false, new Note(Words.Copied, Words.PasteIt, false), false);
            else live.ShowCode(code, codeFailed);
        }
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
            BarState.Open => (652, open.Height, 36, 14),
            BarState.Find or BarState.Compare => (420, pair.Height, 28, 12),
            BarState.Settings => (652, settings.Height, 36, 14),
            _ => (64, 0, 4, 3),
        };
        // Opening eases into place with very little bounce, closing has none.
        bool growing = width * height > w.Target * h.Target;
        if (width != w.Target || height != h.Target)
            foreach (var spring in new[] { w, h, r, s, cx }) spring.Tune(growing ? 0.38 : 0.34, growing ? 0.94 : 1.0);
        w.Target = width;
        h.Target = height;
        r.Target = radius;
        s.Target = shoulder;
        Place(width, shoulder);

        if (Host is { } window) AutomationProperties.SetName(window, Words.BarName(state, p, fail));
        var now = DateTime.UtcNow;
        var until = new[] { holdUntil, noteUntil, code is null ? default : codeUntil, due.Count > 0 ? now.AddSeconds(1) : default }.Where(t => t > now).DefaultIfEmpty().Min();
        holdTimer.Stop();
        if (until != default)
        {
            holdTimer.Interval = until - now + TimeSpan.FromMilliseconds(15);
            holdTimer.Start();
        }
        Animate();
    }

    double Center(double half) => Math.Clamp((moving ?? Trey.Settings.BarPosition) * screen, half, Math.Max(half, screen - half));

    /// <summary>Left and right edge of the resting bar, in pixels.</summary>
    public (int, int) RestPlace
    {
        get
        {
            const double half = 104 / 2 + 7;
            return ((int)((Center(half) - half) * Ui.Scale), (int)Math.Ceiling((Center(half) + half) * Ui.Scale));
        }
    }

    void Place(double width, double shoulder)
    {
        double left = Snapped(Math.Clamp((moving ?? Trey.Settings.BarPosition) * screen - CanvasWidth / 2, 0, Math.Max(0, screen - CanvasWidth)));
        cx.Target = Center(width / 2 + shoulder) - left;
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

    (double, double, double, double, double) drawn;

    void Draw(double dt)
    {
        // A new clip draws the whole bar again, so only when the shape moved.
        var shape = (cx.Value, w.Value, h.Value, r.Value, s.Value);
        if (shape != drawn)
        {
            drawn = shape;
            fill.Data = content.Clip = Notch.Build(cx.Value, w.Value, h.Value, r.Value, s.Value, true);
            hair.Data = Notch.Build(cx.Value, w.Value, h.Value, r.Value, s.Value, false, 0.4);
        }
        // Before the first frame that has it, and until the last one that has it has faded.
        Protect(live.Hidden && (shown == live || alpha[live] > 0) || open.Hidden && (shown == open || alpha[open] > 0));
        shownFor += dt;
        live.Lift = lift.Value;
        foreach (var view in alpha.Keys.ToList())
        {
            double a = alpha[view];
            // In: 140 ms after a 50 ms wait, rising 6. Out: 140 ms.
            a = view == shown ? (shownFor > 0.05 ? Math.Min(1, a + dt / 0.14) : a) : Math.Max(0, a - dt / 0.14);
            alpha[view] = a;
            double eased = a * a * (3 - 2 * a);
            view.Opacity = eased;
            view.IsHitTestVisible = view == shown;
            if (a == 0 && view != shown) view.Visibility = Visibility.Collapsed;
            var move = (TranslateTransform)view.RenderTransform;
            move.X = Snapped(cx.Value - view.Width / 2);
            // Keep an outgoing view where it was if closing interrupts its entrance.
            if (Reduced) move.Y = 0;
            else if (view == shown) move.Y = 6 * (1 - eased);
        }
    }

    /// <summary>False when what is on the bar can be seen on a shared screen although it should not.</summary>
    public bool Protect(bool on)
    {
        if (on != excluded)
        {
            excluded = on;
            refused = on && Hide?.Invoke(on) == false;
            if (!on) Hide?.Invoke(on);
        }
        return !refused;
    }

    // ---- leaving through the edge ----

    public void Send(Incoming what) => Shows.Deliver(this, what, icon => Fly(null, icon));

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
        bool known = seen.TryGetValue(item.Id, out var before), same = known && before == item.State;
        if (!known) PinDropped(item);
        seen[item.Id] = item.State;
        if (item.State == ItemState.Moving) crossing.Add(item.Thing);
        if (!same)
        {
            due.Add(item.Thing);
            if (item.State == ItemState.Failed) missed.Add(item.Id); else missed.Remove(item.Id);
        }
        ShowItems();
    }

    /// <summary>A thing nothing of which moves any more is told once, and the closed bar shows it for a while.</summary>
    void Settle()
    {
        var link = Trey.Phone.State;
        foreach (var thing in due.ToList())
        {
            if (Words.Runs(Trey.Items.Where(i => i.Thing == thing), link)) continue;
            due.Remove(thing);
            var set = Trey.Items.Where(i => i.Thing == thing).ToList();
            if (set.Count == 0) continue;
            bool came = set[0].Direction == Direction.FromPhone;
            // Text from the phone is on the clipboard, which was said already.
            if (!came || set[0].Text is null) Tell($"{Words.Title(set)}, {Words.Ended(set, link)}");
            if (wantOpen) continue;
            crossing.Add(thing);
            var until = DateTime.UtcNow.AddSeconds(came || set.Any(i => i.State != ItemState.Done) ? 5 : 2);
            if (until > holdUntil) holdUntil = until;
            landed |= came && set.Any(i => i.State == ItemState.Done);
        }
        // Things sent together come down once, when all of them are here.
        if (!landed || Trey.Items.Any(i => i.Direction == Direction.FromPhone && Words.Unfinished(i))) return;
        landed = false;
        if (Reduced) return;
        lift.Tune(0.34, 0.86);
        lift.Value = -56;
    }

    /// <summary>In the header while the bar is open, else as a small live bar.</summary>
    public void Say(string title, string? sub = null, bool fail = false, double seconds = 3) => Say(new Note(title, sub, fail), seconds);

    void Say(Note note, double seconds)
    {
        Note = note;
        noteFor = seconds;
        noteUntil = DateTime.UtcNow.AddSeconds(seconds);
        Tell(Note.Aloud);
        open.ShowPhone();
        Update();
    }

    /// <summary>What came while the laptop was locked, or a link waiting for unlock or quiet to end.</summary>
    Action? late;

    static bool IsLocked => Os.Wake?.Locked == true;

    /// <summary>The phone is quiet: what comes by itself is still ready to paste, but nothing pops up for it.</summary>
    bool Quiet => Trey.Phone.IsQuiet;

    string SelectedDevice => (Trey as TreyHub)?.ActiveDeviceId ?? "default";

    /// <summary>A phone that need not be the selected one. Null when it was forgotten.</summary>
    PhoneInfo? PhoneOf(string id) => Trey is TreyHub hub ? hub.Devices.FirstOrDefault(d => d.Id == id)?.Phone : Trey.Phone;

    /// <summary>What was copied on the phone. A locked laptop has no clipboard, so there it waits for the owner.</summary>
    async void Copy(string text, bool secret, double seconds)
    {
        int mine = ++arrivals;
        await Os.Settled;
        if (mine != arrivals) return;
        late = IsLocked ? () => Copy(text, secret, 5) : null;
        if (late is not null) return;
        var (title, sub, fail) = Os.SetText(text, secret, fromPhone: true)
            ? (Words.CopiedFromPhone, secret ? Words.Private : Words.Line(text), false)
            : (Words.CouldNotCopy, Words.ClipboardBusy, true);
        if (fail || !Quiet) Show(new Note(title, sub, fail) { Hidden = true }, fail ? 3 : seconds);
    }

    /// <summary>A picture copied or taken there, or a screenshot. It leaves alone what the owner copied here since, or just before when it was not copied on purpose.</summary>
    async void Arrived(PhonePicture picture, double seconds)
    {
        int mine = ++arrivals;
        await Os.Settled;
        if (mine != arrivals) return;
        late = IsLocked ? () => Arrived(picture, 5) : null;
        if (late is not null) return;
        int guarded = picture.Capture ? 30_000 : picture.Screenshot ? 120_000 : 0;
        if (Os.OwnerCopied > picture.Offered || Environment.TickCount64 - Os.OwnerCopied < guarded) Ask(picture);
        else if (picture.IsPdf) Put(picture, Words.Scan, Words.ReadyAsFile, seconds, true);
        else if (picture.Capture) Put(picture, Words.Photo, Words.ReadyToPaste, seconds, true);
        else if (picture.Screenshot) Put(picture, Words.Screenshot, Words.ReadyToPaste, seconds, true);
        else Put(picture, Words.CopiedFromPhone, null, seconds, true);
    }

    static Note Pictured(PhonePicture picture, string title, string? sub) =>
        new(title, sub, false) { Thumb = picture.Thumb, Path = picture.Path, Icon = picture.IsPdf ? "ScanLine" : "Image", Hidden = true };

    void Ask(PhonePicture picture)
    {
        // A photo was asked for from here, so it is no interruption.
        if (Quiet && !picture.Capture) return;
        var title = picture.IsPdf ? Words.ScanFromPhone : picture.Capture ? Words.PhotoFromPhone : picture.Screenshot ? Words.ScreenshotFromPhone : Words.PictureFromPhone;
        Show(Pictured(picture, title, null) with { Act = () => Put(picture, Words.Copied, Words.PasteIt, 2, false) }, 8);
    }

    async void Put(PhonePicture picture, string title, string? sub, double seconds, bool byItself)
    {
        int mine = ++arrivals;
        var done = await Os.SetFiles([picture.Path], byItself);
        // Newer things from the phone speak for themselves.
        if (mine != arrivals) return;
        if (done is false) Show(new Note(Words.CouldNotCopy, Words.ClipboardBusy, true), 3);
        // Something else was copied meanwhile and stays.
        else if (done is null) Ask(picture);
        else if (!byItself || picture.Capture || !Quiet) Show(Pictured(picture, title, sub), seconds);
    }

    // ---- what else the phone says ----

    /// <summary>Whoever calls the phone right now.</summary>
    public Note? Calling => Trey.Phone is { IsQuiet: false, Call: { } call } ? new Note(Words.IncomingCall, Words.Caller(call), false) { Icon = "PhoneIncoming", Hidden = true } : null;

    const int Low = 15;
    sealed class PhoneAlerts { public PhoneCall? Called; public int? Power; public bool LowTold, FullTold, WasQuiet; public PhoneLink? WaitingLink; }
    readonly Dictionary<string, PhoneAlerts> alerts = [];
    string? alertDevice;

    void PhoneSays()
    {
        var p = Trey.Phone;
        var id = SelectedDevice;
        bool switched = id != alertDevice;
        alertDevice = id;
        if (p.State == LinkState.Unpaired) { alerts.Remove(id); return; }
        if (!alerts.TryGetValue(id, out var state)) alerts[id] = state = new PhoneAlerts();
        if (!switched && state.WasQuiet && !p.IsQuiet) ShowWaitingLink();
        state.WasQuiet = p.IsQuiet;
        if (p.Call != state.Called)
        {
            state.Called = p.Call;
            if (!switched && Calling is { } calling) Tell(calling.Aloud);
        }
        if (p.State != LinkState.Connected || p.Battery is not int now || IsLocked) return;
        bool low = now <= Low && !p.Charging, full = now >= 100 && p.Charging;
        // Only what happens while it is connected: how it was found is on the bar anyway.
        bool tell = !switched && state.Power is not null && Trey.Settings.BatteryAlerts && !p.IsQuiet;
        bool tellLow = tell && low && !state.LowTold, tellFull = tell && full && !state.FullTold;
        state.Power = now;
        // It wavers by a percent or two.
        state.LowTold = low || state.LowTold && now <= Low + 5;
        state.FullTold = full || state.FullTold && now >= 95;
        if (tellLow) Show(new Note(Words.BatteryLow(now), Words.ChargeIt, false) { Icon = "BatteryLow" }, 5);
        else if (tellFull) Show(new Note(Words.BatteryFull, Words.Unplug, false) { Icon = "Zap" }, 5);
    }

    /// <summary>The phone that sent it decides, whichever is selected.</summary>
    void LinkCame(PhoneLink link, bool ask = false)
    {
        var (id, url) = (link.DeviceId ?? SelectedDevice, link.Url);
        var settings = Trey is TreyHub hub ? hub.SettingsOf(id) : Trey.Settings;
        bool opens = settings?.AutoOpenLinks == true && !ask;
        // Nor does it take the place of a note whose button was not pressed yet.
        if (IsLocked || PhoneOf(id)?.IsQuiet == true || !opens && Note?.Act is not null)
        {
            if (!alerts.TryGetValue(id, out var state)) alerts[id] = state = new PhoneAlerts();
            state.WaitingLink = link;
            return;
        }
        if (opens) Os.OpenWebUrl(url);
        else Show(new Note(Several && link.Device is string from ? Words.LinkFrom(from) : Words.LinkFromPhone, Words.Site(url), false) { Icon = "Link", Hidden = true, Label = Words.Open, Act = () => { Os.OpenWebUrl(url); Dismiss(); } }, 8);
    }

    void ShowWaitingLink()
    {
        foreach (var (id, state) in alerts.ToList())
        {
            // Another phone may get this place later.
            if (PhoneOf(id) is not { State: not LinkState.Unpaired } phone) alerts.Remove(id);
            // A note with a button is waiting for its answer: the link comes after it.
            else if (state.WaitingLink is { } link && !phone.IsQuiet && !IsLocked && Note?.Act is null)
            {
                state.WaitingLink = null;
                LinkCame(link, ask: true);
            }
        }
    }

    bool Several => Trey is TreyHub { Several: true };

    void Dismiss()
    {
        noteUntil = default;
        Update();
    }

    public void Capture(bool scan)
    {
        if (Trey.RequestPhoneCapture(scan)) Say(new Note(Words.WaitingCamera, null, false) { Icon = scan ? "ScanLine" : "Camera" }, 6);
        else Say(Words.NoCamera, null, true);
    }

    // ---- shortcuts ----

    public void Shortcut(Hotkey key)
    {
        if (key == Hotkey.Send) SendSelected();
        else if (key == Hotkey.Photo) CopyLastPhoto();
        else if (wantOpen) SetOpen(false);
        else if (State != BarState.Hidden)
        {
            SetOpen(true);
            TakeKeys();
            UpdateLayout();
            MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
    }

    async void SendSelected()
    {
        var (files, inExplorer) = await ExplorerSelection.Read();
        if (files.Count > 0) Send(new Incoming(files, null));
        else if (inExplorer) Say(Words.NothingSelected, null, true);
        else Shows.Paste(this);
    }

    async void CopyLastPhoto()
    {
        if (Trey.Phone.State != LinkState.Connected || Trey.Shots.Count == 0)
        {
            Say(new Note(Trey.Phone.State == LinkState.Connected ? Words.NoPhotos : Words.Looking, null, false) { Icon = "Smartphone" }, 3);
            return;
        }
        var shot = Trey.Shots[0];
        int mine = ++arrivals;
        Say(new Note(Words.GettingPhoto, null, false) { Icon = "Image" }, 60);
        var getting = Note;
        bool? done = false;
        string path = "", why = Words.ClipboardBusy;
        try
        {
            await Trey.FetchAsync(shot);
            path = await Trey.KeepAsync(shot);
            if (mine == arrivals) done = await Os.SetFiles([path]);
        }
        catch (Exception e)
        {
            App.Log(e);
            why = Words.Why((e as IOException)?.Message, Direction.FromPhone);
        }
        if (mine == arrivals && done is false) Say(Words.CouldNotCopy, why, true);
        else if (mine == arrivals && done is true) Show(new Note(Words.Copied, Words.PasteIt, false) { Thumb = shot.Thumb, Path = path, Hidden = true }, 3);
        // Something newer is on the clipboard and was said.
        else if (Note == getting) Dismiss();
    }

    /// <summary>Said here, and in the window.</summary>
    void Show(Note note, double seconds)
    {
        Say(note, seconds);
        Heard?.Invoke(note.Title, note.Sub, note.Fail, seconds);
    }

    // ---- codes ----

    void OnCode(PhoneCode arrived)
    {
        if (IsLocked || PhoneOf(arrived.DeviceId ?? SelectedDevice)?.IsQuiet == true) return;
        // The phone goes first, so that a long line does not cut it off.
        code = Several && arrived.Device is string device ? arrived with { From = arrived.From.Length > 0 ? $"{device}, {arrived.From}" : device } : arrived;
        codeShown = codeCopied = codeFailed = false;
        // It waits this long for a full-screen app to end or the bar to close.
        codeUntil = DateTime.UtcNow.AddMinutes(2);
        Update();
    }

    /// <summary>The plain digits, as a secret: Windows' clipboard history does not get them.</summary>
    public void CopyCode()
    {
        if (code is null || codeCopied) return;
        codeFailed = !Os.SetText(code.Code, true);
        if (!codeFailed)
        {
            codeCopied = true;
            codeUntil = DateTime.UtcNow.AddSeconds(2);
            Tell($"{Words.Copied}, {Words.PasteIt}");
        }
        else Tell($"{Words.CouldNotCopy}, {Words.ClipboardBusy}");
        Update();
    }

    public void Locked(bool locked)
    {
        Trey.Locked(locked);
        if (locked)
        {
            code = null;
            Update();
            return;
        }
        var waited = late;
        late = null;
        waited?.Invoke();
        ShowWaitingLink();
    }

    void Tell(string text) => Ui.Tell(Host, text);

    bool landed;

    void ShowItems() => items.Ask();

    // ---- pointer ----

    bool Held => menu is not null || dragOut || modal;
    Point restAt;

    public void Pointer(bool over)
    {
        openTimer.Stop();
        closeTimer.Stop();
        if (over)
        {
            // A finished transfer must stay as it is under the pointer, or it could not be dragged out.
            bool finished = State == BarState.Live && !running;
            if (!wantOpen && !finished && down is null && !(State == BarState.Live && code is not null)) Rests(Mouse.GetPosition(this));
        }
        else closeTimer.Start();
    }

    /// <summary>Opens unless the pointer goes on. Over a window's tabs it has to rest longer: it is mostly on its way to them.</summary>
    void Rests(Point at)
    {
        restAt = at;
        openTimer.Stop();
        openTimer.Interval = TimeSpan.FromMilliseconds(90);
        openTimer.Start();
    }

    void CloseIfGone()
    {
        if (Held) return;
        closeTimer.Stop();
        if (IsMouseOver || Active) return;
        if (State == BarState.Live)
        {
            holdUntil = DateTime.UtcNow.AddSeconds(0.4);
            if (Note?.Path is not null && noteUntil < holdUntil) noteUntil = holdUntil;
        }
        SetOpen(false);
    }

    int menuAway;

    /// <summary>The bar never takes the focus, so its menus do not see clicks in other apps.</summary>
    void WatchMenu()
    {
        if (menu is null) return;
        bool clicked = ((GetAsyncKeyState(1) | GetAsyncKeyState(2)) & 0x8000) != 0;
        // While a menu is open it has the mouse, so WPF says that the pointer is over it wherever it is.
        GetCursorPos(out var p);
        Point at = new(p.X, p.Y), inMenu = menu.PointFromScreen(at);
        if (new Rect(menu.RenderSize).Contains(inMenu) || fill.Data.FillContains(PointFromScreen(at))) menuAway = 0;
        else if (clicked || ++menuAway > 50) menu.IsOpen = false;
    }

    public void SetOpen(bool on)
    {
        wantOpen = on;
        if (!on) wantSettings = false;
        Update();
    }

    /// <summary>The window takes over from the bar.</summary>
    public void AskOpen(bool setup = false)
    {
        SetOpen(false);
        OpenAsked?.Invoke(setup);
    }

    public void ShowSetup(bool on) => AskOpen(on);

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
        if (value != Front.Normal && !IsMouseOver && !Active) wantOpen = wantSettings = false;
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
        bool had = Active;
        modal = true;
        RememberKeys();
        try { dialog(); }
        finally
        {
            modal = false;
            if (!had) GiveKeysBack();
            if (!IsMouseOver) closeTimer.Start();
        }
    }

    public void DuringDrag(Action drag)
    {
        dragOut = true;
        try { drag(); }
        finally
        {
            dragOut = false;
            Update();
            if (!IsMouseOver) closeTimer.Start();
        }
    }

    // ---- keyboard ----

    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(nint window, out int process);

    nint keys;

    Window? Host => Window.GetWindow(this);
    bool Active => Host?.IsActive == true;

    /// <summary>The bar has the keyboard only when it was asked for, and whoever had it goes on typing afterwards.</summary>
    public void TakeKeys()
    {
        RememberKeys();
        Host?.Activate();
    }

    void RememberKeys()
    {
        var window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out int process);
        if (process != Environment.ProcessId || window == FrontWatcher.AppWindow) keys = window;
    }

    public void GiveKeysBack()
    {
        if (keys != 0 && Active && IsWindow(keys)) SetForegroundWindow(keys);
        keys = 0;
    }

    /// <summary>The owner went on in another window.</summary>
    public void KeysGone()
    {
        // A dialog of ours gives them back when it closes.
        if (!modal) keys = 0;
        if (wantOpen && !IsMouseOver) closeTimer.Start();
    }

    // ---- click and sideways move ----

    /// <summary>Small and left alone, so it may go to another screen.</summary>
    public bool Idle => State is BarState.Rest or BarState.Tucked && !Held && !dragOver && !leaving && down is null;

    double? down, moving;
    double downCenter;

    // WPF's own mouse position is relative to the window, which moves during the drag.
    struct Pixel { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Pixel point);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    static double ScreenX() { GetCursorPos(out var p); return p.X / Ui.Scale; }

    void Pressed(object sender, MouseButtonEventArgs e)
    {
        // What just crossed is dragged out of the live bar. The open bar is moved by its header.
        if (State == BarState.Live || State is not (BarState.Tucked or BarState.Rest) && e.GetPosition(this).Y > 48) return;
        down = ScreenX();
        downCenter = cx.Value + WindowLeft;
        openTimer.Stop();
        CaptureMouse();
    }

    void Dragged(object sender, MouseEventArgs e)
    {
        if (openTimer.IsEnabled && e.GetPosition(this) is var at && (at - restAt).Length > 4) Rests(at);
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
        bool moved = moving is not null;
        LetGo();
        // A click anywhere on a code copies it.
        if (State == BarState.Live && code is not null && !codeCopied) CopyCode();
        else if (!moved && !wantOpen) { openTimer.Stop(); SetOpen(true); }
    }

    /// <summary>The press is over. Its release can also go to another window.</summary>
    void LetGo()
    {
        if (down is null) return;
        down = null;
        if (moving is double place)
        {
            Trey.Update(Trey.Settings with { BarPosition = place });
            moving = null;
        }
        ReleaseMouseCapture();
    }

    // ---- drop ----

    void OnDragOver(object sender, DragEventArgs e)
    {
        dragGone.Stop();
        if (!Shows.Offers(e, out var peek)) return;
        pinHere = State == BarState.Drop && drop.Aim(e.GetPosition(drop));
        ShowDrop(peek);
    }

    public void ShowDrop(DropPeek peek)
    {
        drop.Show(Words.DropInfo(peek, Trey.Phone.State, Shows.Recipient(Trey)));
        if (dragOver) return;
        drop.Aim(default);
        dragOver = true;
        Update();
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        dragGone.Stop();
        Shows.Drop(e, this, pinHere ? SendPinned : Send, () =>
        {
            dragOver = false;
            Update();
        });
    }

    /// <summary>The pointer is over the part that also keeps what is dropped.</summary>
    bool pinHere;
    IReadOnlyList<string> pinning = [];
    long pinUntil;

    void SendPinned(Incoming what)
    {
        pinning = what.Secret ? [] : what.Files.Count > 0 ? what.Files : [what.Text!.Trim()];
        pinUntil = Environment.TickCount64 + 10_000;
        Send(what);
    }

    /// <summary>The engine makes the items a little later, and of a folder one for every file in it.</summary>
    void PinDropped(BarItem item)
    {
        if (pinning.Count == 0 || item.Direction != Direction.ToPhone) return;
        if (Environment.TickCount64 > pinUntil) pinning = [];
        else if (!item.Pinned && pinning.Any(p => item.Text is string text ? text.Trim() == p
            : item.Path is string path && (path.Equals(p, StringComparison.OrdinalIgnoreCase) || path.StartsWith(p.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase))))
            Shows.Pin(this, item.Thing, true);
    }
}
