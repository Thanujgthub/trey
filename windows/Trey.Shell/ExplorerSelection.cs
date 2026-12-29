using System.IO;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;

namespace Trey.Shell;

/// <summary>What is selected in the Explorer window in front.</summary>
public static partial class ExplorerSelection
{
    /// <summary>Empty when Explorer is not in front or nothing is selected in it. Explorer answers from its own process, so not on the UI thread.</summary>
    public static Task<(IReadOnlyList<string> Files, bool InExplorer)> Read()
    {
        var front = GetForegroundWindow();
        var kind = ClassName(front);
        bool inExplorer = kind is "CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW";
        if (!inExplorer) return Task.FromResult<(IReadOnlyList<string>, bool)>(([], false));
        return Native.Sta<(IReadOnlyList<string>, bool)>(() =>
        {
            try { return (Selected(front, kind), true); }
            catch (Exception e) when (e is COMException or RuntimeBinderException or InvalidCastException or UnauthorizedAccessException) { return ([], true); }
        });
    }

    private static unsafe string ClassName(nint window)
    {
        if (window == 0) return "";
        char* buffer = stackalloc char[64];
        int length = GetClassName(window, buffer, 64);
        return length > 0 ? new string(buffer, 0, length) : "";
    }

    private static List<string> Selected(nint front, string kind)
    {
        if (Type.GetTypeFromProgID("Shell.Application") is not { } type) return [];
        dynamic shell = Activator.CreateInstance(type)!;
        if (kind is "Progman" or "WorkerW")
        {
            object loc = 0, root = 0;
            int hwnd = 0;
            dynamic? desktop = shell.Windows().FindWindowSW(ref loc, ref root, 8 /* SWC_DESKTOP */, out hwnd, 1 /* SWFO_NEEDDISPATCH */);
            if (desktop is null) return [];
            var desktopPaths = new List<string>();
            foreach (dynamic item in desktop.Document.SelectedItems())
                if (item.Path is string path && (File.Exists(path) || Directory.Exists(path))) desktopPaths.Add(path);
            return desktopPaths;
        }
        // Every tab is a window of its own to the shell; the one that is shown comes first among its children.
        var tab = FindWindowEx(front, 0, "ShellTabWindowClass", null);
        foreach (dynamic? window in shell.Windows())
        {
            // a window that is just closing
            if (window is null) continue;
            if ((nint)(long)window.HWND != front || tab != 0 && Tab(window) != tab) continue;
            var paths = new List<string>();
            foreach (dynamic item in window!.Document.SelectedItems())
                if (item.Path is string path && (File.Exists(path) || Directory.Exists(path))) paths.Add(path);
            return paths;
        }
        return [];
    }

    private static nint Tab(object window)
    {
        Guid service = new("4C96BE40-915C-11CF-99D3-00AA004AE837") /* SID_STopLevelBrowser */, ole = typeof(IOleWindow).GUID;
        ((IServiceProvider)window).QueryService(ref service, ref ole, out var browser);
        ((IOleWindow)browser).GetWindow(out var handle);
        return handle;
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        void QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object found);
    }

    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow
    {
        void GetWindow(out nint handle);
    }

    [LibraryImport("user32")] private static partial nint GetForegroundWindow();
    [LibraryImport("user32", EntryPoint = "GetClassNameW")]
    private static unsafe partial int GetClassName(nint window, char* name, int max);
    [LibraryImport("user32", EntryPoint = "FindWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowEx(nint parent, nint after, string kind, string? title);
}
