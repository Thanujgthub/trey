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
        }
    }

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 /* WM_HOTKEY */) Pressed?.Invoke((Hotkey)wParam);
        return 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        On = false;
        _disposed = true;
        Pressed = null;
        _window.Dispose();
    }

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnregisterHotKey(nint window, int id);
}
