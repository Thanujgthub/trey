using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Trey.Core;

/// <summary>Why set-up cannot start yet or needs attention. Exposed alongside <see cref="SetupState"/> without changing <see cref="IPhoneSetup"/>.</summary>
public enum SetupIssue { None, NoAdb, Absent, Offline, Unauthorized, Authorizing, Unavailable, Error }

/// <summary>Transport and diagnostic snapshot for set-up, including wireless ADB state.</summary>
public sealed record SetupStatus(
    bool IsWireless,
    string? Serial,
    SetupIssue Issue,
    string? DeviceState,
    bool AdbAvailable,
    bool Working,
    string? LastMessage,
    bool LastSucceeded,
    bool OldSecurityPatch = false);

/// <summary>Result of an explicit user-triggered wireless ADB pair or connect action.</summary>
public sealed record WirelessActionResult(bool Ok, string Message);

/// <summary>Optional wireless ADB set-up capability implemented by <see cref="PhoneSetup"/>.</summary>
public interface IWirelessPhoneSetup
{
    /// <summary>Current transport and diagnostic snapshot. Updates raise <see cref="IPhoneSetup.Changed"/>.</summary>
    SetupStatus WirelessStatus { get; }

    /// <summary>Pairs with an Android Wireless Debugging endpoint using an explicit user-entered code. The code is passed over stdin and never logged or persisted.</summary>
    Task<WirelessActionResult> PairAsync(string endpoint, string pairingCode, CancellationToken cancel = default);

    /// <summary>Connects to an Android Wireless Debugging endpoint (defaults port to 5555 when omitted).</summary>
    Task<WirelessActionResult> ConnectAsync(string endpoint, CancellationToken cancel = default);
}

internal static partial class WirelessAdb
{
    public const int DefaultConnectPort = 5555;
    const int MaxOutputBytes = 64 * 1024;
    const int MaxMessageLength = 200;

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*\z")]
    private static partial Regex HostnamePattern();

    [GeneratedRegex(@"^(?:0|[1-9][0-9]{0,2})(?:\.(?:0|[1-9][0-9]{0,2})){3}\z")]
    private static partial Regex FourOctets();

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiEscape();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>
    /// Validates and canonicalizes an endpoint for <c>adb pair</c> or <c>adb connect</c>.
    /// Supports <c>IPv4:port</c>, <c>[IPv6]:port</c>, and <c>hostname:port</c>.
    /// Rejects shell metacharacters, whitespace, control characters, leading dashes, and invalid ports.
    /// </summary>
    public static bool TryParseEndpoint(string? input, int? defaultPort, out string endpoint, out string error)
    {
        endpoint = "";
        var trimmed = (input ?? "").Trim();
        if (trimmed.Length == 0)
        {
            error = "Enter the phone's IP address and port.";
            return false;
        }
        if (trimmed.Length > 260 || trimmed.StartsWith('-') || trimmed.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            error = "Enter a valid address like 192.168.1.23:37123.";
            return false;
        }
        if (trimmed.IndexOfAny([';', '&', '|', '`', '$', '<', '>', '(', ')', '"', '\'', '\\', '/', '%']) >= 0)
        {
            error = "Address contains unsupported characters.";
            return false;
        }

        string hostPart;
        int port;
        if (trimmed.StartsWith('['))
        {
            var close = trimmed.IndexOf(']');
            if (close <= 1)
            {
                error = "Enter a valid IPv6 address like [::1]:37123.";
                return false;
            }
            hostPart = trimmed[1..close];
            var rest = trimmed[(close + 1)..];
            if (!TryParsePortSuffix(rest, defaultPort, out port, out error)) return false;
            if (!IPAddress.TryParse(hostPart, out var v6) || v6.AddressFamily != AddressFamily.InterNetworkV6
                || v6.Equals(IPAddress.IPv6Any) || v6.Equals(IPAddress.IPv6None))
            {
                error = "Enter a valid IPv6 address like [fe80::1]:37123.";
                return false;
            }
            endpoint = $"[{v6}]:{port}";
            error = "";
            return true;
        }

        var colon = trimmed.LastIndexOf(':');
        if (colon >= 0)
        {
            if (trimmed.IndexOf(':') != colon)
            {
                error = "Put IPv6 addresses in brackets, like [::1]:37123.";
                return false;
            }
            hostPart = trimmed[..colon];
            if (!TryParsePortSuffix(trimmed[colon..], defaultPort, out port, out error)) return false;
        }
        else
        {
            if (defaultPort is not { } fallback)
            {
                error = "Include the pairing port shown on the phone, like 192.168.1.23:37123.";
                return false;
            }
            hostPart = trimmed;
            port = fallback;
        }

        if (hostPart.Length == 0)
        {
            error = "Enter the phone's IP address and port.";
            return false;
        }

        if (IPAddress.TryParse(hostPart, out var ip))
        {
            // 12345, 0x7f.1 and 010.0.0.1 are addresses to Windows, and not the ones that were meant.
            if (!FourOctets().IsMatch(hostPart) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.None))
            {
                error = "Enter a valid IP address and port.";
                return false;
            }
            endpoint = $"{ip}:{port}";
            error = "";
            return true;
        }

        // Reject all-numeric dotted strings like "999.999.999.999" that failed IPAddress.TryParse.
        if (!HostnamePattern().IsMatch(hostPart) || hostPart.Length > 253 || !hostPart.Any(char.IsAsciiLetter))
        {
            error = "Enter a valid address like 192.168.1.23:37123.";
            return false;
        }

        endpoint = $"{hostPart}:{port}";
        error = "";
        return true;
    }

    static bool TryParsePortSuffix(string suffix, int? defaultPort, out int port, out string error)
    {
        if (suffix.Length == 0)
        {
            if (defaultPort is { } fallback)
            {
                port = fallback;
                error = "";
                return true;
            }
            port = 0;
            error = "Include the port shown on the phone, like 192.168.1.23:37123.";
            return false;
        }
        if (!suffix.StartsWith(':') || suffix.Length < 2)
        {
            port = 0;
            error = "Enter a valid port from 1 to 65535.";
            return false;
        }
        var digits = suffix[1..];
        if (digits.Length > 5 || !digits.All(char.IsAsciiDigit)
            || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out port)
            || port is < 1 or > 65535)
        {
            port = 0;
            error = "Enter a valid port from 1 to 65535.";
            return false;
        }
        error = "";
        return true;
    }

    /// <summary>Validates a 6-digit Android Wireless Debugging pairing code without ever embedding it in errors.</summary>
    public static bool TryNormalizePairingCode(string? input, out string code, out string error)
    {
        code = "";
        var raw = input ?? "";
        if (raw.Any(char.IsControl))
        {
            error = "Enter the 6-digit pairing code shown on the phone.";
            return false;
        }
        var compact = new string([.. raw.Where(c => c is not (' ' or '-' or '\t'))]);
        if (compact.Length != 6 || !compact.All(char.IsAsciiDigit))
        {
            error = "Enter the 6-digit pairing code shown on the phone.";
            return false;
        }
        code = compact;
        error = "";
        return true;
    }

    public static ProcessStartInfo BuildAdbStartInfo(string exe, int serverPort, params string[] commandArgs)
    {
        var info = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // Keep background mDNS scanning off to avoid unexpected firewall prompts.
        info.Environment["ADB_MDNS"] = "0";
        if (serverPort > 0)
        {
            info.ArgumentList.Add("-P");
            info.ArgumentList.Add(serverPort.ToString(CultureInfo.InvariantCulture));
        }
        foreach (var arg in commandArgs) info.ArgumentList.Add(arg);
        return info;
    }

    /// <summary>Builds <c>adb [-P port] pair endpoint</c>; the pairing code is supplied via stdin, never argv.</summary>
    public static ProcessStartInfo BuildPairStartInfo(string exe, int serverPort, string endpoint) =>
        BuildAdbStartInfo(exe, serverPort, "pair", endpoint);

    /// <summary>Builds <c>adb [-P port] connect endpoint</c>.</summary>
    public static ProcessStartInfo BuildConnectStartInfo(string exe, int serverPort, string endpoint) =>
        BuildAdbStartInfo(exe, serverPort, "connect", endpoint);

    /// <summary>Builds <c>adb [-P port] disconnect endpoint</c>; the endpoint may also be an mDNS serial.</summary>
    public static ProcessStartInfo BuildDisconnectStartInfo(string exe, int serverPort, string endpoint) =>
        BuildAdbStartInfo(exe, serverPort, "disconnect", endpoint);

    public static string SanitizeOutput(string raw, string? secret = null, bool truncate = true)
    {
        var text = raw;
        if (!string.IsNullOrEmpty(secret))
        {
            text = text.Replace(secret, "***", StringComparison.Ordinal);
            if (secret.Length == 6)
            {
                text = text.Replace($"{secret[..3]} {secret[3..]}", "***", StringComparison.Ordinal);
                text = text.Replace($"{secret[..3]}-{secret[3..]}", "***", StringComparison.Ordinal);
            }
        }
        text = AnsiEscape().Replace(text, "");
        text = new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)]);
        text = Whitespace().Replace(text, " ").Trim();
        if (truncate && text.Length > MaxMessageLength) text = text[..MaxMessageLength].TrimEnd() + "…";
        return text;
    }

    public static WirelessActionResult ClassifyPairResult(int exitCode, string stdout, string stderr, string? secret = null)
    {
        var combined = SanitizeOutput($"{stdout}\n{stderr}", secret, truncate: false);
        var lower = combined.ToLowerInvariant();
        if (lower.Contains("wrong password") || lower.Contains("unable to start pairing") || lower.Contains("failed: ") || lower.Contains("cannot pair"))
            return new(false, "Pairing failed. Check the pairing address, port, and 6-digit code on the phone.");
        if (lower.Contains("connection refused") || lower.Contains("10061") || lower.Contains("actively refused"))
            return new(false, "Pairing port refused the connection. Open \"Pair device with pairing code\" on the phone.");
        if (lower.Contains("timed out") || lower.Contains("timeout") || lower.Contains("unreachable"))
            return new(false, "Could not reach the pairing address. Check both devices are on the same Wi-Fi.");
        if (exitCode == 0 && lower.Contains("successfully paired"))
            return new(true, "Paired. Now enter the connect IP and port shown under Wireless debugging.");
        return new(false, combined.Length > 0 ? "Pairing failed. Check the code and port shown on the phone." : "Pairing failed.");
    }

    public static WirelessActionResult ClassifyConnectResult(int exitCode, string stdout, string stderr)
    {
        var combined = SanitizeOutput($"{stdout}\n{stderr}", truncate: false);
        var lower = combined.ToLowerInvariant();
        // Check failures before success because "failed to connect to ..." contains "connect to ".
        if (lower.Contains("failed to connect") || lower.Contains("cannot connect") || lower.Contains("unable to connect")
            || lower.Contains("connection refused") || lower.Contains("10061") || lower.Contains("actively refused"))
            return new(false, "Could not connect. Check the IP and port shown under Wireless debugging.");
        if (lower.Contains("failed to authenticate") || lower.Contains("unauthorized"))
            return new(false, "Phone refused debugging. Pair this laptop with a pairing code first.");
        if (lower.Contains("timed out") || lower.Contains("timeout") || lower.Contains("unreachable"))
            return new(false, "Connection timed out. Check both devices are on the same Wi-Fi.");
        if (exitCode != 0 || lower.Contains("not connected to") || lower.Contains("disconnected") || lower.Contains("error:"))
            return new(false, "Could not connect over Wi-Fi debugging.");
        if (lower.Contains("already connected to") || lower.Contains("connected to"))
            return new(true, "Connected over Wi-Fi debugging.");
        return new(false, combined.Length > 0 ? "Could not confirm the wireless connection." : "Could not connect over Wi-Fi debugging.");
    }

    public static async Task<(int ExitCode, string Output, string Error)> RunProcessAsync(
        ProcessStartInfo info, string? stdinLine, TimeSpan timeout, CancellationToken cancel)
    {
        using var process = await Task.Run(() => Process.Start(info) ?? throw new Win32Exception("adb could not start"), cancel).ConfigureAwait(false);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);

        StringBuilder stdout = new(), stderr = new();
        var stdoutTask = ReadLimitedAsync(process.StandardOutput, stdout, limit.Token);
        var stderrTask = ReadLimitedAsync(process.StandardError, stderr, limit.Token);
        try
        {
            try
            {
                if (stdinLine is not null)
                {
                    await process.StandardInput.WriteLineAsync(stdinLine.AsMemory(), limit.Token).ConfigureAwait(false);
                    await process.StandardInput.FlushAsync(limit.Token).ConfigureAwait(false);
                }
                process.StandardInput.Close();
            }
            catch (IOException) { }

            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            // An adb server it started may hold the pipes open for as long as it lives: what was said until now has to do.
            try { await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                limit.Cancel();
                ObserveFault(stdoutTask);
                ObserveFault(stderrTask);
            }
            return (process.ExitCode, Said(stdout), Said(stderr));
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: false); }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            limit.Cancel();
            try { await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false); }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException)
            {
                ObserveFault(stdoutTask);
                ObserveFault(stderrTask);
            }
            throw;
        }
    }

    static void ObserveFault(Task task) =>
        _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    static string Said(StringBuilder text)
    {
        lock (text) return text.ToString();
    }

    static async Task ReadLimitedAsync(StreamReader reader, StringBuilder sb, CancellationToken cancel)
    {
        var buffer = new char[4096];
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buffer, cancel).ConfigureAwait(false);
                if (read == 0) break;
                lock (sb)
                {
                    var remaining = MaxOutputBytes - sb.Length;
                    if (remaining > 0) sb.Append(buffer, 0, Math.Min(read, remaining));
                }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
    }
}
