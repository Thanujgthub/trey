using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Trey.Shell;

/// <summary>Create on the UI thread.</summary>
public sealed partial class ClipboardWatcher : IDisposable
{
    private const string Own = "Trey.OwnWrite";
    private const uint UnicodeText = 13, Bitmap = 2, Dib = 8, HDrop = 15;
    // More text than the phone takes is not even read.
    private const nuint Largest = 2_100_000;
    // A 50-megapixel photo would take 200 MB as a picture. Whoever wants every pixel pastes the file that goes along.
    private const int LongestSide = 4096;

    private readonly HwndSource _window;
    private readonly uint _own = Format(Own), _png = Format("PNG"), _virtual = Format("FileGroupDescriptorW"),
        _exclude = Format(DataReader.Unwatched), _ignore = Format(DataReader.Ignore),
        _history = Format(DataReader.History), _cloud = Format(DataReader.Cloud);
    private uint _ownSequence, _seen;
    private bool _disposed;

    /// <summary>Plain text was copied by the owner. Not raised for our own writes or for content marked private (password managers).</summary>
    public event Action<string>? TextCopied;

    public ClipboardWatcher()
    {
        _window = new HwndSource(new HwndSourceParameters("Trey.Clipboard") { ParentWindow = -3 /* HWND_MESSAGE */ });
        _window.AddHook(Hook);
        _seen = GetClipboardSequenceNumber();
        AddClipboardFormatListener(_window.Handle);
    }

    /// <summary>False when another app would not let go of the clipboard. A secret stays out of Windows' clipboard history.</summary>
    public bool SetText(string text, bool secret = false)
    {
        if (!Put(Data(text, secret))) return false;
        _ownSequence = GetClipboardSequenceNumber();
        return true;
    }

    /// <summary>On a thread of its own: decoding a large photo and handing it over takes long enough to be seen.</summary>
    public static void SetFiles(IReadOnlyList<string> paths)
    {
        var existing = paths.Where(p => File.Exists(p) || Directory.Exists(p)).Select(Path.GetFullPath).ToArray();
        if (existing.Length == 0) return;
        var thread = new Thread(() => Put(Data(existing)));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    internal static DataObject Data(string text, bool secret)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        if (secret)
            foreach (var format in new[] { DataReader.Unwatched, DataReader.History, DataReader.Cloud }) data.SetData(format, new MemoryStream(new byte[4]));
        return data;
    }

    internal static DataObject Data(string[] files)
    {
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, files);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1 /* copy */)));
        if (files.Length == 1) AddPicture(data, files[0]);
        return data;
    }

    private static void AddPicture(DataObject data, string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff" or ".heic")) return;
        try
        {
            var bytes = File.ReadAllBytes(path);
            var frame = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = new MemoryStream(bytes);
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Min(frame.PixelWidth, LongestSide);
            else image.DecodePixelHeight = Math.Min(frame.PixelHeight, LongestSide);
            image.EndInit();
            data.SetImage(Upright(frame, image));
            if (ext == ".png") data.SetData("PNG", new MemoryStream(bytes));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ExternalException or OverflowException or ArgumentException)
        {
            // no codec or broken picture: the file itself is still on the clipboard
        }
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

    private static bool Put(DataObject data)
    {
        data.SetData(Own, new MemoryStream([1]));
        try
        {
            Clipboard.SetDataObject(data, true);
            return true;
        }
        catch (ExternalException) { return false; /* another app held the clipboard through all of WPF's retries */ }
    }

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x031D /* WM_CLIPBOARDUPDATE */) Look();
        return 0;
    }

    private async void Look()
    {
        var sequence = GetClipboardSequenceNumber();
        if (sequence == _ownSequence || sequence == _seen) return;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            // a newer change has its own message
            if (_disposed || GetClipboardSequenceNumber() != sequence) return;
            if (OpenClipboard(_window.Handle))
            {
                string? text;
                try { text = PlainText(); }
                finally { CloseClipboard(); }
                _seen = sequence;
                if (text is not null) TextCopied?.Invoke(text);
                return;
            }
            await Task.Delay(30);
        }
    }

    /// <summary>The clipboard must be open. Null unless it is public text that is the main content.</summary>
    private string? PlainText()
    {
        if (Has(_own) || Has(_exclude) || Has(_ignore) || IsZero(_history) || IsZero(_cloud)) return null;
        if (Has(HDrop) || Has(_virtual) || !Has(UnicodeText)) return null;
        var handle = GetClipboardData(UnicodeText);
        if (handle == 0 || Native.GlobalSize(handle) > Largest) return null;
        var chars = System.Text.Encoding.Unicode.GetString(Native.FromGlobal(handle));
        var end = chars.IndexOf('\0');
        var text = end < 0 ? chars : chars[..end];
        if (text.Length == 0) return null;
        // spreadsheets offer a picture of the cells beside their text; a copied picture offers at most its address
        if ((Has(Bitmap) || Has(Dib) || Has(_png)) && Uri.IsWellFormedUriString(text.Trim(), UriKind.Absolute)) return null;
        return text;
    }

    private static bool Has(uint format) => IsClipboardFormatAvailable(format);

    private static bool IsZero(uint format)
    {
        if (!Has(format)) return false;
        var handle = GetClipboardData(format);
        if (handle == 0) return false;
        var bytes = Native.FromGlobal(handle);
        return bytes.Length >= 4 && BitConverter.ToInt32(bytes, 0) == 0;
    }

    private static uint Format(string name) => Native.RegisterClipboardFormat(name);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TextCopied = null;
        RemoveClipboardFormatListener(_window.Handle);
        _window.Dispose();
    }

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AddClipboardFormatListener(nint window);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RemoveClipboardFormatListener(nint window);
    [LibraryImport("user32")] private static partial uint GetClipboardSequenceNumber();
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenClipboard(nint owner);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseClipboard();
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsClipboardFormatAvailable(uint format);
    [LibraryImport("user32")] private static partial nint GetClipboardData(uint format);
}
