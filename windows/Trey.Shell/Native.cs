using System.Runtime.InteropServices;

namespace Trey.Shell;

internal static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [LibraryImport("user32", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint RegisterClipboardFormat(string name);

    [LibraryImport("kernel32")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32")] public static partial nint GlobalFree(nint handle);
    [LibraryImport("kernel32")] public static partial nint GlobalLock(nint handle);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool GlobalUnlock(nint handle);
    [LibraryImport("kernel32")] public static partial nuint GlobalSize(nint handle);

    [LibraryImport("gdi32")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool DeleteObject(nint handle);

    /// <summary>On a thread of its own that OLE and the shell can be used from.</summary>
    public static Task<T> Sta<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    public static nint GlobalFrom(byte[] bytes)
    {
        nint handle = GlobalAlloc(2 /* GMEM_MOVEABLE */, (nuint)bytes.Length);
        if (handle == 0) throw new OutOfMemoryException();
        Marshal.Copy(bytes, 0, GlobalLock(handle), bytes.Length);
        GlobalUnlock(handle);
        return handle;
    }

    public static byte[] FromGlobal(nint handle)
    {
        var bytes = new byte[checked((int)GlobalSize(handle))];
        nint p = GlobalLock(handle);
        if (p == 0) return [];
        Marshal.Copy(p, bytes, 0, bytes.Length);
        GlobalUnlock(handle);
        return bytes;
    }
}
