using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Trey.Shell;

/// <summary>
/// Tells what reaches the top edge where the bar hangs: also behind a small window, the Start menu or Alt+Tab,
/// and whatever is in front on another screen. Create on the UI thread. Changed comes on the UI thread.
/// </summary>
public sealed partial class FrontWatcher : IDisposable
{
    private const uint Foreground = 0x0003, MinimizeEnd = 0x0017, LocationChange = 0x800B;
    private const int Throttle = 200;
    private const nint TopMost = 0x8, ClickThrough = 0x20, ToolWindow = 0x80, Layered = 0x80000, NoActivate = 0x08000000;

    private delegate bool EnumProc(nint window, nint tag);
    private delegate void WinEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time);

    private readonly WinEvent _callback; // kept alive for as long as the hooks are
    private readonly List<nint> _hooks = [];
    private readonly DispatcherTimer _later;
    private long _looked;
    private (int Left, int Right) _place = (0, int.MaxValue);
    private nint _monitor = Monitors.First.Handle;

    /// <summary>The app's own window, if it is open. It counts like any other; the bar, menus and dialogs do not.</summary>
    public static nint AppWindow { get; set; }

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
        Front = Look(GetForegroundWindow(), _place, _monitor);
    }

    /// <summary>Where the resting bar hangs: its monitor, and its edges in pixels of the whole desktop.</summary>
    public void Watch(nint monitor, (int Left, int Right) place)
    {
        if (_place == place && _monitor == monitor) return;
        (_place, _monitor) = (place, monitor);
        Update();
    }

    /// <summary>The screen changed in some way: look again soon, also when the bar stayed where it is.</summary>
    public void Refresh() => LookLater(Throttle);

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
        var now = Look(GetForegroundWindow(), _place, _monitor);
        if (now == Front) return;
        Front = now;
        Changed?.Invoke(now);
    }

    /// <summary>The first window from the top down that reaches the top edge at that place decides.</summary>
    internal static Front Look(nint active, (int Left, int Right) place, nint monitor)
    {
        var found = Front.Normal;
        EnumWindows((window, _) => (found = Judge(window, window == active, place, monitor)) == Front.Normal, 0);
        return found;
    }

    private static unsafe Front Judge(nint window, bool active, (int Left, int Right) place, nint monitor)
    {
        if (!IsWindowVisible(window) || IsIconic(window)) return Front.Normal;
        var style = GetWindowLongPtr(window, -20);
        // Overlays and gadgets lie over everything without being what the owner looks at.
        if (!active && (style & (ToolWindow | NoActivate | ClickThrough)) != 0) return Front.Normal;
        if (DwmGetWindowAttribute(window, 14 /* cloaked */, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return Front.Normal;
        if (DwmGetWindowAttribute(window, 9 /* extended frame bounds */, out Native.Rect frame, sizeof(Native.Rect)) != 0
            && !GetWindowRect(window, out frame))
            return Front.Normal;

        var info = new Native.MonitorInfo { Size = sizeof(Native.MonitorInfo) };
        if (!Native.GetMonitorInfo(monitor, ref info)) return Front.Normal;
        var screen = info.Monitor;
        if (frame.Top > info.Work.Top || frame.Bottom <= info.Work.Top || frame.Right <= place.Left || frame.Left >= place.Right) return Front.Normal;
        GetWindowThreadProcessId(window, out var pid);
        if (pid == Environment.ProcessId && window != AppWindow || IsShell(window, pid)) return Front.Normal;

        var covers = frame.Left <= screen.Left && frame.Top <= screen.Top && frame.Right >= screen.Right && frame.Bottom >= screen.Bottom;
        // with a hidden taskbar an ordinary maximized window covers the screen too; its title bar tells it apart
        var captioned = (GetWindowLongPtr(window, -16 /* style */) & 0x00C00000) == 0x00C00000;
        var full = covers && !(IsZoomed(window) && captioned);
        // Another bar at the top edge, or a see-through layer over the whole screen.
        if (!active && (style & TopMost) != 0 && (!full || (style & Layered) != 0)) return Front.Normal;
        // The same, clicked just now: a game or a video covers the screen without being a gadget or see-through.
        if (active && (style & (full ? ClickThrough : ToolWindow | ClickThrough)) != 0) return Front.Normal;
        if (active && full && (style & TopMost) != 0 && (style & Layered) != 0) return Front.Normal;
        if (IsWidget(window, pid)) return Front.Normal;
        return full ? Front.FullScreen : Front.Maximized;
    }

    private static unsafe string Kind(nint window)
    {
        var name = stackalloc char[64];
        return new string(name, 0, GetClassName(window, name, 64));
    }

    /// <summary>Desktop gadgets and the overlay of the graphics driver, whatever styles they have today.</summary>
    private static bool IsWidget(nint window, uint pid) =>
        Kind(window) is "RainmeterMeterWindow" or "CEF-OSC-WIDGET" || Process(pid) is "Rainmeter" or "NVIDIA Overlay" or "NVIDIA Share";

    private static string? Process(uint pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }

    private static bool IsShell(nint window, uint pid)
    {
        var kind = Kind(window);
        if (kind is "Progman" or "WorkerW" or "Shell_TrayWnd" or "XamlExplorerHostIslandWindow") return true;
        return kind == "Windows.UI.Core.CoreWindow"
            && Process(pid) is "explorer" or "ShellExperienceHost" or "StartMenuExperienceHost" or "SearchHost" or "SearchApp" or "LockApp";
    }

    public void Dispose()
    {
        foreach (var hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
        _later.Stop();
        Changed = null;
    }

    [LibraryImport("user32")] private static partial nint SetWinEventHook(uint min, uint max, nint module, nint callback, uint process, uint thread, uint flags);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWinEvent(nint hook);
    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint window);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint window);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsZoomed(nint window);
    [DllImport("user32")] private static extern bool EnumWindows(EnumProc each, nint tag);
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, out uint pid);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint window, out Native.Rect rect);
    [LibraryImport("user32", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint window, int index);
    [LibraryImport("user32", EntryPoint = "GetClassNameW")] private static unsafe partial int GetClassName(nint window, char* name, int max);
    [LibraryImport("dwmapi")] private static partial int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [LibraryImport("dwmapi")] private static partial int DwmGetWindowAttribute(nint window, int attribute, out Native.Rect value, int size);
}
