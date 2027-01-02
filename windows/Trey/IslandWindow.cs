using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Trey.Shell;
using Monitor = Trey.Shell.Monitor;

namespace Trey;

/// <summary>One window of one size at the top of a screen, the primary one unless it follows the pointer; the bar is drawn inside it.</summary>
sealed class IslandWindow : Window
{
    public Island Island { get; }
    readonly ITrey trey;
    FrontWatcher? front;
    Laptop? laptop;
    Monitor screen = Monitors.First;
    (double Scale, double Zoom, double Width) fitted = (1, 1, 0);

    readonly DispatcherTimer follow = new() { Interval = TimeSpan.FromMilliseconds(150) };
    nint towards;
    long since;

    public IslandWindow(ITrey trey)
    {
        this.trey = trey;
        Title = "Trey";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = Island.CanvasWidth;
        Height = Island.CanvasHeight;
        Top = 0;
        Ui.Scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        // Before the bar hears of it: its settings say which shortcuts are taken.
        trey.SettingsChanged += () => Os.Hotkeys?.On = trey.Settings.GlobalHotkeys;
        Island = new Island(trey, SystemParameters.PrimaryScreenWidth);
        Content = Island;
        Left = Island.WindowLeft;
        Island.Moved += () => Left = screen.Left / fitted.Scale + Island.WindowLeft * fitted.Zoom;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Island.SetOpen(false); };
        Deactivated += (_, _) => Island.KeysGone();
        SourceInitialized += (_, _) =>
        {
            ((HwndSource)PresentationSource.FromVisual(this)).AddHook(Sideways);
            Fit();
        };
        Island.Hide = on =>
        {
            bool hidden = false;
            Os.Guard(() => hidden = BarWindow.HideFromCapture(this, on));
            return hidden;
        };
        follow.Tick += (_, _) => Follow();
        trey.SettingsChanged += Fit;
        SystemEvents.DisplaySettingsChanged += ScreenChanged;
        SystemEvents.UserPreferenceChanged += ScreenChanged;
        Closed += (_, _) =>
        {
            SystemEvents.DisplaySettingsChanged -= ScreenChanged;
            SystemEvents.UserPreferenceChanged -= ScreenChanged;
            Os.Clipboard?.Dispose();
            front?.Dispose();
            Os.Wake?.Dispose();
            Os.Hotkeys?.Dispose();
            laptop?.Dispose();
            follow.Stop();
        };
        if (Os.Demo) return;

        SourceInitialized += (_, _) =>
        {
            Os.Guard(() => BarWindow.Apply(this));
            Os.Guard(() =>
            {
                Os.Clipboard = new ClipboardWatcher();
                Os.Clipboard.TextCopied += text =>
                {
                    trey.RecordLocalClip(text);
                    trey.MirrorClipboard(text);
                };
                Os.Clipboard.PictureCopied += trey.MirrorPicture;
                Os.Clipboard.PictureRoom = () => trey.PictureRoom;
                Os.Clipboard.Copied += at => Os.OwnerCopied = Math.Max(Os.OwnerCopied, at);
            });
            Os.Guard(() =>
            {
                front = new FrontWatcher();
                WatchFront();
                front.Changed += f => { Island.SetFront(f); Os.Guard(() => BarWindow.Raise(this)); };
                Island.SetFront(front.Front);
            });
            Os.Guard(() =>
            {
                Os.Wake = new WakeWatcher();
                Os.Wake.Woke += () => Dispatcher.BeginInvoke(trey.Nudge);
                Os.Wake.LockChanged += locked => Dispatcher.BeginInvoke(() => Island.Locked(locked));
                if (Os.Wake.Locked) Island.Locked(true);
            });
            Os.Guard(() =>
            {
                Os.Hotkeys = new Hotkeys { On = trey.Settings.GlobalHotkeys };
                Os.Hotkeys.Pressed += Island.Shortcut;
                if (trey is TreyHub hub)
                {
                    var keys = Os.Hotkeys;
                    keys.CanPaste = () => hub.CanPull;
                    keys.Fetch = async () =>
                    {
                        var clip = await hub.PullAsync(ClipboardWatcher.LocalCopyAt);
                        if (clip == null) return null;
                        if (clip is { Secret: false, Text: { } same } && ClipboardWatcher.HoldsText(same))
                        {
                            hub.Pulled(clip);
                            return null;
                        }
                        return () => Os.Guard(() =>
                        {
                            bool ok = clip.Text != null ? Os.SetText(clip.Text, clip.Secret, fromPhone: true)
                                : clip.Image != null && ClipboardWatcher.SetPicture(clip.Image);
                            if (ok) hub.Pulled(clip);
                            else Island.Say(Words.CouldNotCopy, Words.ClipboardBusy, true);
                        });
                    };
                    hub.PhoneChanged += keys.RefreshPaste;
                    hub.SettingsChanged += keys.RefreshPaste;
                    keys.RefreshPaste();
                }
            });
            laptop = new Laptop(trey);
        };
    }

    int stale;

    /// <summary>Windows tells of one change many times, and not on this thread.</summary>
    void ScreenChanged(object? s, EventArgs e)
    {
        if (Interlocked.Exchange(ref stale, 1) == 1) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            stale = 0;
            Fit();
            front?.Refresh();
        });
    }

    /// <summary>To the screen the pointer has been on for a moment.</summary>
    void Follow()
    {
        var under = Monitors.UnderPointer;
        long now = Environment.TickCount64;
        if (under == 0 || under == screen.Handle || !Island.Idle) towards = 0;
        else if (under != towards) (towards, since) = (under, now);
        else if (now - since >= 250 && Monitors.Of(under) is { } next)
        {
            towards = 0;
            screen = next;
            // In pixels, so that Windows gives the window the scale of that screen first.
            BarWindow.Move(this, next.Left, next.Top);
            Fit();
        }
    }

    void WatchFront()
    {
        var (left, right) = Island.RestPlace;
        front?.Watch(screen.Handle, (screen.Left + left, screen.Left + right));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // WPF puts the window where Windows suggests it only after this.
        Dispatcher.BeginInvoke(Fit);
    }

    /// <summary>The bar in the size of this screen and of Windows' text, at its place on the top edge.</summary>
    void Fit()
    {
        bool follows = trey.Settings.FollowPointer;
        screen = follows && Monitors.Of(screen.Handle) is { } same ? same : Monitors.First;
        follow.IsEnabled = follows && !Os.Demo && Monitors.Several;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX, width = screen.Width / scale, height = screen.Height / scale;
        double zoom = Math.Min(Os.TextSize, Math.Min(width / Island.CanvasWidth, height / Island.CanvasHeight));
        if (fitted != (scale, zoom, width))
        {
            fitted = (scale, zoom, width);
            Ui.Scale = scale * zoom;
            // Menus and tooltips hang in windows of their own.
            Application.Current.Resources["Zoom"] = Island.LayoutTransform = new ScaleTransform(zoom, zoom);
            Island.Resize(width / zoom);
        }
        // Windows moves the window, too, when a screen comes or goes.
        Width = Island.CanvasWidth * zoom;
        Height = Island.CanvasHeight * zoom;
        Top = screen.Top / scale;
        Left = screen.Left / scale + Island.WindowLeft * zoom;
        WatchFront();
    }

    /// <summary>True while a sideways wheel is told as an upright one.</summary>
    public static bool GoingSideways;

    /// <summary>WPF knows only the upright wheel. Two fingers sideways go the same way, with the sign it has there.</summary>
    public static nint Sideways(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x020E /* WM_MOUSEHWHEEL */ || Mouse.DirectlyOver is not UIElement under) return 0;
        GoingSideways = true;
        under.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -(short)(wParam >> 16)) { RoutedEvent = PreviewMouseWheelEvent });
        GoingSideways = false;
        handled = true;
        return 0;
    }
}
