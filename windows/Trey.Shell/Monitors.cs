using System.Runtime.InteropServices;

namespace Trey.Shell;

/// <summary>A monitor in pixels. The area is all of the primary one, elsewhere what the taskbar leaves.</summary>
public readonly record struct Monitor(nint Handle, int Left, int Top, int Width, int Height, bool Primary);

public static partial class Monitors
{
    public static Monitor First => Of(MonitorFromPoint(default, 1 /* primary */))!.Value;

    public static bool Several => GetSystemMetrics(80 /* SM_CMONITORS */) > 1;

    public static nint UnderPointer => GetCursorPos(out var at) ? MonitorFromPoint(at, 2 /* nearest */) : 0;

    /// <summary>Null when it is no longer there.</summary>
    public static unsafe Monitor? Of(nint handle)
    {
        var info = new Native.MonitorInfo { Size = sizeof(Native.MonitorInfo) };
        if (handle == 0 || !Native.GetMonitorInfo(handle, ref info)) return null;
        var primary = (info.Flags & 1) != 0;
        var area = primary ? info.Monitor : info.Work;
        return new(handle, area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top, primary);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [LibraryImport("user32")] private static partial nint MonitorFromPoint(Point point, uint flags);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out Point point);
    [LibraryImport("user32")] private static partial int GetSystemMetrics(int index);
}
