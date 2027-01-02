using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Trey.Shell;

namespace Trey.Views;

/// <summary>Everything inside the window: the bar on top, as wide as the window, and the page under it.</summary>
sealed class WindowView : UserControl, IShow
{
    const double Home = 154;

    public ITrey Trey { get; }
    public Note? Note { get; private set; }

    readonly PhotoGrid grid;
    readonly ChipRow chips;
    readonly PairView pair;
    readonly SettingsView settings;
    readonly SetupView setup;
    readonly Border bar = new() { Background = SystemParameters.HighContrast ? Brushes.Black : Ui.Brush("GlassSurface"), BorderBrush = SystemParameters.HighContrast ? Brushes.White : Ui.Brush("GlassEdge"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(28), Margin = new Thickness(10, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top, ClipToBounds = true, Height = Home };

    // What the bar holds: one of these four.
    readonly Grid home = new(), first = new(), setting = new(), setUp = new();
    readonly Mark logo = new() { Height = 36, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock name = Ui.Text("", 20, FontWeights.SemiBold), status = Ui.Text("", 12.5, FontWeights.Normal, "Ink2");
    readonly Button start, link, paste, add, folder, gear, gearFirst;
    readonly Decorator firstPair = new(), askPair = new();

    readonly Viewbox ask = new() { StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(0, Home, 0, 0) };
    readonly StackPanel message = new() { Margin = new Thickness(24, Home, 24, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock title = Ui.Text("", 17, FontWeights.SemiBold), sub = Ui.Text("", 13, FontWeights.Normal, "Ink2");
    readonly Button showThem;

    readonly Grid drop = new() { Background = new SolidColorBrush(Color.FromArgb(204, 0, 0, 0)), Visibility = Visibility.Collapsed };
    readonly TextBlock dropInfo = Ui.Text("", 13, FontWeights.Normal, "Ink2");

    readonly Throttle items;
    readonly DispatcherTimer minute = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly DispatcherTimer noted = new();
    readonly DispatcherTimer dragGone = new() { Interval = TimeSpan.FromMilliseconds(80) };
    bool wantSettings, wantSetup, again, closed, told;
    double barTo = Home;

    public WindowView(ITrey trey)
    {
        Trey = trey;
        FontFamily = Ui.Res<FontFamily>("Font");
        Foreground = Ui.Brush("Ink");
        UseLayoutRounding = true;
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        SetResourceReference(LayoutTransformProperty, "Zoom");

        grid = new PhotoGrid(this, Home + 20);
        grid.SelectionChanged += ShowStatus;
        chips = new ChipRow(this, 28, 20);
        pair = new PairView(this) { LayoutTransform = new ScaleTransform(1.2, 1.2), VerticalAlignment = VerticalAlignment.Top };
        // As high as with a phone found or a number to compare, so nothing above it moves then.
        firstPair.MinHeight = askPair.MinHeight = 1.2 * 186;
        settings = new SettingsView(this) { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        setup = new SetupView(this) { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        items = new Throttle(() =>
        {
            if (closed) return;
            chips.ShowItems();
            Update();
        });

        // Header: logo, phone, and what can be done.
        start = Labelled(null, Words.SetUp, Words.SetUpPhone, () => ShowSetup(true));
        start.Style = Ui.Res<Style>("Primary");
        start.Margin = new Thickness(0, 0, 12, 0);
        link = Labelled("Smartphone", Words.OpenOnPhone, Words.OpenOnPhone, () => Shows.OpenOnPhone(this));
        link.Margin = new Thickness(0, 0, 12, 0);
        paste = Labelled("ClipboardPaste", Words.ClipboardButton, Words.Paste, () => Shows.Paste(this));
        add = Labelled("Plus", Words.FilesButton, Words.Add, () => Shows.AddFiles(this, this));
        folder = Round("Folder", Words.Folder, () => Shows.OpenReceived(this));
        gear = Round("SlidersHorizontal", Words.Settings, () => ShowSettings(true));
        gearFirst = Round("SlidersHorizontal", Words.Settings, () => ShowSettings(true));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in new[] { start, link, paste, add, folder, gear }) buttons.Children.Add(b);
        gear.Margin = folder.Margin = new Thickness(12, 0, 0, 0);
        add.Margin = new Thickness(12, 0, 0, 0);
        name.FontFamily = Ui.Res<FontFamily>("Display");
        status.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        var who = new StackPanel { Margin = new Thickness(12, 0, 16, 2), VerticalAlignment = VerticalAlignment.Center };
        who.Children.Add(name);
        who.Children.Add(status);
        var header = new DockPanel { Height = 48, Margin = new Thickness(28, 16, 28, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(logo, Dock.Left);
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(logo);
        header.Children.Add(buttons);
        header.Children.Add(who);
        chips.VerticalAlignment = VerticalAlignment.Top;
        chips.Margin = new Thickness(0, 82, 0, 0);
        home.Children.Add(header);
        home.Children.Add(chips);

        // First start: the logo and the pairing panel, and only the settings button.
        var stack = new StackPanel();
        stack.Children.Add(new Mark { Height = 84, HorizontalAlignment = HorizontalAlignment.Center });
        stack.Children.Add(firstPair);
        var fit = new Viewbox { StretchDirection = StretchDirection.DownOnly, Child = stack, Margin = new Thickness(0, 12, 0, 12) };
        gearFirst.HorizontalAlignment = HorizontalAlignment.Right;
        gearFirst.VerticalAlignment = VerticalAlignment.Top;
        gearFirst.Margin = new Thickness(0, 16, 28, 0);
        first.Children.Add(fit);
        first.Children.Add(gearFirst);
        setting.Children.Add(settings);
        var holds = new Grid();
        setUp.Children.Add(setup);
        foreach (var page in new[] { home, first, setting, setUp })
        {
            page.Visibility = Visibility.Collapsed;
            page.Opacity = 0;
            holds.Children.Add(page);
        }
        bar.Child = holds;

        string apk = Path.Combine(Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))?.FullName ?? "", "Trey.apk");
        pair.Aside(Words.SetUpByCable, () => ShowSetup(true));
        if (Os.Demo || File.Exists(apk)) setup.Apk(apk);

        ask.Child = askPair;
        title.FontFamily = Ui.Res<FontFamily>("Display");
        title.HorizontalAlignment = HorizontalAlignment.Center;
        sub.TextWrapping = TextWrapping.Wrap;
        sub.TextAlignment = TextAlignment.Center;
        sub.MaxWidth = 340;
        sub.Margin = new Thickness(0, 6, 0, 0);
        showThem = new Button { Style = Ui.Res<Style>("Primary"), Content = Words.ShowThem, Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        Ui.Name(showThem, Words.ShowThem);
        showThem.Click += (_, _) => Trey.Update(Trey.Settings with { ShowShots = true });
        message.Children.Add(title);
        message.Children.Add(sub);
        message.Children.Add(showThem);

        BuildDrop();

        var root = new Grid { Background = SystemParameters.HighContrast ? Brushes.Black : Ui.Brush("Page") };
        root.Children.Add(grid);
        root.Children.Add(message);
        root.Children.Add(ask);
        root.Children.Add(bar);
        root.Children.Add(drop);
        Content = root;
        // The Tab key goes through the bar first, although it is drawn over the photos.
        KeyboardNavigation.SetTabNavigation(bar, KeyboardNavigationMode.Local);
        KeyboardNavigation.SetTabIndex(bar, 0);
        KeyboardNavigation.SetTabIndex(grid, 1);

        AllowDrop = true;
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += (_, _) => dragGone.Start();
        Drop += (_, e) =>
        {
            dragGone.Stop();
            Shows.Drop(e, this, Send, () => drop.Visibility = Visibility.Collapsed);
        };
        dragGone.Tick += (_, _) => { dragGone.Stop(); drop.Visibility = Visibility.Collapsed; };
        minute.Tick += (_, _) => chips.ShowItems();
        minute.Start();
        noted.Tick += (_, _) => { noted.Stop(); Note = null; Update(); };
        SizeChanged += (_, _) => Update(true);
        trey.Setup.Changed += SetupChanged;

        trey.PhoneChanged += PhoneChanged;
        trey.ShotsChanged += Changed;
        trey.ItemChanged += ItemChanged;
        trey.ItemRemoved += ItemRemoved;
        trey.FoundChanged += Changed;
        trey.PairingChanged += PairingChanged;
        trey.SettingsChanged += PhoneChanged;
        trey.ClipsChanged += Changed;

        pair.Opened();
        chips.ShowItems();
        Update(true);
    }

    /// <summary>Lets go of everything that would keep a closed window in memory.</summary>
    public void Close()
    {
        closed = true;
        Trey.PhoneChanged -= PhoneChanged;
        Trey.ShotsChanged -= Changed;
        Trey.ItemChanged -= ItemChanged;
        Trey.ItemRemoved -= ItemRemoved;
        Trey.FoundChanged -= Changed;
        Trey.PairingChanged -= PairingChanged;
        Trey.SettingsChanged -= PhoneChanged;
        Trey.ClipsChanged -= Changed;
        Trey.Setup.Changed -= SetupChanged;
        settings.Close();
        WantSetup(false);
        minute.Stop();
        noted.Stop();
        dragGone.Stop();
        Shows.Find(this, false);
    }

    void Changed() => Update();

    void SetupChanged()
    {
        if (!wantSetup) return;
        setup.Show();
        Update();
    }

    /// <summary>The cable is only looked at while its page is shown.</summary>
    void WantSetup(bool on)
    {
        if (on == wantSetup) return;
        wantSetup = on;
        Trey.Setup.Watch(on);
        if (on) setup.Show(); else setup.Close();
    }
    void ItemChanged(BarItem item) => items.Ask();
    void ItemRemoved(string id) => items.Ask();

    void PhoneChanged()
    {
        settings.Show();
        items.Ask();
        Update();
    }

    void PairingChanged()
    {
        again &= Trey.Pairing.Step != PairStep.Done;
        Update();
    }

    /// <summary>The one place that decides what the window shows.</summary>
    public void Update(bool instant = false)
    {
        var p = Trey.Phone;
        var link = p.State;
        again = link == LinkState.Searching && (again || Trey.Found.Any(f => f.Id != "cable"));
        bool unpaired = link == LinkState.Unpaired, compare = Trey.Pairing.Step == PairStep.Compare;
        bool asking = !unpaired && (again || p.Trouble == "unpaired" || compare);
        if (compare)
        {
            wantSettings = false;
            WantSetup(false);
        }
        if (compare && !told) Ui.Tell(Window.GetWindow(this), $"{Words.CompareTitle} {Words.Code(Trey.Pairing.Code ?? "")}");
        told = compare;
        Shows.Find(this, link != LinkState.Connected && Window.GetWindow(this)?.WindowState != WindowState.Minimized);

        logo.On = link == LinkState.Connected;
        name.Text = p.Name ?? "";
        start.Visibility = Words.NeedsSetUp(p) ? Visibility.Visible : Visibility.Collapsed;
        this.link.Visibility = Shows.Link(Trey) is not null ? Visibility.Visible : Visibility.Collapsed;
        paste.Visibility = link == LinkState.Connected ? Visibility.Visible : Visibility.Collapsed;
        add.Margin = new Thickness(link == LinkState.Connected ? 12 : 0, 0, 0, 0);

        var (host, other) = unpaired ? (firstPair, askPair) : (askPair, firstPair);
        if (host.Child != pair)
        {
            other.Child = null;
            host.Child = pair;
        }
        if (unpaired || asking) pair.Show(compare);
        if (!unpaired && !asking || wantSettings || wantSetup) pair.Typing(false);
        ask.Visibility = asking && !wantSetup ? Visibility.Visible : Visibility.Collapsed;

        bool has = !unpaired && !asking && link == LinkState.Connected && Trey.Settings.ShowShots && p.HasShots && Trey.Shots.Count > 0;
        grid.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        // The link comes back by itself: what was selected is selected still.
        grid.Show(has ? Trey.Shots : [], lost: link == LinkState.Searching);
        ShowStatus();
        message.Visibility = has || unpaired || asking ? Visibility.Collapsed : Visibility.Visible;
        bool off = link == LinkState.Connected && !Trey.Settings.ShowShots;
        (title.Text, sub.Text) =
            link != LinkState.Connected ? (Words.AwayTitle, Words.AwaySub) :
            off ? (Words.ShotsSwitchedOff, "") :
            !p.HasShots ? (Words.DeniedTitle, Words.DeniedSub) : (Words.NoPhotos, Words.NoPhotosSub);
        sub.Visibility = sub.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        showThem.Visibility = off ? Visibility.Visible : Visibility.Collapsed;

        var shown = wantSetup ? setUp : wantSettings ? setting : unpaired ? first : home;
        foreach (var page in new[] { home, first, setting, setUp }) Fade(page, page == shown);
        setup.Measure(new Size(setup.Width, double.PositiveInfinity));
        double room = (ActualHeight > 0 ? ActualHeight : Height) - 36;
        double high = wantSetup ? Math.Min(setup.DesiredSize.Height + 14, Math.Max(260, room))
            : wantSettings ? Math.Min(settings.Height + 28, Math.Max(260, room))
            : unpaired ? Math.Round(0.88 * (ActualHeight > 0 ? ActualHeight : Height)) : Home;
        // The words in the middle of the page stay clear of a bar that hangs further down.
        message.Margin = new Thickness(24, wantSetup ? high : Home, 24, 0);
        Grow(high, instant);
    }

    void ShowStatus()
    {
        var p = Trey.Phone;
        status.Text = Note?.Line ?? (grid.SelectedCount > 1 && p.State == LinkState.Connected ? Words.Photos(grid.SelectedCount) : Words.Header(p, Trey.Settings.ShowShots));
        status.Foreground = Ui.Brush((Note?.Fail ?? p.Trouble is not null) ? "Fail" : "Ink2");
    }

    bool Still => !IsLoaded || !SystemParameters.ClientAreaAnimation;

    void Grow(double to, bool instant)
    {
        if (to == barTo && !instant || double.IsNaN(to)) return;
        barTo = to;
        if (instant || Still)
        {
            bar.BeginAnimation(HeightProperty, null);
            bar.Height = to;
        }
        else bar.BeginAnimation(HeightProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase() });
    }

    /// <summary>In: 140 ms after a 50 ms wait. Out: 80 ms.</summary>
    void Fade(FrameworkElement page, bool on)
    {
        if (on == (page.Tag is true)) return;
        page.Tag = on;
        page.IsHitTestVisible = on;
        if (on) page.Visibility = Visibility.Visible;
        if (!IsLoaded)
        {
            page.Opacity = on ? 1 : 0;
            page.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        var fade = new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(on ? 140 : 80)) { BeginTime = TimeSpan.FromMilliseconds(on ? 50 : 0) };
        if (!on) fade.Completed += (_, _) => { if (page.Tag is false) page.Visibility = Visibility.Collapsed; };
        page.BeginAnimation(OpacityProperty, fade);
    }

    static Button Labelled(string? icon, string text, string tip, Action act)
    {
        var face = new StackPanel { Orientation = Orientation.Horizontal };
        var word = new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center };
        if (icon is not null)
        {
            face.Children.Add(Ui.Icon(icon));
            word.Margin = new Thickness(8, 0, 0, 1);
        }
        face.Children.Add(word);
        var b = new Button { Style = Ui.Res<Style>("Pill"), Content = face, Height = 36, Padding = new Thickness(14, 0, 14, 0), FontSize = 13, ToolTip = tip };
        ToolTipService.SetPlacement(b, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        Ui.Name(b, tip);
        b.Click += (_, _) => act();
        return b;
    }

    static Button Round(string icon, string name, Action act)
    {
        var b = new Button { Style = Ui.Res<Style>("IconButton"), Width = 36, Height = 36, Content = Ui.Icon(icon) };
        Ui.Name(b, name, true);
        b.Click += (_, _) => act();
        return b;
    }

    void BuildDrop()
    {
        var icon = Ui.Icon("Smartphone", 28);
        var head = Ui.Text(Words.Drop, 17, FontWeights.SemiBold);
        head.FontFamily = Ui.Res<FontFamily>("Display");
        head.HorizontalAlignment = dropInfo.HorizontalAlignment = HorizontalAlignment.Center;
        head.Margin = new Thickness(0, 14, 0, 6);
        dropInfo.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(icon);
        words.Children.Add(head);
        words.Children.Add(dropInfo);
        drop.Children.Add(new Border { Width = 560, Height = 250, CornerRadius = new CornerRadius(28), Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1C, 0x1E)), Child = words });
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        dragGone.Stop();
        if (Shows.Offers(e, out var peek)) ShowDrop(peek);
    }

    public void ShowDrop(DropPeek peek)
    {
        dropInfo.Text = Words.DropInfo(peek, Trey.Phone.State, Shows.Recipient(Trey));
        drop.Visibility = Visibility.Visible;
    }

    /// <summary>Keys nothing inside has taken: Escape leaves the settings or lets go of the photos, Ctrl+C copies them, Ctrl+V does what Clipboard does.</summary>
    public void Key(KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && wantSetup) ShowSetup(false);
        else if (e.Key == System.Windows.Input.Key.Escape && wantSettings) ShowSettings(false);
        else if (e.Key == System.Windows.Input.Key.Escape && grid.SelectedCount > 0) grid.ClearSelection();
        else if (e.Key == System.Windows.Input.Key.C && Keyboard.Modifiers == ModifierKeys.Control && grid.SelectedCount > 0 && !e.IsRepeat) grid.CopySelection();
        else if (e.Key == System.Windows.Input.Key.V && Keyboard.Modifiers == ModifierKeys.Control && !e.IsRepeat) Shows.Paste(this);
        else return;
        e.Handled = true;
    }

    /// <summary>For measuring.</summary>
    public PhotoGrid Photos => grid;

    public void Say(string title, string? sub = null, bool fail = false, double seconds = 3)
    {
        Hear(title, sub, fail, seconds);
        Ui.Tell(Window.GetWindow(this), Note!.Aloud);
    }

    /// <summary>The bar has said it already; here it is only shown.</summary>
    public void Hear(string title, string? sub, bool fail, double seconds)
    {
        Note = new Note(title, sub, fail);
        noted.Stop();
        noted.Interval = TimeSpan.FromSeconds(seconds);
        noted.Start();
        Update();
    }

    public void Send(Incoming what) => Shows.Deliver(this, what);

    public void Menu(FrameworkElement owner, ContextMenu context, Action<ContextMenu>? fill = null)
    {
        owner.ContextMenu = context;
        if (fill is not null) owner.ContextMenuOpening += (_, _) => fill(context);
    }

    public void DuringDrag(Action drag) => drag();

    public void Modal(Action dialog) => dialog();

    public void ShowSettings(bool on)
    {
        wantSettings = on;
        if (on) WantSetup(false);
        settings.Show();
        Update();
    }

    public void ShowSetup(bool on)
    {
        WantSetup(on);
        if (on) wantSettings = false;
        Update();
    }

    public void TakeKeys() => Window.GetWindow(this)?.Activate();
}
