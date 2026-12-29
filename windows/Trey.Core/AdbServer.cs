using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Trey.Core;

/// <summary>
/// The adb server behind the cable. Any that runs is used. If none does and a phone with USB debugging on is plugged in,
/// the adb.exe that is found is started, and stopped again with Trey.
/// </summary>
internal sealed class AdbServer(int port, Func<string?>? find) : IDisposable
{
    // What phones with USB debugging on announce themselves as.
    static Guid _phone = new("f72fe0d4-cbcb-407d-8814-9ed673d0dd6b");
    readonly Lock _gate = new();
    Process? _mine;
    long _next;
    volatile Task? _starting;
    volatile string? _exe;

    public int Port => port;

    string? Exe => File.Exists(_exe) ? _exe : _exe = find?.Invoke() is { } exe && File.Exists(exe) ? exe : null;

    /// <summary>No server runs, and there is no adb.exe to start one with.</summary>
    public async Task<bool> MissingAsync(CancellationToken cancel) => await Task.Run(() => Exe is null, cancel) && !await ReadyAsync(cancel);

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW")]
    static extern int InterfaceListSize(out int length, ref Guid kind, IntPtr device, uint flags);

    static bool PhonePluggedIn => InterfaceListSize(out var length, ref _phone, 0, 0) == 0 && length > 1;

    // Even enumerating listeners or starting adb can stall on a cold machine.
    public async Task<bool> ReadyAsync(CancellationToken cancel)
    {
        if (port <= 0) return false;
        if (await Task.Run(Ready, cancel)) return true;
        if (_starting is not { IsCompleted: false } starting) return false;
        try { await starting.WaitAsync(TimeSpan.FromMilliseconds(300), cancel); }
        catch (TimeoutException) { }
        return true;
    }

    public bool Ready()
    {
        if (port <= 0) return false;
        try
        {
            // Asking first: connecting to nobody takes longer than all the rest.
            if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port)) return true;
        }
        catch (NetworkInformationException) { return true; }
        if (PhonePluggedIn && Exe is { } exe) Start(exe);
        return false;
    }

    internal void Start(string exe)
    {
        lock (_gate)
        {
            if (Environment.TickCount64 < _next) return;
            _next = Environment.TickCount64 + 30_000;
            _starting = Task.Run(async () =>
            {
                Launch(exe);
                await Task.Delay(300);
            });
        }
    }

    void Launch(string exe)
    {
        lock (_gate)
        {
            if (_next == long.MaxValue) return;
            try
            {
                _mine = Process.Start(new ProcessStartInfo(exe, $"-P {port} nodaemon server")
                {
                    CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)!,
                    // It would look for phones on Wi-Fi, and Windows would ask the owner about the firewall.
                    Environment = { ["ADB_MDNS"] = "0" },
                });
            }
            catch (Win32Exception) { }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _next = long.MaxValue;
            try { _mine?.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            _mine?.Dispose();
            _mine = null;
        }
    }
}
