using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using Trey.Shell;

namespace Trey;

/// <summary>One window of one size at the top of the primary screen; the bar is drawn inside it.</summary>
sealed class IslandWindow : Window
{
    public Island Island { get; }
    FrontWatcher? front;
    (double Scale, double Zoom, double Width) fitted = (0, 1, 0);

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

    public IslandWindow(ITrey trey)
    {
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
        Island = new Island(trey, SystemParameters.PrimaryScreenWidth);
        Content = Island;
        Left = Island.WindowLeft;
        Island.Moved += () => Left = Island.WindowLeft * fitted.Zoom;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Island.SetOpen(false); };
        Deactivated += (_, _) => Island.KeysGone();
        SourceInitialized += (_, _) =>
        {
            ((HwndSource)PresentationSource.FromVisual(this)).AddHook(Sideways);
            Fit();
        };
        Island.Secret += on => Os.Guard(() => BarWindow.HideFromCapture(this, on));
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
        };
        if (Os.Demo) return;

        SourceInitialized += (_, _) =>
        {
            Os.Guard(() => BarWindow.Apply(this));
            Os.Guard(() =>
            {
                Os.Clipboard = new ClipboardWatcher();
                Os.Clipboard.TextCopied += trey.MirrorClipboard;
                Os.Clipboard.PictureCopied += trey.MirrorPicture;
                Os.Clipboard.PicturesWanted = () => trey.Settings.MirrorClipboard && trey.Phone.State == LinkState.Connected;
                Os.Clipboard.Copied += Island.OwnerCopied;
            });
            Os.Guard(() =>
            {
                front = new FrontWatcher { Place = Island.RestPlace };
                front.Changed += f => { Island.SetFront(f); Os.Guard(() => BarWindow.Raise(this)); };
                Island.SetFront(front.Front);
            });
            Os.Guard(() =>
            {
                Os.Wake = new WakeWatcher();
                Os.Wake.Woke += () => Dispatcher.BeginInvoke(trey.Nudge);
                Os.Wake.LockChanged += () => Dispatcher.BeginInvoke(() => Island.Locked(Os.Wake.Locked));
                if (Os.Wake.Locked) Island.Locked(true);
            });
        };
    }

    void ScreenChanged(object? s, EventArgs e) => Dispatcher.BeginInvoke(Fit);

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // WPF puts the window where Windows suggests it only after this.
        Dispatcher.BeginInvoke(Fit);
    }

    /// <summary>The bar in the size of this screen and of Windows' text, at its place on the top edge.</summary>
    void Fit()
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX, width = GetSystemMetrics(0) / scale, height = GetSystemMetrics(1) / scale;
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
        Top = 0;
        Left = Island.WindowLeft * zoom;
        front?.Place = Island.RestPlace;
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
