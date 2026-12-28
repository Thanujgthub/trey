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
            if (After("--shot") is string png) Pictures.Shot(demo, png);
            else if (After("--film") is string folder) Pictures.Film(demo, folder);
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
        var window = Open(engine);
        single.Called += more => Dispatcher.BeginInvoke(() => { if (!SendArguments(window.Island, more) && !more.Contains("--background")) window.Island.Greet(); });
        engine.Start();

        bool autostart = engine.Settings.StartWithWindows;
        Os.Guard(() => Shell.Startup.SetAutostart(autostart));
        Os.Guard(Shell.Startup.EnsureSendTo);
        engine.SettingsChanged += () =>
        {
            if (engine.Settings.StartWithWindows == autostart) return;
            autostart = engine.Settings.StartWithWindows;
            Os.Guard(() => Shell.Startup.SetAutostart(autostart));
        };

        SendArguments(window.Island, args);
        if (engine.Phone.State == LinkState.Unpaired && !args.Contains("--background")) window.Island.SetOpen(true);
    }

    static IslandWindow Open(ITrey engine)
    {
        var window = new IslandWindow(engine);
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
        return new TreyEngine(new TreyOptions(DataFolder, Environment.MachineName, Version, received) { Adb = File.Exists(adb) ? adb : null });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Off the UI thread, so a last event posted back to it cannot deadlock the wait.
        if (trey is { } t) Task.Run(() => t.DisposeAsync().AsTask()).Wait(2000);
        single?.Dispose();
        base.OnExit(e);
    }
}
