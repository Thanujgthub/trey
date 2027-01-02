using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Trey.Shell;

public enum Hotkey { Send = 1, Photo, Toggle }

/// <summary>Alt+Shift+S, P and T in every app. Create on the UI thread, where Pressed comes, too.</summary>
public sealed partial class Hotkeys : IDisposable
{
    private static readonly (Hotkey Key, char Letter)[] All = [(Hotkey.Send, 'S'), (Hotkey.Photo, 'P'), (Hotkey.Toggle, 'T')];

    private readonly HwndSource _window = new(new HwndSourceParameters("Trey.Hotkeys") { ParentWindow = -3 /* HWND_MESSAGE */ });
    private bool _on, _disposed;

    public event Action<Hotkey>? Pressed;

    /// <summary>Letters of those that belong to another app: they are left to it.</summary>
    public string Taken { get; private set; } = "";

    public Hotkeys() => _window.AddHook(Hook);

    public bool On
    {
        get => _on;
        set
        {
            if (_on == value || _disposed) return;
            _on = value;
            Taken = "";
            foreach (var (key, letter) in All)
                if (!value) UnregisterHotKey(_window.Handle, (int)key);
                else if (!RegisterHotKey(_window.Handle, (int)key, 0x4005 /* Alt, Shift, no repeat */, letter)) Taken += letter;
            RefreshPaste();
        }
    }

    const int PasteId = 4;
    const uint ForegroundEvent = 0x0003, FocusEvent = 0x8005;
    bool registered, busy, pasting;
    readonly List<nint> hooks = [];
    WinEvent? watch; // kept alive for as long as the hooks are
    (uint Process, bool Reached) front;
    public Func<bool>? CanPaste { get; set; }
    public Func<Task<Action?>>? Fetch { get; set; }

    /// <summary>Ctrl+V is Trey's only while it can fetch something and then paste into the window in front. Everywhere else it is left to Windows.</summary>
    public void RefreshPaste()
    {
        var offered = !_disposed && On && CanPaste?.Invoke() == true;
        Watch(offered);
        // Not while Trey pastes, or it would catch its own keystrokes.
        var wanted = offered && !pasting && FrontReached();
        if (registered == wanted) return;
        if (wanted) registered = RegisterHotKey(_window.Handle, PasteId, 0x4002, 86);
        else if (_disposed || _window.IsDisposed) registered = false;
        else if (UnregisterHotKey(_window.Handle, PasteId)) registered = false;
    }

    void Watch(bool on)
    {
        if (on == hooks.Count > 0) return;
        if (on)
        {
            watch = OnFront;
            var callback = Marshal.GetFunctionPointerForDelegate(watch);
            foreach (var type in new[] { ForegroundEvent, FocusEvent })
                if (SetWinEventHook(type, type, 0, callback, 0, 0, 0 /* out of context */) is not 0 and var hook) hooks.Add(hook);
            return;
        }
        foreach (var hook in hooks) UnhookWinEvent(hook);
        hooks.Clear();
        front = default;
    }

    async void OnFront(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time)
    {
        RefreshPaste();
        if (type != ForegroundEvent) return;
        // This can arrive before GetForegroundWindow knows the new window.
        await Task.Delay(100);
        RefreshPaste();
    }

    bool FrontReached()
    {
        if (GetWindowThreadProcessId(GetForegroundWindow(), out var process) == 0) return false;
        // Focus moves often, and mostly within one app.
        if (front.Process != process) front = (process, Reaches(process));
        return front.Reached;
    }

    /// <summary>Another app that takes keystrokes from Trey: Windows drops those a normal process sends to one run as administrator.</summary>
    internal static bool Reaches(uint process)
    {
        if (process == GetCurrentProcessId()) return false;
        if (Environment.IsPrivilegedProcess) return true;
        var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, process);
        if (handle == 0) return false;
        nint token = 0;
        try
        {
            return OpenProcessToken(handle, 8 /* TOKEN_QUERY */, out token)
                && GetTokenInformation(token, 20 /* TokenElevation */, out var elevated, sizeof(int), out _) && elevated == 0;
        }
        finally
        {
            if (token != 0) CloseHandle(token);
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct GuiInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, Menu, Move, Caret;
        public int Left, Top, Right, Bottom;
    }

    static (nint Window, nint Control) Target()
    {
        var info = new GuiInfo { Size = Marshal.SizeOf<GuiInfo>() };
        return GetGUIThreadInfo(0, ref info) ? (info.Active, info.Focus) : default;
    }

    async void Paste()
    {
        // Pressed again while the phone is asked: one paste is on its way.
        if (busy || _disposed) return;
        if (!FrontReached())
        {
            // The window changed a moment ago and nobody told yet.
            RefreshPaste();
            if (!registered) MediaControl.Paste();
            return;
        }
        busy = true;
        var target = Target();
        var sequence = GetClipboardSequenceNumber();
        try
        {
            bool skipFetch = target.Window == 0
                || IsClipboardFormatAvailable(15 /* CF_HDROP */)
                || Down(16) || Down(18) || Down(91) || Down(92);

            Action? write = null;
            if (!skipFetch && CanPaste?.Invoke() == true && Fetch != null) write = await Fetch();
            if (_disposed || target.Window != 0 && Target() != target) return;
            pasting = true;
            RefreshPaste();
            if (registered) return;
            if (!skipFetch && sequence == GetClipboardSequenceNumber() && CanPaste?.Invoke() == true) write?.Invoke();
            MediaControl.Paste();
        }
        finally
        {
            // Let the synthetic keystrokes pass before reclaiming the shortcut.
            if (pasting) await Task.Delay(80);
            busy = pasting = false;
            RefreshPaste();
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void WinEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time);

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsClipboardFormatAvailable(uint format);
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint lpdwProcessId);
    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial nint SetWinEventHook(uint min, uint max, nint module, nint callback, uint process, uint thread, uint flags);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWinEvent(nint hook);
    [LibraryImport("kernel32")] private static partial uint GetCurrentProcessId();
    [LibraryImport("kernel32")] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("advapi32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenProcessToken(nint process, uint access, out nint token);
    [LibraryImport("advapi32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetTokenInformation(nint token, int kind, out int value, int size, out int needed);

    static bool Down(int key) => GetAsyncKeyState(key) < 0;
    [LibraryImport("user32")] private static partial short GetAsyncKeyState(int key);
    [LibraryImport("user32")] private static partial uint GetClipboardSequenceNumber();
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetGUIThreadInfo(uint thread, ref GuiInfo info);

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam == PasteId) Paste();
        else if (message == 0x0312 /* WM_HOTKEY */) Pressed?.Invoke((Hotkey)wParam);
        return 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        On = false;
        _disposed = true;
        RefreshPaste();
        Pressed = null;
        _window.Dispose();
    }

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterHotKey(nint window, int id);
}
