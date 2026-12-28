using System.Diagnostics;
using System.Windows.Interop;
using System.Windows.Threading;
using Trey.Shell;

namespace Trey;

public partial class App : Application
{
    public static readonly string Version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    static readonly string DataFolder = Path.Combine(AppContext.BaseDirectory, "data");

    ITrey? trey;
    AppWindow? window;
    SingleInstance? single;

    public static void Log(Exception e)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.AppendAllText(Path.Combine(DataFolder, "crash.log"), $"{DateTimeOffset.Now:u} {e}{Environment.NewLine}");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Debug.WriteLine(x); }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Software drawing: steady frames at a quarter of the memory. Must precede the first window.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        DispatcherUnhandledException += (_, a) => { Log(a.Exception); a.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => { if (a.ExceptionObject is Exception x) Log(x); };
        TaskScheduler.UnobservedTaskException += (_, a) => { Log(a.Exception); a.SetObserved(); };
        try { Run(e.Args); }
        catch (Exception x)
        {
            Log(x);
            Shutdown(1);
        }
    }

    void Run(string[] args)
    {
        string? After(string flag) => Array.IndexOf(args, flag) is int i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        if (After("--demo") is string scene)
        {
            Os.Demo = true;
            var demo = new DemoTrey(scene);
            trey = demo;
            // Pictures as a screen with this many pixels per DIP would have them.
            if (After("--scale") is string scale) Ui.Scale = double.Parse(scale, System.Globalization.CultureInfo.InvariantCulture);
            bool wide = args.Contains("--window");
            if (After("--shot") is string png && wide) Pictures.ShotWindow(demo, png, After("--window"));
            else if (After("--shot") is string bare) Pictures.Shot(demo, bare);
            else if (After("--film") is string folder) Pictures.Film(demo, folder);
            else if (wide)
            {
                var shown = Open(demo);
                if (Environment.GetEnvironmentVariable("TREY_PERF") is { Length: > 0 } wideReport) Pictures.MeasureWindow(demo, shown.Island, wideReport);
                else
                {
                    // A look at it must not take the keyboard from the owner.
                    OpenWindow(shown.Island, false);
                    demo.Play(window!.View);
                    demo.Animate();
                }
                return;
            }
            else
            {
                var shown = Open(demo);
                if (Environment.GetEnvironmentVariable("TREY_PERF") is { Length: > 0 } report) Pictures.Measure(shown, report);
                else
                {
                    demo.Play(shown.Island);
                    demo.Animate();
                }
                return;
            }
            Shutdown();
            return;
        }

        single = SingleInstance.TryOwn(args);
        if (single is null)
        {
            Shutdown();
            return;
        }
        var engine = CreateEngine();
        trey = engine;
        var island = Open(engine).Island;
        single.Called += more => Dispatcher.BeginInvoke(() => { if (!SendArguments(island, more) && !more.Contains("--background")) OpenWindow(island); });
        engine.Start();

        bool autostart = engine.Settings.StartWithWindows;
        Os.Guard(() => Shell.Startup.SetAutostart(autostart));
        Os.Guard(Shell.Startup.EnsureSendTo);
        Os.Guard(Shell.Startup.EnsureStartMenu);
        engine.SettingsChanged += () =>
        {
            if (engine.Settings.StartWithWindows == autostart) return;
            autostart = engine.Settings.StartWithWindows;
            Os.Guard(() => Shell.Startup.SetAutostart(autostart));
        };

        if (!SendArguments(island, args) && !args.Contains("--background")) OpenWindow(island);
    }

    /// <summary>Opens the window, or brings the one there is to the front.</summary>
    void OpenWindow(Island island, bool activate = true)
    {
        if (window is null)
        {
            window = new AppWindow(trey!, island) { ShowActivated = activate };
            window.Closed += (_, _) =>
            {
                window = null;
                // The bar alone asks for so little memory that nothing would clear the window's photos out for hours.
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive));
            };
            window.Show();
        }
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (activate) window.Activate();
    }

    IslandWindow Open(ITrey engine)
    {
        var window = new IslandWindow(engine);
        window.Island.OpenAsked += setup =>
        {
            OpenWindow(window.Island);
            if (setup) this.window!.View.ShowSetup(true);
        };
        window.Closed += (_, _) => Current.Shutdown();
        window.Show();
        return window;
    }

    static bool SendArguments(Island island, string[] args)
    {
        var files = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal) && (File.Exists(a) || Directory.Exists(a))).Select(Path.GetFullPath).ToList();
        if (files.Count > 0) island.Send(new Incoming(files, null));
        return files.Count > 0;
    }

    static ITrey CreateEngine()
    {
        var exe = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var received = Path.Combine(Directory.GetParent(exe)?.FullName ?? exe, "Received");
        var adb = Path.Combine(exe, "adb", "adb.exe");
        var apk = Path.Combine(exe, "phone", "Trey.apk");
        return new TreyEngine(new TreyOptions(DataFolder, Environment.MachineName, Version, received)
        {
            Adb = File.Exists(adb) ? adb : null,
            PhoneApk = File.Exists(apk) ? apk : null,
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Off the UI thread, so a last event posted back to it cannot deadlock the wait.
        if (trey is { } t) Task.Run(() => t.DisposeAsync().AsTask()).Wait(2000);
        single?.Dispose();
        base.OnExit(e);
    }
}
