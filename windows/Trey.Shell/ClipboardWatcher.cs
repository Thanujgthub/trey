using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Trey.Shell;

/// <summary>
/// Create on the UI thread. A change is told once the clipboard has settled: dictation tools and text expanders put their
/// text on it, paste, and put back what was there, all within moments, and none of that was copied by the owner.
/// </summary>
public sealed partial class ClipboardWatcher : IDisposable
{
    private const string Own = "Trey.OwnWrite";
    private const uint UnicodeText = 13, Bitmap = 2, Dib = 8, HDrop = 15;
    // More text than the phone takes is not even read.
    private const nuint Largest = 2_100_000;
    // A 50-megapixel photo would take 200 MB as a picture. Whoever wants every pixel pastes the file that goes along.
    private const int LongestSide = 4096;
    // The longest side of a picture that has to shrink for the phone, and the most that is read of one.
    private const int ShrunkSide = 2560;
    private const nuint MostRead = 256 << 20;
    private const uint DibV5 = 17;

    // How long it has to stay as it is, how much longer while such a tool is at work, and the longest wait in all.
    private const int Quiet = 220, Restores = 260, Longest = 2000;
    private const int Tries = 20;
    // A private picture larger than this is not read just to know it again.
    private const nuint LargestSecret = 32 << 20;

    private static readonly string[] Injectors =
        ["Wispr Flow", "WisprFlow", "AutoHotkey", "espanso", "PowerToys.KeyboardManagerEngine", "PowerToys.AdvancedPaste", "TextExpander"];

    private static readonly uint _own = Format(Own), _png = Format("PNG"), _virtual = Format("FileGroupDescriptorW"),
        _csv = Format("Csv"), _sheet = Format("XML Spreadsheet"),
        _exclude = Format(DataReader.Unwatched), _ignore = Format(DataReader.Ignore),
        _history = Format(DataReader.History), _cloud = Format(DataReader.Cloud);

    private static readonly ClipMemory Memory = new();
    private static uint _ownSequence; // written from any thread, together with what it stands for while the clipboard is open

    private static uint _phoneSequence; // the last of them that was copied on the phone
    private static long _localAt = long.MinValue / 2; // when anything else was put on it

    private readonly HwndSource _window;
    private readonly DispatcherTimer _settle = new(DispatcherPriority.Normal);
    private TaskCompletionSource? _busy;
    private uint _seen;
    private int _generation, _tries;
    private long _began, _changed;
    private bool _injected, _blind, _disposed;

    /// <summary>Plain text was copied by the owner. Not raised for our own writes or for content marked private (password managers).</summary>
    public event Action<string>? TextCopied;

    /// <summary>A picture the owner copied, as PNG or JPEG the phone takes. The same rules as for text.</summary>
    public event Action<byte[]>? PictureCopied;

    /// <summary>Anything the owner copied, also what is private and not passed on. With the Environment.TickCount64 of when.</summary>
    public event Action<long>? Copied;

    /// <summary>The most bytes a picture may have, asked before one is read: coding one that goes nowhere costs memory.</summary>
    public Func<int>? PictureRoom;

    /// <summary>Done once nobody is in the middle of changing the clipboard.</summary>
    public Task Settled => _busy?.Task ?? Task.CompletedTask;

    public ClipboardWatcher()
    {
        _window = new HwndSource(new HwndSourceParameters("Trey.Clipboard") { ParentWindow = -3 /* HWND_MESSAGE */ });
        _window.AddHook(Hook);
        _settle.Tick += (_, _) => Look();
        _seen = GetClipboardSequenceNumber();
        AddClipboardFormatListener(_window.Handle);
    }

    /// <summary>Environment.TickCount64 when something not from the phone was last put on it. Known at once, not when it has settled: a paste may follow right away.</summary>
    public static long LocalCopyAt => Volatile.Read(ref _localAt);

    /// <summary>This text is on it already, with whatever formatting lies beside it.</summary>
    public static bool HoldsText(string text)
    {
        if (!OpenClipboard(0)) return false;
        try { return Has(UnicodeText) && Prints(0).Exists(p => p.AsSpan().SequenceEqual(Memory.OfText(text))); }
        finally { CloseClipboard(); }
    }

    internal static bool IsKnownSecret(ReadOnlySpan<char> text) => Memory.IsSecret(text);

    public static bool IsSupportedImage(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A
        || bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;

    /// <summary>A picture pulled from the phone. False when another app would not let go of the clipboard or the bytes are not a valid PNG/JPEG.</summary>
    public static bool SetPicture(byte[] bytes)
    {
        if (!IsSupportedImage(bytes)) return false;
        try
        {
            var data = new DataObject();
            data.SetImage(SmallPicture.Decode(bytes, LongestSide));
            return Put(data, Memory.OfPicture(bytes, bytes[0] == 137), false, true);
        }
        catch (Exception e) when (SmallPicture.IsUnreadable(e) || e is OutOfMemoryException) { return false; }
    }

    public bool SetText(string text, bool secret = false, bool fromPhone = false) => Put(Data(text, secret), Memory.OfText(text), secret, fromPhone);

    /// <summary>On a thread of its own: decoding a large photo and handing it over takes long enough to be seen.
    /// Null when something else was copied in that time: then that stays.</summary>
    public static Task<bool?> SetFiles(IReadOnlyList<string> paths, bool fromPhone = false)
    {
        var existing = paths.Where(p => File.Exists(p) || Directory.Exists(p)).Select(Path.GetFullPath).ToArray();
        if (existing.Length == 0) return Task.FromResult<bool?>(false);
        var before = GetClipboardSequenceNumber();
        return Native.Sta<bool?>(() =>
        {
            var data = Data(existing);
            return GetClipboardSequenceNumber() == before ? Put(data, Memory.OfFiles(string.Join('\0', existing)), false, fromPhone) : null;
        });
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
            data.SetImage(SmallPicture.Decode(bytes, LongestSide));
            if (ext == ".png") data.SetData("PNG", new MemoryStream(bytes));
        }
        catch (Exception e) when (SmallPicture.IsUnreadable(e))
        {
            // no codec or broken picture: the file itself is still on the clipboard
        }
    }

    /// <summary>The print is known before the write: another app can put the same back at any moment after it.</summary>
    private static bool Put(DataObject data, byte[] print, bool secret, bool fromPhone)
    {
        data.SetData(Own, new MemoryStream([1]));
        var isNew = Memory.Add(print, secret);
        try { Clipboard.SetDataObject(data, true); }
        catch (ExternalException)
        {
            // another app held the clipboard through all of WPF's retries
            if (isNew) Memory.Drop(print);
            return false;
        }
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(0))
            {
                try
                {
                    // Nobody can change it while it is open. When somebody already has, that is not ours.
                    if (!Has(_own)) break;
                    Memory.Wrote([print, .. Prints(MostRead)], secret);
                    var sequence = GetClipboardSequenceNumber();
                    Volatile.Write(ref _ownSequence, sequence);
                    if (fromPhone) Volatile.Write(ref _phoneSequence, sequence);
                }
                finally { CloseClipboard(); }
                break;
            }
            Thread.Sleep(10);
        }
        return true;
    }

    private nint Hook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x031D /* WM_CLIPBOARDUPDATE */) Changed();
        return 0;
    }

    private void Changed()
    {
        var sequence = GetClipboardSequenceNumber();
        if (_disposed || sequence == _seen) return;
        if (sequence != Volatile.Read(ref _phoneSequence)) Volatile.Write(ref _localAt, Environment.TickCount64);
        // Whatever was being read is no longer there.
        _generation++;
        _tries = 0;
        if (sequence == Volatile.Read(ref _ownSequence))
        {
            _seen = sequence;
            Rest();
            return;
        }
        var now = _changed = Environment.TickCount64;
        if (!_settle.IsEnabled)
        {
            _began = now;
            _injected = _blind = false;
            Memory.Leaves();
        }
        _busy ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        _injected |= Injecting();
        KnowPrivate(_generation);
        Wait(Math.Min(Quiet + (_injected ? Restores : 0), _began + Longest - now));
    }

    private void Wait(long milliseconds)
    {
        _settle.Stop();
        _settle.Interval = TimeSpan.FromMilliseconds(Math.Max(1, milliseconds));
        _settle.Start();
    }

    private void Rest()
    {
        _settle.Stop();
        var busy = _busy;
        _busy = null;
        busy?.TrySetResult();
    }

    /// <summary>At once, not when it has settled: what is private may be put back later without its markers, and has to be known by then.</summary>
    private async void KnowPrivate(int mine)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            // Whether there may be a marker can be asked without opening it.
            if (Has(_own) || !(Has(_exclude) || Has(_ignore) || Has(_history) || Has(_cloud))) return;
            if (OpenClipboard(_window.Handle))
            {
                try
                {
                    if (IsPrivate())
                        foreach (var print in Prints(LargestSecret)) Memory.Add(print, true);
                }
                finally { CloseClipboard(); }
                return;
            }
            await Task.Delay(15);
            if (_disposed) return;
            if (_generation != mine) break;
        }
        // Something private went by unseen, so what comes next could be the same again.
        _blind = true;
    }

    /// <summary>The one reader. A change while it works makes a new generation, and what this one found is not told.</summary>
    private async void Look()
    {
        _settle.Stop();
        if (_disposed) return;
        var mine = _generation;
        if (!OpenClipboard(_window.Handle))
        {
            if (++_tries <= Tries) Wait(Math.Min(30 * _tries, 500));
            else Rest();
            return;
        }
        bool own, secret, silent = _blind || Injecting();
        List<byte[]> prints;
        string? text = null;
        (byte[] Bytes, bool Png)? picture = null;
        var room = 0;
        try
        {
            _seen = GetClipboardSequenceNumber();
            own = Has(_own) || CountClipboardFormats() == 0;
            secret = !own && IsPrivate();
            prints = Prints(secret ? LargestSecret : 0);
            if (!own && !secret && !silent)
            {
                text = PlainText();
                if (text is null)
                {
                    room = PictureRoom?.Invoke() ?? 0;
                    picture = PictureOnIt();
                }
            }
        }
        finally { CloseClipboard(); }
        if (picture is var (raw, png))
        {
            prints.Add(await Task.Run(() => Memory.OfPicture(raw, png)));
            if (_disposed || _generation != mine) return;
        }
        var verdict = Memory.Judge(own, secret, silent, prints);
        if (verdict != Verdict.Nothing) Copied?.Invoke(_changed);
        if (verdict == Verdict.Public && text is not null) TextCopied?.Invoke(text);
        Rest();
        if (verdict != Verdict.Public || room <= 0 || picture is not var (bytes, isPng)) return;
        var coded = await Task.Run(() => ForPhone(bytes, isPng, room));
        // Only the newest counts: whatever was copied meanwhile is what the phone should have.
        if (coded is not null && !_disposed && _generation == mine) PictureCopied?.Invoke(coded);
    }

    /// <summary>The app that wrote it only pastes through the clipboard.</summary>
    private static bool Injecting()
    {
        try
        {
            GetWindowThreadProcessId(GetClipboardOwner(), out var pid);
            if (pid == 0) return false;
            using var process = Process.GetProcessById(pid);
            return IsInjector(process.ProcessName);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    internal static bool IsInjector(string process) => Injectors.Any(i => process.Contains(i, StringComparison.OrdinalIgnoreCase));

    /// <summary>The clipboard must be open. Text, files and pictures up to so many bytes, read where they lie: no copy of a secret is made.</summary>
    private static unsafe List<byte[]> Prints(nuint picture)
    {
        var prints = new List<byte[]>();
        void Read(uint format, nuint most, Func<nint, int, byte[]> print)
        {
            if (!Has(format)) return;
            var handle = GetClipboardData(format);
            if (handle == 0 || Native.GlobalSize(handle) is var size && (size < 2 || size > most)) return;
            var at = Native.GlobalLock(handle);
            if (at == 0) return;
            try { prints.Add(print(at, (int)size)); }
            finally { Native.GlobalUnlock(handle); }
        }
        static ReadOnlySpan<char> Until(ReadOnlySpan<char> all, string end) => all.IndexOf(end) is >= 0 and var at ? all[..at] : all;

        Read(UnicodeText, MostRead, (at, size) => Memory.OfText(Until(new((void*)at, size / 2), "\0")));
        // DROPFILES says where the list starts and whether its letters are wide
        Read(HDrop, MostRead, (at, size) => size > 20 && *(int*)at is var list and >= 20 && list < size && *(int*)(at + 16) != 0
            ? Memory.OfFiles(Until(new((void*)(at + list), (size - list) / 2), "\0\0"))
            : Memory.OfFiles(new((void*)at, size / 2)));
        if (picture == 0) return prints;
        Read(_png, picture, (at, size) => Memory.OfPicture(new((void*)at, size), true));
        Read(Has(DibV5) ? DibV5 : Dib, picture, (at, size) => Memory.OfPicture(new((void*)at, size), false));
        return prints;
    }

    /// <summary>The clipboard must be open.</summary>
    private static bool IsPrivate() => Has(_exclude) || Has(_ignore) || IsZero(_history) || IsZero(_cloud);

    /// <summary>The clipboard must be open. Null unless text is the main content.</summary>
    private static string? PlainText()
    {
        if (Has(HDrop) || Has(_virtual) || !Has(UnicodeText)) return null;
        var handle = GetClipboardData(UnicodeText);
        if (handle == 0 || Native.GlobalSize(handle) > Largest) return null;
        var chars = System.Text.Encoding.Unicode.GetString(Native.FromGlobal(handle));
        var end = chars.IndexOf('\0');
        var text = end < 0 ? chars : chars[..end];
        if (text.Length == 0) return null;
        // spreadsheets offer a picture of the cells beside their text; a copied picture offers at most its address
        if ((Has(Bitmap) || Has(Dib) || Has(_png)) && !Has(_csv) && !Has(_sheet) && Uri.IsWellFormedUriString(text.Trim(), UriKind.Absolute)) return null;
        return text;
    }

    /// <summary>The clipboard must be open. The bytes of a picture that is the main content, only copied.</summary>
    private static (byte[], bool)? PictureOnIt()
    {
        // More text than is read is still text that was copied.
        if (Has(UnicodeText) && Native.GlobalSize(GetClipboardData(UnicodeText)) > Largest) return null;
        // Windows makes the bitmap formats out of each other.
        foreach (var format in new[] { _png, DibV5, Dib })
        {
            if (!Has(format)) continue;
            var handle = GetClipboardData(format);
            if (handle != 0 && Native.GlobalSize(handle) is > 8 and <= MostRead) return (Native.FromGlobal(handle), format == _png);
        }
        return null;
    }

    /// <summary>PNG as it is or made from the bitmap; too large for the phone, a JPEG; still too large, a smaller one. Null when it is no picture.</summary>
    internal static byte[]? ForPhone(byte[] raw, bool png, int room)
    {
        try
        {
            if (png && raw.Length <= room) return raw is [0x89, (byte)'P', (byte)'N', (byte)'G', ..] ? raw : null;
            var image = png ? BitmapFrame.Create(new MemoryStream(raw), BitmapCreateOptions.None, BitmapCacheOption.OnLoad) : DataReader.FromDib(raw);
            if (image is null) return null;
            // A photo this large never fits as PNG, and finding that out takes seconds.
            if (!png && (long)image.PixelWidth * image.PixelHeight <= 12_000_000 && Encoded(new PngBitmapEncoder(), image) is { } made && made.Length <= room) return made;
            // shortcut: what was transparent in a picture too large for PNG gets whatever colour lies under it
            var jpeg = Encoded(new JpegBitmapEncoder { QualityLevel = 90 }, image);
            for (var side = ShrunkSide; jpeg.Length > room && side >= 320; side = side * 3 / 4)
            {
                var scale = Math.Min(1.0, (double)side / Math.Max(image.PixelWidth, image.PixelHeight));
                jpeg = Encoded(new JpegBitmapEncoder { QualityLevel = 90 }, new TransformedBitmap(image, new ScaleTransform(scale, scale)));
            }
            return jpeg.Length <= room ? jpeg : null;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException or ExternalException or OverflowException or ArgumentException or OutOfMemoryException or InvalidOperationException)
        {
            return null;
        }
    }

    private static byte[] Encoded(BitmapEncoder encoder, BitmapSource image)
    {
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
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
        PictureCopied = null;
        Copied = null;
        Rest();
        RemoveClipboardFormatListener(_window.Handle);
        _window.Dispose();
    }

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AddClipboardFormatListener(nint window);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool RemoveClipboardFormatListener(nint window);
    [LibraryImport("user32")] private static partial uint GetClipboardSequenceNumber();
    [LibraryImport("user32")] private static partial nint GetClipboardOwner();
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint window, out int pid);
    [LibraryImport("user32")] private static partial int CountClipboardFormats();
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenClipboard(nint owner);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseClipboard();
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsClipboardFormatAvailable(uint format);
    [LibraryImport("user32")] private static partial nint GetClipboardData(uint format);
}
