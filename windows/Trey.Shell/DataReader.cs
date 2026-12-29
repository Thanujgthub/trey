using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Trey.Shell;

public static class DataReader
{
    private const string Descriptor = "FileGroupDescriptorW";
    private const string Url = "UniformResourceLocatorW";
    private static readonly string DibV5 = DataFormats.GetDataFormat(17 /* CF_DIBV5 */).Name;
    private static readonly string[] ImageFormats = ["PNG", DibV5, DataFormats.Dib, DataFormats.Bitmap];
    private static readonly ConditionalWeakTable<IDataObject, object> Peeked = [];

    /// <summary>Cheap look while the pointer is moving: which formats there are, never what is in them.</summary>
    public static DropPeek Peek(IDataObject data)
    {
        if (Peeked.TryGetValue(data, out var cached)) return (DropPeek)cached;
        DropPeek peek = default;
        try { peek = Look(data); }
        catch (Exception) { /* the source app's data object is not ours to trust */ }
        Peeked.AddOrUpdate(data, peek);
        return peek;
    }

    private static DropPeek Look(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop)) return new(true, 0, null, false);
        // A link drag also offers a .url "file", and a picture out of a browser also its address. Only their content would tell them apart.
        if (data.GetDataPresent(Descriptor)) return new(true, 1, null, false, IsLink: data.GetDataPresent(Url));
        if (ImageFormats.Any(f => data.GetDataPresent(f))) return new(true, 1, null, false);
        if (data.GetDataPresent(Url)) return new(true, 1, null, true, IsLink: true);
        if (data.GetDataPresent(DataFormats.UnicodeText) || data.GetDataPresent(DataFormats.Text)) return new(true, 1, null, true);
        return default;
    }

    /// <summary>For a drop: takes at once what the source app may clear away when the drop is over. Files that stay where they are
    /// are only looked at later: a network drive can take its time.</summary>
    public static Task<Incoming> Take(IDataObject data, string tempFolder)
    {
        try
        {
            if (!data.GetDataPresent(Descriptor) && data.GetDataPresent(DataFormats.FileDrop)
                && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } all && !all.Any(IsVolatile))
                return Task.Run(() => Keep(all, tempFolder));
        }
        catch (Exception) { /* Read says what there is */ }
        return Task.FromResult(Read(data, tempFolder));
    }

    /// <summary>Full read. Things without a path (browser images, mail attachments, bitmaps) are written to tempFolder first.</summary>
    public static Incoming Read(IDataObject data, string tempFolder)
    {
        var skipped = 0;
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } all)
            {
                var kept = Keep(all, tempFolder);
                if (!kept.IsEmpty) return kept;
                skipped = kept.Skipped;
            }

            if (data.GetDataPresent(Descriptor) && VirtualFiles.List(data) is { } list
                && !(data.GetDataPresent(Url) && VirtualFiles.IsOnlyLinks(list)))
            {
                var (files, lost) = VirtualFiles.Extract(data, list, tempFolder);
                if (files.Count > 0) return new(files, null, Skipped: lost);
                skipped = Math.Max(skipped, lost);
            }

            // Copied cells also come as a picture of themselves; the text is what is wanted.
            var cells = data.GetDataPresent("Csv") || data.GetDataPresent("XML Spreadsheet");
            if (!(cells && data.GetDataPresent(DataFormats.UnicodeText)) && Picture(data) is { } png)
            {
                var name = "Image " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture) + ".png";
                var path = Path.Combine(NewFolder(tempFolder), name);
                File.WriteAllBytes(path, png);
                return new([path], null);
            }

            string? text = null;
            if (data.GetDataPresent(Url) && Bytes(data, Url) is { } url)
                text = Encoding.Unicode.GetString(url).Split('\0')[0].Trim();
            if (string.IsNullOrEmpty(text) && data.GetDataPresent(DataFormats.UnicodeText))
                text = data.GetData(DataFormats.UnicodeText) as string;
            if (string.IsNullOrEmpty(text) && data.GetDataPresent(DataFormats.Text))
                text = data.GetData(DataFormats.Text) as string;
            return string.IsNullOrEmpty(text) ? Incoming.Nothing with { Skipped = skipped } : new([], text, IsPrivate(data) || ClipboardWatcher.IsKnownSecret(text));
        }
        catch (Exception) { return Incoming.Nothing with { Skipped = skipped }; }
    }

    /// <summary>Same for whatever is on the clipboard now.</summary>
    public static Incoming ReadClipboard(string tempFolder)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Clipboard.GetDataObject() is not { } data) break;
                var result = Read(data, tempFolder);
                // Read turns "another app holds the clipboard" into Nothing, so content that gave nothing is tried again
                if (!result.IsEmpty || result.Skipped > 0 || data.GetFormats().Length == 0) return result;
            }
            catch (ExternalException) { }
            Thread.Sleep(30);
        }
        return Incoming.Nothing;
    }

    /// <summary>How password managers mark what must not be seen or kept.</summary>
    internal const string Unwatched = "ExcludeClipboardContentFromMonitorProcessing", Ignore = "Clipboard Viewer Ignore",
        History = "CanIncludeInClipboardHistory", Cloud = "CanUploadToCloudClipboard";

    private static bool IsPrivate(IDataObject data) =>
        data.GetDataPresent(Unwatched) || data.GetDataPresent(Ignore)
        || new[] { History, Cloud }.Any(f => data.GetDataPresent(f) && Bytes(data, f) is { Length: >= 4 } b && BitConverter.ToInt32(b, 0) == 0);

    private static byte[]? Bytes(IDataObject data, string format) => data.GetData(format, false) switch
    {
        MemoryStream m => m.ToArray(),
        byte[] b => b,
        _ => null,
    };

    internal static string NewFolder(string tempFolder) =>
        Directory.CreateDirectory(Path.Combine(tempFolder, Path.GetRandomFileName())).FullName;

    internal static string Unused(string path)
    {
        var result = path;
        for (var n = 2; File.Exists(result) || Directory.Exists(result); n++)
            result = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}");
        return result;
    }

    // ---- files in temp folders of the source app ----

    private static bool IsUnder(string path, string folder) =>
        folder.Length > 0 && path.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + '\\', StringComparison.OrdinalIgnoreCase);

    private static bool IsVolatile(string path)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var full = Path.GetFullPath(path);
        return new[]
        {
            Path.GetTempPath(),
            Path.Combine(local, "Temp"),
            Path.Combine(local, @"Microsoft\Windows\INetCache"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"),
        }.Any(f => IsUnder(full, f));
    }

    private static Incoming Keep(string[] paths, string tempFolder)
    {
        string? folder = null;
        var kept = new List<string>();
        foreach (var path in paths)
        {
            var isFolder = Directory.Exists(path);
            if (!isFolder && !File.Exists(path)) continue;
            if (!IsVolatile(path) || IsUnder(Path.GetFullPath(path), tempFolder))
            {
                kept.Add(path);
                continue;
            }
            var target = "";
            try
            {
                folder ??= NewFolder(tempFolder);
                target = Unused(Path.Combine(folder, Path.GetFileName(Path.TrimEndingDirectorySeparator(path))));
                if (isFolder) CopyFolder(new DirectoryInfo(path), target);
                else File.Copy(path, target);
                kept.Add(target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Discard(target); }
        }
        return new(kept, null, Skipped: paths.Length - kept.Count);
    }

    /// <summary>Half a file is worse than none.</summary>
    internal static void Discard(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else if (path.Length > 0) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the temp folder is cleaned anyway */ }
    }

    private static void CopyFolder(DirectoryInfo from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in from.EnumerateFiles()) file.CopyTo(Path.Combine(to, file.Name));
        foreach (var sub in from.EnumerateDirectories())
            if (sub.LinkTarget is null) CopyFolder(sub, Path.Combine(to, sub.Name));
    }

    // ---- pictures ----

    private static byte[]? Picture(IDataObject data)
    {
        if (data.GetDataPresent("PNG") && Bytes(data, "PNG") is { Length: > 8 } png && png[1] == 'P') return png;
        BitmapSource? image = null;
        foreach (var format in new[] { DibV5, DataFormats.Dib })
            if (image is null && data.GetDataPresent(format) && Bytes(data, format) is { } dib)
                image = FromDib(dib);
        if (image is null && data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
            image = DropEmptyAlpha(bitmap);
        if (image is null) return null;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    // CF_BITMAP often carries an alpha channel that is all zero, which would save as an invisible picture
    private static BitmapSource DropEmptyAlpha(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        return Bgra(pixels, converted.PixelWidth, converted.PixelHeight);
    }

    private static BitmapSource Bgra(byte[] pixels, int width, int height)
    {
        var hasAlpha = false;
        for (var i = 3; i < pixels.Length && !hasAlpha; i += 4) hasAlpha = pixels[i] != 0;
        return BitmapSource.Create(width, height, 96, 96, hasAlpha ? PixelFormats.Bgra32 : PixelFormats.Bgr32, null, pixels, width * 4);
    }

    /// <summary>Where the pixels of a bitmap without a file header start. 0 when it is none.</summary>
    internal static int PixelsAt(ReadOnlySpan<byte> dib)
    {
        if (dib.Length < 40) return 0;
        int header = BitConverter.ToInt32(dib), width = BitConverter.ToInt32(dib[4..]), height = BitConverter.ToInt32(dib[8..]);
        int bits = BitConverter.ToUInt16(dib[14..]), compression = BitConverter.ToInt32(dib[16..]), used = BitConverter.ToInt32(dib[32..]);
        if (header < 40 || header > dib.Length || width <= 0 || height == 0 || height == int.MinValue) return 0;
        var stride = ((long)width * bits + 31) / 32 * 4;
        long offset = header + (compression == 3 && header == 40 ? 12 : 0) + 4L * (used != 0 ? used : bits <= 8 ? 1 << bits : 0);
        // some V5 producers repeat the three colour masks after the header
        if (compression == 3 && header > 40 && dib.Length - offset - stride * Math.Abs(height) == 12) offset += 12;
        return offset < header || offset > dib.Length ? 0 : (int)offset;
    }

    internal static BitmapSource? FromDib(byte[] dib)
    {
        var offset = PixelsAt(dib);
        if (offset == 0) return null;
        int width = BitConverter.ToInt32(dib, 4), height = BitConverter.ToInt32(dib, 8);
        int bits = BitConverter.ToUInt16(dib, 14), compression = BitConverter.ToInt32(dib, 16);
        var rows = Math.Abs(height);
        var stride = ((long)width * bits + 31) / 32 * 4;

        var standardMasks = compression == 0 || (compression == 3 && dib.Length >= 52
            && BitConverter.ToUInt32(dib, 40) == 0xFF0000 && BitConverter.ToUInt32(dib, 44) == 0xFF00 && BitConverter.ToUInt32(dib, 48) == 0xFF);
        if (bits == 32 && standardMasks)
        {
            if (stride * rows > dib.Length - offset) return null;
            var pixels = new byte[stride * rows];
            for (var y = 0; y < rows; y++)
                Array.Copy(dib, offset + stride * (height > 0 ? rows - 1 - y : y), pixels, stride * y, stride);
            return Bgra(pixels, width, rows);
        }

        // everything else: put a BMP file header in front and let WIC decode it
        var bmp = new byte[14 + dib.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
        BitConverter.GetBytes(14 + offset).CopyTo(bmp, 10);
        dib.CopyTo(bmp, 14);
        return BitmapFrame.Create(new MemoryStream(bmp), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }
}
