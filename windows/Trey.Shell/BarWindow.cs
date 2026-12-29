using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Trey.Shell;

public static partial class BarWindow
{
    private const int ExStyle = -20, ToolWindow = 0x80, AppWindow = 0x40000, NoActivate = 0x08000000;

    /// <summary>Call once the window has a handle: above everything, not in taskbar or Alt+Tab, never takes focus.</summary>
    public static void Apply(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var style = GetWindowLongPtr(handle, ExStyle);
        SetWindowLongPtr(handle, ExStyle, (style | ToolWindow | NoActivate) & ~AppWindow);
        HwndSource.FromHwnd(handle).AddHook(Hook);
        Raise(window);
    }

    /// <summary>Put it back above other topmost windows.</summary>
    public static void Raise(Window window) =>
        SetWindowPos(new WindowInteropHelper(window).Handle, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, 0x13 /* no size, move, activate */);

    /// <summary>Its top left corner, in pixels. Windows tells it there which scale that monitor has.</summary>
    public static void Move(Window window, int x, int y) =>
        SetWindowPos(new WindowInteropHelper(window).Handle, 0, x, y, 0, 0, 0x15 /* no size, z-order, activate */);

    /// <summary>Leaves the window out of screenshots, recordings and shared screens, or lets it be seen again. False when Windows refused.</summary>
    public static bool HideFromCapture(Window window, bool hide) =>
        SetWindowDisplayAffinity(new WindowInteropHelper(window).Handle, hide ? 0x11u /* WDA_EXCLUDEFROMCAPTURE */ : 0);

    /// <summary>Windows' own title bar in black, so it is one with the bar under it. Call once there is a handle.</summary>
    public static void BlackCaption(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        int on = 1, black = 0x000000, border = 0x00313131;
        DwmSetWindowAttribute(handle, 20 /* dark mode */, ref on, sizeof(int));
        DwmSetWindowAttribute(handle, 35 /* caption colour */, ref black, sizeof(int));
        DwmSetWindowAttribute(handle, 34 /* border colour */, ref border, sizeof(int));
    }

    private static nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != 0x0021 /* WM_MOUSEACTIVATE */) return 0;
        handled = true;
        return 3; // MA_NOACTIVATE
    }

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowDisplayAffinity(nint window, uint affinity);
    [LibraryImport("dwmapi")] private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [LibraryImport("user32", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint window, int index);
    [LibraryImport("user32", EntryPoint = "SetWindowLongPtrW")] private static partial nint SetWindowLongPtr(nint window, int index, nint value);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
