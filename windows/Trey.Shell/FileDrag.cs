using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Trey.Shell;

public static partial class FileDrag
{
    private const int CopyEffect = 1, Dropped = 0x00040100;

    /// <summary>System drag of real files into any app. Copy only, never move. Returns after the drop or cancel; true when something took them.</summary>
    public static bool Start(DependencyObject source, IReadOnlyList<string> paths, BitmapSource? picture)
    {
        var existing = paths.Where(p => File.Exists(p) || Directory.Exists(p)).Select(Path.GetFullPath).ToArray();
        if (existing.Length == 0) return false;
        var data = CreateData(existing);
        try
        {
            if (picture is not null) SetPicture(data, picture);
            var window = (PresentationSource.FromDependencyObject(source) as HwndSource)?.Handle ?? 0;
            System.Windows.Input.Mouse.Capture(null);
            var result = SHDoDragDrop(window, data, 0, CopyEffect, out var effect);
            return result == Dropped && effect != 0;
        }
        finally { Marshal.ReleaseComObject(data); }
    }

    /// <summary>A shell data object, because the drag picture helper has to store its own formats in it.</summary>
    internal static ComData CreateData(string[] paths)
    {
        var iid = typeof(ComData).GUID;
        Marshal.ThrowExceptionForHR(SHCreateDataObject(0, 0, 0, 0, ref iid, out var data));
        // DROPFILES: offset of the list, point, non-client flag, wide flag, then the double-null list
        var list = Encoding.Unicode.GetBytes(string.Join('\0', paths) + "\0\0");
        var drop = new byte[20 + list.Length];
        drop[0] = 20;
        drop[16] = 1;
        list.CopyTo(drop, 20);
        Set(data, 15 /* CF_HDROP */, drop);
        Set(data, (short)Native.RegisterClipboardFormat("Preferred DropEffect"), BitConverter.GetBytes(CopyEffect));
        return data;
    }

    private static void Set(ComData data, short format, byte[] bytes)
    {
        var etc = new FORMATETC { cfFormat = format, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        var medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = Native.GlobalFrom(bytes) };
        data.SetData(ref etc, ref medium, true);
    }

    /// <summary>False when the shell refused; the drag then has no picture.</summary>
    internal static bool SetPicture(ComData data, BitmapSource picture)
    {
        nint bitmap = 0;
        object? helper = null;
        try
        {
            var scale = Math.Min(1.0, 128.0 / Math.Max(picture.PixelWidth, picture.PixelHeight));
            var width = Math.Max(1, (int)(picture.PixelWidth * scale));
            var height = Math.Max(1, (int)(picture.PixelHeight * scale));
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen())
            {
                draw.PushOpacity(0.85);
                draw.PushClip(new RectangleGeometry(new Rect(0, 0, width, height), 8, 8));
                draw.DrawImage(picture, new Rect(0, 0, width, height));
            }
            var render = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            render.Render(visual);
            var pixels = new byte[width * height * 4];
            render.CopyPixels(pixels, width * 4, 0);

            var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
            bitmap = CreateDIBSection(0, in info, 0, out var bits, 0, 0);
            if (bitmap == 0) return false;
            Marshal.Copy(pixels, 0, bits, pixels.Length);

            helper = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("4657278A-411B-11d2-839A-00C04FD918D0"))!);
            var image = new DragImage { Width = width, Height = height, X = width / 2, Y = height / 2, Bitmap = bitmap, ColorKey = 0xFFFFFFFF };
            var ok = ((IDragSourceHelper)helper!).InitializeFromBitmap(ref image, data) >= 0;
            if (ok) bitmap = 0; // the helper owns it now
            return ok;
        }
        catch (Exception e) when (e is ExternalException or ArgumentException or InvalidCastException or OverflowException)
        {
            return false;
        }
        finally
        {
            if (bitmap != 0) Native.DeleteObject(bitmap);
            if (helper is not null) Marshal.ReleaseComObject(helper);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DragImage { public int Width, Height, X, Y; public nint Bitmap; public uint ColorKey; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, ImageSize, XPels, YPels, Used, Important;
    }

    [ComImport, Guid("DE5BF786-477A-11d2-839D-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDragSourceHelper
    {
        [PreserveSig] int InitializeFromBitmap(ref DragImage image, ComData data);
    }

    [LibraryImport("gdi32")]
    private static partial nint CreateDIBSection(nint dc, in BitmapInfo info, uint usage, out nint bits, nint section, uint offset);

    [DllImport("shell32")]
    private static extern int SHCreateDataObject(nint folder, uint count, nint items, nint inner, ref Guid iid, out ComData data);

    [DllImport("shell32")]
    private static extern int SHDoDragDrop(nint window, ComData data, nint dropSource, int allowed, out int effect);
}
