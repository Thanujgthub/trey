using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Trey.Shell;

/// <summary>Create on the UI thread. Changed comes on the UI thread.</summary>
public sealed partial class FrontWatcher : IDisposable
{
    private const uint Foreground = 0x0003, MinimizeEnd = 0x0017, LocationChange = 0x800B;
    private const int Throttle = 200;

    private delegate void WinEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time);

    private readonly WinEvent _callback; // kept alive for as long as the hooks are
    private readonly List<nint> _hooks = [];
    private readonly DispatcherTimer _later;
    private long _looked;

    public Front Front { get; private set; }
    public event Action<Front>? Changed;

    public FrontWatcher()
    {
        _callback = OnEvent;
        _later = new DispatcherTimer();
        _later.Tick += (_, _) => Update();
        var callback = Marshal.GetFunctionPointerForDelegate(_callback);
        foreach (var type in new[] { Foreground, MinimizeEnd, LocationChange })
            _hooks.Add(SetWinEventHook(type, type, 0, callback, 0, 0, 0 /* out of context */));
        Front = Evaluate(GetForegroundWindow());
    }

    private void OnEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (type == LocationChange)
        {
            if (objectId != 0 || childId != 0 || window != GetForegroundWindow()) return;
            var wait = Throttle - (Environment.TickCount64 - _looked);
            // one late look so that the last position is not lost
            if (wait > 0) LookLater(wait);
            else Update();
            return;
        }
        // this can arrive before GetForegroundWindow knows the new window, so look once more shortly after
        Update();
        LookLater(Throttle);
    }

    private void LookLater(long milliseconds)
    {
        if (_later.IsEnabled) return;
        _later.Interval = TimeSpan.FromMilliseconds(milliseconds);
        _later.Start();
    }

    private void Update()
    {
        _later.Stop();
        _looked = Environment.TickCount64;
        var now = Evaluate(GetForegroundWindow());
        if (now == Front) return;
        Front = now;
        Changed?.Invoke(now);
    }

    internal static unsafe Front Evaluate(nint window)
    {
        if (window == 0 || !IsWindowVisible(window) || IsIconic(window)) return Front.Normal;
        if (DwmGetWindowAttribute(window, 14 /* cloaked */, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return Front.Normal;

        var primary = MonitorFromPoint(default, 1 /* primary */);
        if (MonitorFromWindow(window, 2 /* nearest */) != primary) return Front.Normal;
        var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
        if (!GetMonitorInfo(primary, ref info)) return Front.Normal;

        GetWindowThreadProcessId(window, out var pid);
        if (IsShell(window, pid)) return Front.Normal;

        if (DwmGetWindowAttribute(window, 9 /* extended frame bounds */, out Native.Rect frame, sizeof(Native.Rect)) != 0
            && !GetWindowRect(window, out frame))
            return Front.Normal;

        var zoomed = IsZoomed(window);
        var screen = info.Monitor;
        var covers = frame.Left <= screen.Left && frame.Top <= screen.Top && frame.Right >= screen.Right && frame.Bottom >= screen.Bottom;
        // with a hidden taskbar an ordinary maximized window covers the screen too; its title bar tells it apart
        var captioned = (GetWindowLongPtr(window, -16 /* style */) & 0x00C00000) == 0x00C00000;
        if (covers && !(zoomed && captioned) && pid != Environment.ProcessId) return Front.FullScreen;

        var work = info.Work;
        return zoomed || (frame.Left <= work.Left && frame.Right >= work.Right && frame.Top <= work.Top)
            ? Front.Maximized
            : Front.Normal;
    }

    private static unsafe bool IsShell(nint window, uint pid)
    {
        var name = stackalloc char[64];
        var kind = new string(name, 0, GetClassName(window, name, 64));
        if (kind is "Progman" or "WorkerW" or "Shell_TrayWnd" or "XamlExplorerHostIslandWindow") return true;
        if (kind != "Windows.UI.Core.CoreWindow") return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName is "explorer" or "ShellExperienceHost" or "StartMenuExperienceHost" or "SearchHost" or "SearchApp" or "LockApp";
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    public void Dispose()
    {
        foreach (var hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
        _later.Stop();
        Changed = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Native.Rect Monitor, Work; public uint Flags; }

    [LibraryImport("user32")] private static partial nint SetWinEventHook(uint min, uint max, nint module, nint callback, uint process, uint thread, uint flags);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWinEvent(nint hook);
    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint window);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint window);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsZoomed(nint window);
    [LibraryImport("user32")] private static partial nint MonitorFromPoint(Point point, uint flags);
    [LibraryImport("user32")] private static partial nint MonitorFromWindow(nint window, uint flags);
    [LibraryImport("user32", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, out uint pid);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint window, out Native.Rect rect);
    [LibraryImport("user32", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint window, int index);
    [LibraryImport("user32", EntryPoint = "GetClassNameW")] private static unsafe partial int GetClassName(nint window, char* name, int max);
    [LibraryImport("dwmapi")] private static partial int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [LibraryImport("dwmapi")] private static partial int DwmGetWindowAttribute(nint window, int attribute, out Native.Rect value, int size);
}
