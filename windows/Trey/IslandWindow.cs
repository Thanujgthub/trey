using Microsoft.Win32;
using Trey.Shell;

namespace Trey;

/// <summary>One window of one size at the top of the primary screen; the bar is drawn inside it.</summary>
sealed class IslandWindow : Window
{
    public Island Island { get; }
    FrontWatcher? front;
    WakeWatcher? wake;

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
        Island.Moved += () => Left = Island.WindowLeft;
        if (Os.Demo) return;

        SourceInitialized += (_, _) =>
        {
            Os.Guard(() => BarWindow.Apply(this));
            Os.Guard(() =>
            {
                Os.Clipboard = new ClipboardWatcher();
                Os.Clipboard.TextCopied += trey.MirrorClipboard;
            });
            Os.Guard(() =>
            {
                front = new FrontWatcher();
                front.Changed += f => { Island.SetFront(f); Os.Guard(() => BarWindow.Raise(this)); };
                Island.SetFront(front.Front);
            });
            Os.Guard(() =>
            {
                wake = new WakeWatcher();
                wake.Woke += () => Dispatcher.BeginInvoke(trey.Nudge);
            });
        };
        SystemEvents.DisplaySettingsChanged += ScreenChanged;
        Closed += (_, _) =>
        {
            SystemEvents.DisplaySettingsChanged -= ScreenChanged;
            Os.Clipboard?.Dispose();
            front?.Dispose();
            wake?.Dispose();
        };
    }

    void ScreenChanged(object? s, EventArgs e) => Dispatcher.BeginInvoke(() => Island.Resize(SystemParameters.PrimaryScreenWidth));
}
