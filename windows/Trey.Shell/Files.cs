using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Trey.Shell;

public static partial class Files
{
    // these came from another device, so they are shown and never run
    private static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".lnk", ".scr", ".com", ".reg", ".hta",
        ".pif", ".cpl", ".msc", ".msp", ".vbe", ".jse", ".wsf", ".wsh", ".psm1", ".jar", ".py", ".pyw", ".sh",
        ".msix", ".msixbundle", ".appx", ".appxbundle", ".appinstaller", ".application", ".appref-ms",
        ".url", ".scf", ".settingcontent-ms", ".chm", ".inf",
    };

    public static void Open(string pathOrLink)
    {
        if (Uri.TryCreate(pathOrLink, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            Launch(uri.AbsoluteUri);
        else if (File.Exists(pathOrLink))
        {
            var path = Path.GetFullPath(pathOrLink); // also drops trailing dots and spaces that would hide the extension
            if (IsSafeToOpen(path)) Launch(path);
            else ShowInFolder(path);
        }
        // the closing backslash keeps Windows from looking for a program of that name
        else if (Directory.Exists(pathOrLink)) Launch(Path.TrimEndingDirectorySeparator(Path.GetFullPath(pathOrLink)) + '\\');
    }

    // a colon after the drive names an alternate stream, which also disguises the extension
    internal static bool IsSafeToOpen(string fullPath) =>
        !Runnable.Contains(Path.GetExtension(fullPath)) && !AssocIsDangerous(Path.GetExtension(fullPath)) && fullPath.IndexOf(':', Path.GetPathRoot(fullPath)!.Length) < 0;

    private static void Launch(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException) { /* Windows has already told the user, or it is gone */ }
    }

    public static void ShowInFolder(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        if (SHParseDisplayName(Path.GetFullPath(path), 0, out var item, 0, out _) < 0) return;
        try { Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, 0, 0)); }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { }
        finally { Marshal.FreeCoTaskMem(item); }
    }

    /// <summary>Explorer's own thumbnail. Frozen, usable from any thread. Null when there is none.</summary>
    public static BitmapSource? Thumbnail(string path, int pixels)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return null;
        IShellItemImageFactory? factory = null;
        nint bitmap = 0;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(Path.GetFullPath(path), 0, ref iid, out factory));
            if (factory.GetImage(new Size { Width = pixels, Height = pixels }, 8 /* thumbnail only */, out bitmap) < 0) return null;
            return Copy(bitmap);
        }
        catch (Exception e) when (e is ExternalException or IOException or UnauthorizedAccessException or ArgumentException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (bitmap != 0) Native.DeleteObject(bitmap);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    private static unsafe BitmapSource? Copy(nint bitmap)
    {
        BitmapHeader header;
        if (GetObject(bitmap, sizeof(BitmapHeader), &header) == 0 || header.Width <= 0 || header.Height == 0) return null;
        int width = header.Width, height = Math.Abs(header.Height);
        // asking for a top-down copy makes GDI sort out the orientation
        var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        var pixels = new byte[width * height * 4];
        var screen = GetDC(0);
        try
        {
            fixed (byte* p = pixels)
                if (GetDIBits(screen, bitmap, 0, (uint)height, p, &info, 0) == 0) return null;
        }
        finally { ReleaseDC(0, screen); }

        var hasAlpha = false;
        for (var i = 3; i < pixels.Length && !hasAlpha; i += 4) hasAlpha = pixels[i] != 0;
        var result = BitmapSource.Create(width, height, 96, 96, hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, pixels, width * 4);
        result.Freeze();
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader { public int Type, Width, Height, WidthBytes; public short Planes, Bits; public nint Data; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, ImageSize, XPels, YPels, Used, Important;
        public int Mask0, Mask1, Mask2; // room for the colour table GDI may write
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, int flags, out nint bitmap);
    }

    /// <summary>Windows' own list, longer with every update.</summary>
    [LibraryImport("shlwapi", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssocIsDangerous(string extension);

    [DllImport("shell32", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, ref Guid iid, out IShellItemImageFactory item);

    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHParseDisplayName(string name, nint context, out nint item, uint attributes, out uint found);

    [LibraryImport("shell32")] private static partial int SHOpenFolderAndSelectItems(nint folder, uint count, nint items, uint flags);
    [LibraryImport("gdi32", EntryPoint = "GetObjectW")] private static unsafe partial int GetObject(nint handle, int size, BitmapHeader* header);
    [LibraryImport("gdi32")] private static unsafe partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, byte* bits, BitmapInfo* info, uint usage);
    [LibraryImport("user32")] private static partial nint GetDC(nint window);
    [LibraryImport("user32")] private static partial int ReleaseDC(nint window, nint dc);
}
