namespace Trey.Core;

/// <summary>Under TLS: gathers 16 KB records into few socket writes and reads, which doubles the throughput.</summary>
internal sealed class CorkedStream(Stream inner) : Stream
{
    byte[]? _held;
    int _count;
    readonly byte[] _ahead = new byte[128 << 10];
    int _from, _to;

    public void Cork() => _held ??= new byte[256 << 10];

    public async ValueTask UncorkAsync(CancellationToken cancel)
    {
        if (_held is not { } held) return;
        _held = null;
        var count = _count;
        _count = 0;
        await inner.WriteAsync(held.AsMemory(0, count), cancel);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancel = default)
    {
        if (_held is not null && _count + data.Length > _held.Length)
        {
            await inner.WriteAsync(_held.AsMemory(0, _count), cancel);
            _count = 0;
        }
        if (_held is null || data.Length > _held.Length) await inner.WriteAsync(data, cancel);
        else
        {
            data.CopyTo(_held.AsMemory(_count));
            _count += data.Length;
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => WriteAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
    {
        if (_from == _to)
        {
            if (buffer.Length == 0 || buffer.Length >= _ahead.Length) return await inner.ReadAsync(buffer, cancel);
            (_from, _to) = (0, await inner.ReadAsync(_ahead, cancel));
        }
        var n = Math.Min(buffer.Length, _to - _from);
        _ahead.AsMemory(_from, n).CopyTo(buffer);
        _from += n;
        return n;
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    public override Task FlushAsync(CancellationToken cancel) => inner.FlushAsync(cancel);
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, default).GetAwaiter().GetResult();
    public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    public override void Flush() => inner.Flush();
    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
