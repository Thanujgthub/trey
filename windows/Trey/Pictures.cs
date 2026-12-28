using System.Diagnostics;
using System.Globalization;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Trey;

/// <summary>--shot and --film draw the bar offscreen; TREY_PERF measures the real window.</summary>
static class Pictures
{
    const double Screen = 1536;

    static (Grid Root, Island Island) Stage(DemoTrey demo)
    {
        var island = new Island(demo, Screen) { Manual = true };
        var sky = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.35, 1) };
        sky.GradientStops.Add(new GradientStop(Color.FromRgb(0x5B, 0x7F, 0x99), 0));
        sky.GradientStops.Add(new GradientStop(Color.FromRgb(0xC9, 0xA5, 0x8A), 0.6));
        sky.GradientStops.Add(new GradientStop(Color.FromRgb(0x8C, 0x6E, 0x86), 1));
        var root = new Grid { Width = Island.CanvasWidth, Height = Island.CanvasHeight, Background = sky };
        root.Children.Add(island);
        Settle(root);
        island.Snap();
        return (root, island);
    }

    static void Settle(FrameworkElement root)
    {
        root.Measure(new Size(root.Width, root.Height));
        root.Arrange(new Rect(0, 0, root.Width, root.Height));
        root.UpdateLayout();
        root.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        root.UpdateLayout();
    }

    static void Save(FrameworkElement root, string file)
    {
        var bitmap = new RenderTargetBitmap((int)(root.Width * Ui.Scale), (int)(root.Height * Ui.Scale), 96 * Ui.Scale, 96 * Ui.Scale, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        using var stream = File.Create(file);
        png.Save(stream);
    }

    public static void Shot(DemoTrey demo, string file)
    {
        var (root, island) = Stage(demo);
        demo.Play(island);
        Settle(root);
        island.Snap();
        // Toggles slide by WPF's own clock.
        Wait(0.3);
        Settle(root);
        Save(root, file);
    }

    public static void Wait(double seconds)
    {
        var wait = new DispatcherFrame();
        Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ => wait.Continue = false);
        Dispatcher.PushFrame(wait);
    }

    public static void Film(DemoTrey demo, string folder)
    {
        var (root, island) = Stage(demo);
        demo.Play(island);
        for (int i = 0; i < 20; i++)
        {
            Settle(root);
            Save(root, Path.Combine(folder, $"{i:00}.png"));
            island.Step(0.025);
        }
    }

    public static async void Measure(IslandWindow window, string report)
    {
        var island = window.Island;
        var process = Process.GetCurrentProcess();
        await Task.Delay(1500);
        var frames = island.FrameTimes = [];
        for (int i = 0; i < 5; i++)
        {
            island.SetOpen(true);
            await Task.Delay(700);
            island.SetOpen(false);
            await Task.Delay(700);
        }
        island.SetOpen(true);
        await Task.Delay(1500);
        island.SetOpen(false);
        await Task.Delay(2000);
        island.FrameTimes = null;
        process.Refresh();
        var cpu = process.TotalProcessorTime;
        await Task.Delay(5000);
        process.Refresh();
        double idle = (process.TotalProcessorTime - cpu).TotalMilliseconds;
        var sorted = frames.Order().ToList();
        double At(double q) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * q))];
        File.WriteAllText(report, string.Create(CultureInfo.InvariantCulture,
            $"frames={sorted.Count} p50={At(0.5):F2}ms p95={At(0.95):F2}ms p99={At(0.99):F2}ms max={At(1):F2}ms\nidle CPU over 5 s={idle:F0}ms\nprivate={process.PrivateMemorySize64 / 1e6:F0}MB working={process.WorkingSet64 / 1e6:F0}MB\n"));
        Application.Current.Shutdown();
    }
}
