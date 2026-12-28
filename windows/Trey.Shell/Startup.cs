using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;

namespace Trey.Shell;

public static class Startup
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Current user's Run key. Command line: "exe" --background.</summary>
    public static void SetAutostart(bool on)
    {
        // Task Manager's on/off switch lives in Explorer\StartupApproved\Run. It is the user's: never written here.
        using var key = Registry.CurrentUser.CreateSubKey(Run);
        if (on) key.SetValue("Trey", $"\"{Environment.ProcessPath}\" --background");
        else key.DeleteValue("Trey", false);
    }

    /// <summary>Explorer, right click, Send to, Trey.</summary>
    public static void EnsureSendTo() => EnsureSendTo(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "Trey.lnk"),
        Environment.ProcessPath!);

    /// <summary>Trey in the Start menu.</summary>
    public static void EnsureStartMenu() => EnsureSendTo(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Trey.lnk"),
        Environment.ProcessPath!);

    internal static void EnsureSendTo(string link, string exe)
    {
        object shell = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
        try
        {
            var shortcut = (IShellLinkW)shell;
            var file = (IPersistFile)shell;
            if (File.Exists(link))
            {
                try
                {
                    file.Load(link, 0);
                    var path = new char[1024];
                    shortcut.GetPath(path, path.Length, 0, 4 /* raw path */);
                    if (new string(path).Split('\0')[0].Equals(exe, StringComparison.OrdinalIgnoreCase)) return;
                }
                catch (Exception e) when (e is COMException or IOException) { /* broken shortcut: write it again */ }
            }
            shortcut.SetPath(exe);
            shortcut.SetWorkingDirectory(Path.GetDirectoryName(exe)!);
            file.Save(link, true);
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException)
        {
            // a missing menu entry is no reason to stop the app
        }
        finally { Marshal.ReleaseComObject(shell); }
    }

    // vtable order matters; only GetPath, SetPath and SetWorkingDirectory are called
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U2)] char[] path, int max, nint findData, uint flags);
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory();
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        void GetIconLocation();
        void SetIconLocation();
        void SetRelativePath();
        void Resolve();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
