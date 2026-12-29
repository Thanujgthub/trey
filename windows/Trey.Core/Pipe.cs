using System.Buffers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Trey.Core;

/// <summary>The thing cannot finish: do not retry, say why.</summary>
internal sealed class Final(string why) : Exception(why)
{
    public string Why { get; } = why;

    public static Final Writing(Exception e) => new((uint)e.HResult is 0x80070070 or 0x80070027 ? "full" : "unwritable");
}

/// <summary>What arrived is not the file. Worth a few more tries, then <paramref name="why"/> is what to say.</summary>
internal sealed class Damaged(string why) : Exception(why)
{
    public string Why { get; } = why;
}

/// <summary>A file of this laptop that cannot be read just now: locked, or its drive is not back yet.</summary>
internal sealed class Blocked(Exception e) : IOException(e.Message, e)
{
    public static bool Is(Exception e) => e is IOException && (e.HResult & 0xFFFF) is 21 or 32 or 33 or 53 or 54 or 55 or 59 or 64 or 121 or 362 or 1231 or 1232 or 1236;
}

/// <summary>One connection that carries file bytes, one request at a time (section 7).</summary>
internal sealed class Pipe : IAsyncDisposable
{
    const int Buffer = 1 << 20;

    /// <summary>What arrives is on the disk for certain at every multiple of this, before anything behind it is written.</summary>
    public const long FlushEvery = 64 << 20;

    readonly Socket _socket;
    readonly SslStream _stream;
    readonly CorkedStream _cork;
    readonly CancellationTokenSource _cancel;
    readonly TimeSpan _stall;
    long _movedAt = long.MinValue / 2;

    Pipe(Conn conn, Lane lane, TimeSpan stall, CancellationToken job)
    {
        (_stream, _cork, Lane, _stall) = (conn.Stream, conn.Cork, lane, stall);
        _socket = conn.Socket;
        Target = conn.Target;
        _cancel = CancellationTokenSource.CreateLinkedTokenSource(job);
    }

    public CancellationToken Lifetime { get; private init; }
    public Target Target { get; }

    public bool IsDead()
    {
        if (Lifetime.IsCancellationRequested || Broken || _cancel.IsCancellationRequested) return true;
        try { return _socket.Poll(0, SelectMode.SelectRead) && _socket.Available == 0; }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { return true; }
    }

    public Lane Lane { get; }
    public bool Broken { get; private set; }
    public bool MovingNow => Environment.TickCount64 - Volatile.Read(ref _movedAt) < 3_000;

    public void Abort()
    {
        Broken = true;
        try { _cancel.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Idle on purpose: nothing has to come.</summary>
    public void Rest()
    {
        Volatile.Write(ref _movedAt, long.MinValue / 2);
        if (!_cancel.IsCancellationRequested) _cancel.CancelAfter(Timeout.Infinite);
    }

    /// <summary>How long nothing may come while the phone reads and hashes that many bytes first. A slow phone does 20 MB a second.</summary>
    internal static TimeSpan Patience(TimeSpan stall, long hashed) => stall + TimeSpan.FromSeconds(hashed / (20.0 * 1024 * 1024));

    CancellationToken Alive(long hashed = 0)
    {
        if (!_cancel.IsCancellationRequested) _cancel.CancelAfter(Patience(_stall, hashed));
        return _cancel.Token;
    }

    public static async Task<Pipe> OpenAsync(TreyEngine engine, CancellationToken cancel)
    {
        var lifetime = engine.Link.Lifetime;
        var (conn, lane) = await engine.Lanes.ConnectAsync(cancel);
        var pipe = new Pipe(conn, lane, engine.Options.PipeStall, engine.Stopping) { Lifetime = lifetime };
        try
        {
            using var abort = cancel.Register(pipe.Abort);
            var reply = await pipe.AskAsync(engine.Open("pipe"));
            if (reply.Str("t") != "ready") throw new IOException("pipe refused");
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }

    /// <param name="hashed">At most so much of the file the phone hashes before it answers.</param>
    public async Task<JsonObject> AskAsync(JsonObject request, long hashed = 0)
    {
        Volatile.Write(ref _movedAt, long.MinValue / 2);
        await Wire.WriteAsync(_stream, request, Alive());
        return await Wire.ReadAsync(_stream, Alive(hashed));
    }

    public Task<JsonObject> ReadAsync() => Wire.ReadAsync(_stream, Alive());

    static async Task<int> PartAsync(FileStream file, Memory<byte> into, CancellationToken cancel)
    {
        int read;
        try { read = await file.ReadAsync(into, cancel); }
        catch (Exception e) when (Blocked.Is(e)) { throw new Blocked(e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new Final("unreadable"); }
        // Shorter than promised: the next attempt sees the new size and starts over.
        return read > 0 ? read : throw new IOException("source changed");
    }

    /// <summary>The phone waits while this laptop reads and hashes: nothing counts as a stall.</summary>
    public CancellationToken Waiting()
    {
        Rest();
        return _cancel.Token;
    }

    /// <summary>Takes the next part of a file into the hash.</summary>
    public static async Task HashAsync(FileStream file, long count, IncrementalHash sha, CancellationToken cancel)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Buffer);
        try
        {
            while (count > 0)
            {
                var read = await PartAsync(file, buffer.AsMemory(0, (int)Math.Min(count, Buffer)), cancel);
                sha.AppendData(buffer, 0, read);
                count -= read;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>Not in Windows' memory only: a power cut from here on costs nothing.</summary>
    public static void ToDisk(FileStream file)
    {
        try { file.Flush(true); }
        catch (IOException e) { throw Final.Writing(e); }
    }

    /// <param name="last">Called before the last part goes out: without a hash the phone takes the file as complete after it.</param>
    /// <param name="sha">Takes in what was sent.</param>
    public async Task SendAsync(FileStream file, long count, Action<long> moved, Action? last, IncrementalHash? sha)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Buffer);
        try
        {
            while (count > 0)
            {
                var read = await PartAsync(file, buffer.AsMemory(0, (int)Math.Min(count, Buffer)), Alive());
                if (read == count) last?.Invoke();
                sha?.AppendData(buffer, 0, read);
                _cork.Cork();
                await _stream.WriteAsync(buffer.AsMemory(0, read), Alive());
                await _cork.UncorkAsync(Alive());
                Volatile.Write(ref _movedAt, Environment.TickCount64);
                count -= read;
                moved(read);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <param name="sha">Takes in what was written, also when the pipe breaks.</param>
    public async Task ReceiveAsync(FileStream file, long count, Action<long> moved, IncrementalHash? sha)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Buffer);
        var filled = 0;
        var unreported = 0L;
        var told = Environment.TickCount64;
        // A record is 16 KB at most: the timer and the progress are not touched for each one.
        var alive = Alive();
        void Report()
        {
            if (unreported == 0) return;
            moved(unreported);
            (unreported, told) = (0, Environment.TickCount64);
            alive = Alive();
        }
        async Task Flush()
        {
            // Taken out first: when this fails, the one in the finally below must not write the same again behind it.
            var full = filled;
            filled = 0;
            for (var at = 0; at < full;)
            {
                var part = (int)Math.Min(full - at, FlushEvery - file.Position % FlushEvery);
                try { await file.WriteAsync(buffer.AsMemory(at, part), CancellationToken.None); }
                catch (IOException e) { throw Final.Writing(e); }
                sha?.AppendData(buffer, at, part);
                at += part;
                if (file.Position % FlushEvery != 0) continue;
                // A slow drive takes its time for this: that is not the phone's fault.
                _cancel.CancelAfter(Timeout.Infinite);
                ToDisk(file);
                alive = Alive();
            }
        }
        try
        {
            while (count > 0)
            {
                var read = await _stream.ReadAsync(buffer.AsMemory(filled, (int)Math.Min(count, Buffer - filled)), alive);
                if (read == 0) throw new EndOfStreamException();
                Volatile.Write(ref _movedAt, Environment.TickCount64);
                filled += read;
                count -= read;
                unreported += read;
                if (Environment.TickCount64 - told >= 100) Report();
                if (filled == Buffer)
                {
                    await Flush();
                    Report();
                }
            }
        }
        finally
        {
            Report();
            // Also after a cut, so the partial file keeps everything that arrived.
            try { await Flush(); }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cancel.Dispose();
        await _stream.DisposeAsync();
    }
}
