using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Trey.Shell;

/// <summary>Resume from sleep, unlock, or the owner coming back.</summary>
public sealed partial class WakeWatcher : IDisposable
{
    private readonly HwndSource _window;
    private readonly nint _power;
    private int? _display;
    private long _last = long.MinValue / 2;
    private bool _disposed;

    public event Action? Woke, Unlocked;

    /// <summary>Behind the lock screen no program can use the clipboard.</summary>
    public bool Locked { get; private set; }

    internal nint Handle => _window.Handle;

    public WakeWatcher()
    {
        // a hidden top-level window: message-only windows do not receive broadcasts
        _window = new HwndSource(new HwndSourceParameters("Trey.Wake")
        {
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, not visible
            ExtendedWindowStyle = 0x80, // WS_EX_TOOLWINDOW
            Width = 0,
            Height = 0,
        });
        _window.AddHook(Hook);
        WTSRegisterSessionNotification(_window.Handle, 0 /* this session */);
        if (WTSQuerySessionInformationW(0, -1 /* this session */, 25 /* WTSSessionInfoEx */, out var info, out _))
        {
            // level, padding, session, connection, then 0 for locked and 1 for unlocked
            Locked = Marshal.ReadInt32(info, 16) == 0;
            WTSFreeMemory(info);
        }
        var display = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47"); // GUID_CONSOLE_DISPLAY_STATE
        _power = RegisterPowerSettingNotification(_window.Handle, in display, 0);
    }

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0218 /* WM_POWERBROADCAST */)
        {
            if (wParam is 0x12 or 0x7) Raise();
            else if (wParam == 0x8013 /* PBT_POWERSETTINGCHANGE */)
            {
                // GUID, data length, data; the only setting registered is the display state
                var state = Marshal.ReadByte(lParam, 20);
                // the first message only reports the state at registration
                if (state == 1 && _display is not (null or 1)) Raise();
                _display = state;
            }
        }
        else if (message == 0x02B1 /* WM_WTSSESSION_CHANGE */ && wParam is 0x7 /* lock */ or 0x8 /* unlock */)
        {
            Locked = wParam == 0x7;
            if (Locked) return 0;
            Unlocked?.Invoke();
            Raise();
        }
        return 0;
    }

    private void Raise()
    {
        var now = Environment.TickCount64;
        if (now - _last < 2000) return;
        _last = now;
        Woke?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Woke = Unlocked = null;
        WTSUnRegisterSessionNotification(_window.Handle);
        if (_power != 0) UnregisterPowerSettingNotification(_power);
        _window.Dispose();
    }

    [LibraryImport("wtsapi32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSRegisterSessionNotification(nint window, int flags);
    [LibraryImport("wtsapi32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSUnRegisterSessionNotification(nint window);
    [LibraryImport("wtsapi32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSQuerySessionInformationW(nint server, int session, int what, out nint info, out int size);
    [LibraryImport("wtsapi32")] private static partial void WTSFreeMemory(nint info);
    [LibraryImport("user32")] private static partial nint RegisterPowerSettingNotification(nint recipient, in Guid setting, int flags);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterPowerSettingNotification(nint handle);
}
