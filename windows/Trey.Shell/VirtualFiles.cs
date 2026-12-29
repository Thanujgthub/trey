using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;
using IDataObject = System.Windows.IDataObject;

namespace Trey.Shell;

/// <summary>FileGroupDescriptorW + FileContents: browser pictures, mail attachments.</summary>
internal static class VirtualFiles
{
    private const int EntrySize = 592;

    // The same as Names in Trey.Core, which this project does not know.
    private static readonly string[] Reserved =
        ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", .. Enumerable.Range(0, 10).SelectMany(i => new[] { "COM" + i, "LPT" + i }), "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³"];

    internal readonly record struct Entry(string Name, bool IsFolder, long? Size);

    /// <summary>One FILEDESCRIPTORW for a file in memory, with its exact byte count.</summary>
    internal static byte[] Descriptor(string name, int size)
    {
        var bytes = new byte[4 + EntrySize];
        bytes[0] = 1;
        bytes[4] = 0x40; // FD_FILESIZE
        BitConverter.TryWriteBytes(bytes.AsSpan(4 + 68), size);
        Encoding.Unicode.GetBytes(name, bytes.AsSpan(4 + 72, 518));
        return bytes;
    }

    public static List<Entry>? List(IDataObject data)
    {
        if (data.GetData("FileGroupDescriptorW", false) is not MemoryStream stream) return null;
        var bytes = stream.ToArray();
        if (bytes.Length < 4) return null;
        var count = BitConverter.ToUInt32(bytes, 0);
        if (count == 0 || count > (uint)((bytes.Length - 4) / EntrySize)) return null;
        var list = new List<Entry>((int)count);
        for (var i = 0; i < count; i++)
        {
            var at = 4 + i * EntrySize;
            var flags = BitConverter.ToUInt32(bytes, at);
            var folder = (flags & 0x4) != 0 && (BitConverter.ToUInt32(bytes, at + 36) & 0x10) != 0;
            long? size = (flags & 0x40) != 0
                ? ((long)BitConverter.ToUInt32(bytes, at + 64) << 32) | BitConverter.ToUInt32(bytes, at + 68)
                : null;
            list.Add(new(Encoding.Unicode.GetString(bytes, at + 72, 520).Split('\0')[0], folder, size));
        }
        return list;
    }

    public static bool IsOnlyLinks(List<Entry> list) => list.All(e => e.Name.EndsWith(".url", StringComparison.OrdinalIgnoreCase));

    /// <summary>Cleans a name from another app into a relative path that cannot leave the folder.</summary>
    internal static string Clean(string name)
    {
        var parts = name.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Select(part =>
        {
            // Direction overrides can make "gpj.exe" read as "exe.jpg".
            var clean = string.Concat(part.Where(c => !char.IsControl(c) && !"<>:\"|?*".Contains(c) && c is not (>= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069')))
                .TrimEnd('.', ' ').TrimStart(' ');
            if (clean.Length == 0) return null;
            if (Reserved.Contains(clean.Split('.')[0].TrimEnd(' '), StringComparer.OrdinalIgnoreCase)) clean = "_" + clean;
            if (clean.Length <= 120) return clean;
            var ext = Path.GetExtension(clean);
            if (ext.Length > 20) ext = "";
            var keep = 120 - ext.Length;
            if (char.IsHighSurrogate(clean[keep - 1])) keep--;
            return (clean[..keep] + ext).TrimEnd('.', ' ');
        }).Where(p => p is not null);
        var path = string.Join('\\', parts!);
        return path.Length == 0 ? "file" : path;
    }

    /// <summary>The files that came whole, and how many did not.</summary>
    public static (List<string> Files, int Lost) Extract(IDataObject data, List<Entry> list, string tempFolder)
    {
        var files = new List<string>();
        var lost = 0;
        if (data is not ComData com) return (files, list.Count(e => !e.IsFolder));
        var folder = DataReader.NewFolder(tempFolder);
        var format = (short)Native.RegisterClipboardFormat("FileContents");
        for (var i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            string? path = null;
            var request = new FORMATETC
            {
                cfFormat = format,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = i,
                tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL | TYMED.TYMED_ISTORAGE,
            };
            try
            {
                var wanted = Path.Combine(folder, Clean(entry.Name));
                if (entry.IsFolder) { Directory.CreateDirectory(wanted); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(wanted)!);
                path = DataReader.Unused(wanted);
                com.GetData(ref request, out var medium);
                try
                {
                    Save(medium, entry.Size, path);
                    // The source app or its connection gave up in the middle. A storage is packed anew, so its size says nothing.
                    if (medium.tymed != TYMED.TYMED_ISTORAGE && new FileInfo(path).Length < entry.Size) throw new EndOfStreamException();
                }
                finally { ReleaseStgMedium(ref medium); }
                files.Add(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException or NotSupportedException or NotImplementedException or InvalidCastException or ArgumentException)
            {
                // Without a path of its own there is nothing of it, only what another entry put there.
                if (path is not null) DataReader.Discard(path);
                if (!entry.IsFolder) lost++;
            }
        }
        return (files, lost);
    }

    private static void Save(STGMEDIUM medium, long? size, string path)
    {
        switch (medium.tymed)
        {
            case TYMED.TYMED_HGLOBAL:
                // the block may be larger than the file
                var bytes = Native.FromGlobal(medium.unionmember);
                using (var file = File.Create(path))
                    file.Write(bytes, 0, (int)Math.Min(size ?? bytes.Length, bytes.Length));
                break;
            case TYMED.TYMED_ISTREAM:
                var stream = (IStream)Marshal.GetObjectForIUnknown(medium.unionmember);
                try { Copy(stream, path); }
                finally { Marshal.ReleaseComObject(stream); }
                break;
            case TYMED.TYMED_ISTORAGE:
                var storage = (IStorage)Marshal.GetObjectForIUnknown(medium.unionmember);
                try
                {
                    Marshal.ThrowExceptionForHR(StgCreateDocfile(path, 0x1012 /* create, read-write, exclusive */, 0, out var target));
                    try
                    {
                        storage.CopyTo(0, 0, 0, target);
                        target.Commit(0);
                    }
                    finally { Marshal.ReleaseComObject(target); }
                }
                finally { Marshal.ReleaseComObject(storage); }
                break;
            default:
                throw new NotSupportedException();
        }
    }

    private static void Copy(IStream stream, string path)
    {
        try { stream.Seek(0, 0, 0); }
        catch (Exception e) when (e is COMException or NotImplementedException) { /* forward-only stream */ }
        using var file = File.Create(path);
        var buffer = new byte[81920];
        var read = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            while (true)
            {
                Marshal.WriteInt32(read, 0);
                stream.Read(buffer, buffer.Length, read);
                var n = Marshal.ReadInt32(read);
                if (n <= 0) break;
                file.Write(buffer, 0, n);
            }
        }
        finally { Marshal.FreeHGlobal(read); }
    }

    [DllImport("ole32")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("ole32", CharSet = CharSet.Unicode)] private static extern int StgCreateDocfile(string name, uint mode, uint reserved, out IStorage storage);

    // only CopyTo and Commit are used; the others hold their places in the vtable
    [ComImport, Guid("0000000b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IStorage
    {
        void CreateStream();
        void OpenStream();
        void CreateStorage();
        void OpenStorage();
        void CopyTo(uint excluded, nint iids, nint names, IStorage destination);
        void MoveElementTo();
        void Commit(uint flags);
    }
}
