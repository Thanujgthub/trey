using System.Buffers;
using System.Net.Security;
using System.Text.Json.Nodes;

namespace Trey.Core;

/// <summary>The thing cannot finish: do not retry, say why.</summary>
internal sealed class Final(string why) : Exception(why)
{
    public string Why { get; } = why;

    public static Final Writing(Exception e) => new((uint)e.HResult is 0x80070070 or 0x80070027 ? "full" : "unwritable");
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
    readonly SslStream _stream;
    readonly CorkedStream _cork;
    readonly CancellationTokenSource _cancel;
    readonly TimeSpan _stall;

    Pipe(Conn conn, Lane lane, TimeSpan stall, CancellationToken job)
    {
        (_stream, _cork, Lane, _stall) = (conn.Stream, conn.Cork, lane, stall);
        _cancel = CancellationTokenSource.CreateLinkedTokenSource(job);
    }

    public Lane Lane { get; }
    public bool Broken { get; private set; }

    public void Abort()
    {
        Broken = true;
        try { _cancel.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>Idle on purpose: nothing has to come.</summary>
    public void Rest()
    {
        if (!_cancel.IsCancellationRequested) _cancel.CancelAfter(Timeout.Infinite);
    }

    CancellationToken Alive()
    {
        if (!_cancel.IsCancellationRequested) _cancel.CancelAfter(_stall);
        return _cancel.Token;
    }

    public static async Task<Pipe> OpenAsync(TreyEngine engine, CancellationToken cancel)
    {
        var (conn, lane) = await engine.Lanes.ConnectAsync(cancel);
        var pipe = new Pipe(conn, lane, engine.Options.PipeStall, cancel);
        try
        {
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

    public async Task<JsonObject> AskAsync(JsonObject request)
    {
        await Wire.WriteAsync(_stream, request, Alive());
        return await ReadAsync();
    }

    public Task<JsonObject> ReadAsync() => Wire.ReadAsync(_stream, Alive());

    /// <param name="last">Called before the last part goes out: the phone takes the file as complete after it.</param>
    public async Task SendAsync(FileStream file, long count, Action<long> moved, Action last)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Buffer);
        try
        {
            while (count > 0)
            {
                int read;
                try { read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(count, Buffer)), Alive()); }
                catch (Exception e) when (Blocked.Is(e)) { throw new Blocked(e); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new Final("unreadable"); }
                // Shorter than promised: the next attempt sees the new size and starts over.
                if (read == 0) throw new IOException("source changed");
                if (read == count) last();
                _cork.Cork();
                await _stream.WriteAsync(buffer.AsMemory(0, read), Alive());
                await _cork.UncorkAsync(Alive());
                count -= read;
                moved(read);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    public async Task ReceiveAsync(FileStream file, long count, Action<long> moved)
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
            if (filled == 0) return;
            try { await file.WriteAsync(buffer.AsMemory(0, filled), CancellationToken.None); }
            catch (IOException e) { throw Final.Writing(e); }
            filled = 0;
        }
        try
        {
            while (count > 0)
            {
                var read = await _stream.ReadAsync(buffer.AsMemory(filled, (int)Math.Min(count, Buffer - filled)), alive);
                if (read == 0) throw new EndOfStreamException();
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
