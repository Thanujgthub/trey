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
    bool registered, busy;
    public Func<bool>? CanPaste { get; set; }
    public Func<Task<Action?>>? Fetch { get; set; }

    public void RefreshPaste()
    {
        var wanted = !_disposed && !busy && On && CanPaste?.Invoke() == true;
        if (registered == wanted) return;
        if (wanted) registered = RegisterHotKey(_window.Handle, PasteId, 0x4002, 86);
        else if (_disposed || _window.IsDisposed) registered = false;
        else if (UnregisterHotKey(_window.Handle, PasteId)) registered = false;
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
        if (busy || _disposed) return;
        busy = true;
        RefreshPaste();
        var target = Target();
        var sequence = GetClipboardSequenceNumber();
        bool focusChanged = false;
        try
        {
            // shortcut: phone-vs-laptop clock recency is not compared without a protocol timestamp.
            bool skipFetch = target.Window == 0
                || SameProcessAsCaller(target.Window)
                || IsClipboardFormatAvailable(15 /* CF_HDROP */)
                || Down(16) || Down(18) || Down(91) || Down(92);

            Action? write = null;
            if (!skipFetch && CanPaste?.Invoke() == true && Fetch != null) write = await Fetch();
            if (_disposed || registered) return;
            if (target.Window != 0 && Target() != target)
            {
                focusChanged = true;
                return;
            }
            if (!skipFetch && sequence == GetClipboardSequenceNumber() && CanPaste?.Invoke() == true) write?.Invoke();
            if (!focusChanged) MediaControl.Paste();
        }
        finally
        {
            // Let the synthetic keystrokes pass before reclaiming the shortcut.
            await Task.Delay(80);
            busy = false;
            RefreshPaste();
        }
    }

    static bool SameProcessAsCaller(nint window) =>
        GetWindowThreadProcessId(window, out var pid) != 0 && pid == GetCurrentProcessId();

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsClipboardFormatAvailable(uint format);
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint hwnd, out uint lpdwProcessId);
    [LibraryImport("kernel32")] private static partial uint GetCurrentProcessId();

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
