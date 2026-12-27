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

    private readonly HwndSource _window;
    private readonly uint _own = Format(Own), _png = Format("PNG"), _virtual = Format("FileGroupDescriptorW"),
        _exclude = Format("ExcludeClipboardContentFromMonitorProcessing"), _ignore = Format("Clipboard Viewer Ignore"),
        _history = Format("CanIncludeInClipboardHistory"), _cloud = Format("CanUploadToCloudClipboard");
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

    public void SetText(string text)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        Put(data);
    }

    public void SetFiles(IReadOnlyList<string> paths)
    {
        var existing = paths.Where(p => File.Exists(p) || Directory.Exists(p)).Select(Path.GetFullPath).ToArray();
        if (existing.Length == 0) return;
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, existing);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1 /* copy */)));
        if (existing.Length == 1) AddPicture(data, existing[0]);
        Put(data);
    }

    private static void AddPicture(DataObject data, string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff" or ".heic")) return;
        try
        {
            var bytes = File.ReadAllBytes(path);
            var frame = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            data.SetImage(Upright(frame));
            if (ext == ".png") data.SetData("PNG", new MemoryStream(bytes));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ExternalException or OverflowException or ArgumentException)
        {
            // no codec or broken picture: the file itself is still on the clipboard
        }
    }

    // phone photos are often stored sideways with an EXIF orientation
    private static BitmapSource Upright(BitmapFrame frame)
    {
        object? orientation = null;
        try { orientation = (frame.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}"); }
        catch (NotSupportedException) { }
        var angle = orientation is ushort o ? o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 } : 0;
        return angle == 0 ? frame : new TransformedBitmap(frame, new RotateTransform(angle));
    }

    private void Put(DataObject data)
    {
        data.SetData(Own, new MemoryStream([1]));
        try
        {
            Clipboard.SetDataObject(data, true);
            _ownSequence = GetClipboardSequenceNumber();
        }
        catch (ExternalException) { /* another app held the clipboard through all of WPF's retries */ }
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
        if (handle == 0) return null;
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
