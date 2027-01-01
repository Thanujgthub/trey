using System.Windows.Interop;
using Trey.Shell;
using Trey.Views;

namespace Trey;

/// <summary>The frame around WindowView: Windows' own title bar, black.</summary>
sealed class AppWindow : Window
{
    public WindowView View { get; }

    public AppWindow(ITrey trey, Island island)
    {
        Title = "Trey";
        var room = SystemParameters.WorkArea;
        // What it holds grows with Windows' text size, and so does the smallest it may be.
        MinWidth = Math.Min(720 * Os.TextSize, room.Width);
        MinHeight = Math.Min(480 * Os.TextSize, room.Height);
        Width = Math.Max(MinWidth, Math.Min(1040, room.Width));
        Height = Math.Max(MinHeight, Math.Min(700, room.Height));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = SystemParameters.HighContrast ? Brushes.Black : Ui.Brush("Page");
        Content = View = new WindowView(trey);
        KeyDown += (_, e) => View.Key(e);
        // While this is the window in front it asks to compare the number, not the bar.
        Activated += (_, _) => island.WindowInFront = true;
        Deactivated += (_, _) => island.WindowInFront = false;
        // Nothing is looked for while it is down in the taskbar.
        StateChanged += (_, _) => View.Update();
        island.Heard += View.Hear;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            FrontWatcher.AppWindow = handle;
            Os.Guard(() => BarWindow.BlackCaption(this));
            HwndSource.FromHwnd(handle).AddHook(IslandWindow.Sideways);
        };
        Closed += (_, _) =>
        {
            FrontWatcher.AppWindow = 0;
            island.Heard -= View.Hear;
            island.WindowInFront = false;
            View.Close();
        };
        trey.Nudge();
    }
}
