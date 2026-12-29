using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Trey.Shell;

/// <summary>One Trey per user. A second start hands over its arguments and leaves.</summary>
public sealed partial class SingleInstance : IDisposable
{
    private const int MaxBytes = 1 << 20, Timeout = 3000;
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    private readonly Mutex _mutex;
    private readonly string _pipe;
    private readonly CancellationTokenSource _stop = new();
    private NamedPipeServerStream? _server;
    private Action<string[]>? _called;
    private bool _listening;

    private SingleInstance(Mutex mutex, string pipe)
    {
        _mutex = mutex;
        _pipe = pipe;
        _server = Create();
    }

    /// <summary>Arguments from a later start. Comes on the thread pool, and the caller waits for it to return.</summary>
    public event Action<string[]>? Called
    {
        add
        {
            _called += value;
            // listen only once somebody can hear, so an early call waits in the pipe and is not dropped
            if (_listening || _stop.IsCancellationRequested) return;
            _listening = true;
            var token = _stop.Token;
            Task.Run(() => Listen(token));
        }
        remove => _called -= value;
    }

    /// <summary>Null when another Trey already runs; args were handed to it.</summary>
    public static SingleInstance? TryOwn(string[] args) => TryOwn(args, "Trey");

    internal static SingleInstance? TryOwn(string[] args, string name)
    {
        var mutex = new Mutex(false, @"Local\" + name, out var first);
        var pipe = $"{name}-{WindowsIdentity.GetCurrent().User!.Value}-{Process.GetCurrentProcess().SessionId}";
        if (first) return new SingleInstance(mutex, pipe);
        mutex.Dispose();
        try { Task.Run(() => Send(pipe, args)).Wait(Timeout); }
        catch (AggregateException) { /* the first one is hung or leaving */ }
        return null;
    }

    private static async Task Send(string name, string[] args)
    {
        using var stop = new CancellationTokenSource(Timeout);
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, Options);
        await pipe.ConnectAsync(stop.Token);
        if (GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid)) AllowSetForegroundWindow(pid);

        // zero-terminated UTF-8, whole arguments only, up to the limit
        var body = new MemoryStream();
        foreach (var arg in args)
        {
            var bytes = Encoding.UTF8.GetBytes(arg + '\0');
            if (body.Length + bytes.Length > MaxBytes) break;
            body.Write(bytes);
        }
        await pipe.WriteAsync(BitConverter.GetBytes((int)body.Length), stop.Token);
        await pipe.WriteAsync(body.ToArray(), stop.Token);
        // wait for the answer, so nothing is lost by leaving early
        await pipe.ReadExactlyAsync(new byte[1], stop.Token);
    }

    private NamedPipeServerStream Create() => new(_pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);

    private async Task Listen(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var server = _server ??= Create();
                await server.WaitForConnectionAsync(token);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(Timeout);
                var header = new byte[4];
                await server.ReadExactlyAsync(header, limit.Token);
                var length = BitConverter.ToInt32(header);
                if (length is >= 0 and <= MaxBytes)
                {
                    var body = new byte[length];
                    await server.ReadExactlyAsync(body, limit.Token);
                    // Only what was taken is answered.
                    if (Taken(Encoding.UTF8.GetString(body).Split('\0')[..^1]))
                    {
                        await server.WriteAsync(new byte[] { 1 }, limit.Token);
                        // let the caller read the answer and hang up before the pipe goes
                        _ = await server.ReadAsync(header, limit.Token);
                    }
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException)
            {
                if (!token.IsCancellationRequested) await Task.Delay(100);
            }
            _server?.Dispose();
            _server = null;
        }
    }

    private bool Taken(string[] args)
    {
        if (_called is not { } called) return false;
        try
        {
            called(args);
            return true;
        }
        catch (Exception e)
        {
            // whatever went wrong there, the next start must still be heard
            Trace.WriteLine(e);
            return false;
        }
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _called = null;
        _stop.Cancel();
        _server?.Dispose();
        _mutex.Dispose();
    }

    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetNamedPipeServerProcessId(nint pipe, out int pid);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AllowSetForegroundWindow(int pid);
}
