using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Trey.Shell;

/// <summary>What a settled clipboard is: nothing to tell, something private of the owner, or something the owner copied to share.</summary>
internal enum Verdict { Nothing, Private, Public }

/// <summary>
/// Knows again what Trey wrote and what was private, also when another app puts it back without its markers.
/// Keeps salted prints only, never the content. Safe from any thread.
/// </summary>
internal sealed class ClipMemory(Func<long>? clock = null)
{
    internal const int Most = 16;
    internal const long PublicLife = 30 * 60_000, SecretLife = 10 * 60_000, LeftLife = 5_000;

    private sealed record Kept(byte[] Print, bool Secret, long Until);

    private readonly Func<long> _clock = clock ?? (() => Environment.TickCount64);
    private readonly byte[] _salt = RandomNumberGenerator.GetBytes(32);
    private readonly List<Kept> _kept = []; // oldest first
    private List<Kept> _aboard = []; // those of them that are on the clipboard now
    private byte[]? _last; // what the owner copied last, if nothing else took its place

    /// <summary>Line ends and what trails do not count: apps change them when they put text back.</summary>
    public byte[] OfText(ReadOnlySpan<char> text)
    {
        using var hash = Start(1);
        text = text.TrimEnd();
        while (text.IndexOf('\r') is >= 0 and var at)
        {
            hash.AppendData(MemoryMarshal.AsBytes(text[..at]));
            text = text[(at + 1)..];
        }
        hash.AppendData(MemoryMarshal.AsBytes(text));
        return hash.GetHashAndReset();
    }

    public byte[] OfFiles(ReadOnlySpan<char> paths)
    {
        using var hash = Start(2);
        hash.AppendData(MemoryMarshal.AsBytes(paths));
        return hash.GetHashAndReset();
    }

    /// <summary>A bitmap by its pixels: the header is another one in each of Windows' bitmap formats.</summary>
    public byte[] OfPicture(ReadOnlySpan<byte> bytes, bool png)
    {
        using var hash = Start(png ? (byte)3 : (byte)4);
        if (!png && DataReader.PixelsAt(bytes) is > 0 and var at)
        {
            hash.AppendData(bytes[4..8]); // width
            bytes = bytes[at..];
        }
        hash.AppendData(bytes);
        return hash.GetHashAndReset();
    }

    private IncrementalHash Start(byte kind)
    {
        var hash = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, _salt);
        hash.AppendData([kind]);
        return hash;
    }

    /// <summary>True when it was not known yet.</summary>
    public bool Add(byte[] print, bool secret, long? life = null)
    {
        lock (_kept)
        {
            var known = Find(print);
            if (known is not null) _kept.Remove(known);
            else if (_kept.Count == Most) _kept.RemoveAt(Math.Max(0, _kept.FindIndex(k => !k.Secret))); // a secret goes last
            secret |= known?.Secret == true;
            _kept.Add(new(print, secret, _clock() + (secret ? SecretLife : life ?? PublicLife)));
            return known is null;
        }
    }

    public bool IsSecret(ReadOnlySpan<char> text)
    {
        var print = OfText(text);
        lock (_kept) return Find(print)?.Secret == true;
    }

    public void Drop(byte[] print)
    {
        lock (_kept) _kept.RemoveAll(k => k.Print.AsSpan().SequenceEqual(print));
    }

    /// <summary>Trey put this on the clipboard.</summary>
    public void Wrote(IReadOnlyList<byte[]> prints, bool secret)
    {
        lock (_kept)
        {
            foreach (var print in prints) Add(print, secret);
            _last = null;
            _aboard = Known(prints);
        }
    }

    /// <summary>The clipboard changes: the time of what was on it runs from now.</summary>
    public void Leaves()
    {
        lock (_kept)
            foreach (var was in _aboard) Add(was.Print, was.Secret, LeftLife);
    }

    /// <summary>Silent: an app that only pastes through the clipboard put it there.</summary>
    public Verdict Judge(bool own, bool secret, bool silent, IReadOnlyList<byte[]> prints)
    {
        lock (_kept)
        {
            if (secret) foreach (var print in prints) Add(print, true);
            _aboard = Known(prints);
            if (own) _last = null;
            if (own || silent) return Verdict.Nothing;
            if (secret)
            {
                _last = null;
                return Verdict.Private;
            }
            if (_aboard.Count > 0)
            {
                foreach (var back in _aboard)
                    if (!back.Secret) Add(back.Print, false, PublicLife);
                return Verdict.Nothing;
            }
            var first = prints.Count > 0 ? prints[0] : null;
            if (first is not null && first.AsSpan().SequenceEqual(_last)) return Verdict.Nothing;
            _last = first;
            return Verdict.Public;
        }
    }

    private List<Kept> Known(IReadOnlyList<byte[]> prints) => [.. prints.Select(Find).OfType<Kept>()];

    private Kept? Find(byte[] print)
    {
        var now = _clock();
        _kept.RemoveAll(k => k.Until <= now);
        return _kept.Find(k => k.Print.AsSpan().SequenceEqual(print));
    }
}
