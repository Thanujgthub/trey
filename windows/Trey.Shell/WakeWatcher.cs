using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Trey.Shell;

/// <summary>Resume from sleep, unlock, the owner coming back, or a phone on the cable. Create on the UI thread.</summary>
public sealed partial class WakeWatcher : IDisposable
{
    private readonly HwndSource _window;
    private readonly nint _power, _devices;
    // Resuming is told before Wi-Fi is back.
    private readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromSeconds(2.2) };
    // Right after signing in the service that tells about locking may not run yet.
    private readonly DispatcherTimer _retry = new() { Interval = TimeSpan.FromSeconds(2) };
    private int? _display;
    private long _last = long.MinValue / 2;
    private bool _disposed;

    public event Action? Woke;

    /// <summary>With what it was at that moment: by the time it is handled it may have changed again.</summary>
    public event Action<bool>? LockChanged;

    /// <summary>Behind the lock screen no program can use the clipboard.</summary>
    public bool Locked { get; private set; }

    internal nint Handle => _window.Handle;

    public unsafe WakeWatcher()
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
        _later.Tick += (_, _) => { _later.Stop(); Woke?.Invoke(); };
        _retry.Tick += (_, _) =>
        {
            if (!WTSRegisterSessionNotification(_window.Handle, 0)) return;
            _retry.Stop();
            SetLocked(Ask());
        };
        if (!WTSRegisterSessionNotification(_window.Handle, 0 /* this session */)) _retry.Start();
        Locked = Ask();
        var usb = new DeviceFilter { Size = sizeof(DeviceFilter), Type = 5 /* interface */, Kind = new Guid("f72fe0d4-cbcb-407d-8814-9ed673d0dd6b") /* adb */ };
        _devices = RegisterDeviceNotification(_window.Handle, in usb, 0 /* to a window */);
        var display = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47"); // GUID_CONSOLE_DISPLAY_STATE
        _power = RegisterPowerSettingNotification(_window.Handle, in display, 0);
    }

    /// <summary>What Windows says now; what was known when it does not.</summary>
    private bool Ask()
    {
        if (!WTSQuerySessionInformationW(0, -1 /* this session */, 25 /* WTSSessionInfoEx */, out var info, out _)) return Locked;
        // level, padding, session, connection, then 0 for locked and 1 for unlocked
        var locked = Marshal.ReadInt32(info, 16) == 0;
        WTSFreeMemory(info);
        return locked;
    }

    private void SetLocked(bool locked)
    {
        if (Locked == locked) return;
        Locked = locked;
        LockChanged?.Invoke(locked);
    }

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0218 /* WM_POWERBROADCAST */)
        {
            if (wParam is 0x12 /* PBT_APMRESUMEAUTOMATIC */ or 0x7) Raise();
            if (wParam == 0x12)
            {
                _later.Stop();
                _later.Start();
            }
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
            SetLocked(wParam == 0x7);
            if (!Locked) Raise();
        }
        // Only the devices asked for above come as arrived and removed with a description.
        else if (message == 0x0219 /* WM_DEVICECHANGE */ && wParam is 0x8000 or 0x8004 && lParam != 0) Raise();
        return 0;
    }

    private void Raise()
    {
        var now = Environment.TickCount64;
        if (now - _last < 400) return;
        _last = now;
        Woke?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Woke = null;
        LockChanged = null;
        _later.Stop();
        _retry.Stop();
        if (_devices != 0) UnregisterDeviceNotification(_devices);
        WTSUnRegisterSessionNotification(_window.Handle);
        if (_power != 0) UnregisterPowerSettingNotification(_power);
        _window.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceFilter { public int Size, Type, Reserved; public Guid Kind; public int Name; }

    [LibraryImport("user32", EntryPoint = "RegisterDeviceNotificationW")] private static partial nint RegisterDeviceNotification(nint recipient, in DeviceFilter filter, int flags);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterDeviceNotification(nint handle);
    [LibraryImport("wtsapi32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSRegisterSessionNotification(nint window, int flags);
    [LibraryImport("wtsapi32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSUnRegisterSessionNotification(nint window);
    [LibraryImport("wtsapi32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSQuerySessionInformationW(nint server, int session, int what, out nint info, out int size);
    [LibraryImport("wtsapi32")] private static partial void WTSFreeMemory(nint info);
    [LibraryImport("user32")] private static partial nint RegisterPowerSettingNotification(nint recipient, in Guid setting, int flags);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterPowerSettingNotification(nint handle);
}
