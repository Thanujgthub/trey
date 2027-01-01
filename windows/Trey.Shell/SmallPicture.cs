using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Trey.Shell;

public static class SmallPicture
{
    private const int LongestSide = 1600;

    /// <summary>A JPEG of at most 1600 pixels in a folder of its own under tempFolder. Only the pixels are taken over:
    /// where and with what it was taken stays behind. Null when it cannot be read as a picture. Not on the UI thread.</summary>
    public static string? Make(string path, string tempFolder)
    {
        try
        {
            var image = new FormatConvertedBitmap(Decode(File.ReadAllBytes(path), LongestSide), PixelFormats.Bgr24, null, 0);
            var stride = (image.PixelWidth * 3 + 3) & ~3;
            var pixels = new byte[stride * image.PixelHeight];
            image.CopyPixels(pixels, stride, 0);
            var jpeg = new JpegBitmapEncoder { QualityLevel = 85 };
            jpeg.Frames.Add(BitmapFrame.Create(BitmapSource.Create(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Bgr24, null, pixels, stride)));
            var target = Path.Combine(DataReader.NewFolder(tempFolder), Path.GetFileNameWithoutExtension(path) + ".jpg");
            using var file = File.Create(target);
            jpeg.Save(file);
            return target;
        }
        catch (Exception e) when (IsUnreadable(e)) { return null; }
    }

    internal static bool IsUnreadable(Exception e) =>
        e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ExternalException or OverflowException or ArgumentException or InvalidOperationException;

    /// <summary>Upright, and no larger than asked for.</summary>
    internal static BitmapSource Decode(byte[] bytes, int longest)
    {
        using var metaStream = new MemoryStream(bytes);
        var frame = BitmapFrame.Create(metaStream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        using var imageStream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = imageStream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Min(frame.PixelWidth, longest);
        else image.DecodePixelHeight = Math.Min(frame.PixelHeight, longest);
        image.EndInit();
        return Upright(frame, image);
    }

    // phone photos are often stored sideways with an EXIF orientation
    private static BitmapSource Upright(BitmapFrame frame, BitmapSource image)
    {
        object? orientation = null;
        try { orientation = (frame.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}"); }
        catch (NotSupportedException) { }
        var angle = orientation is ushort o ? o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 } : 0;
        return angle == 0 ? image : new TransformedBitmap(image, new RotateTransform(angle));
    }
}
