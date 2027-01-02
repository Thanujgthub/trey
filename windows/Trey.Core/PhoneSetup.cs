using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Trey.Core;

/// <summary>Sets a phone up over USB or wireless ADB (section 11), talking to the adb server itself.</summary>
internal sealed partial class PhoneSetup(TreyEngine engine) : IPhoneSetup, IWirelessPhoneSetup
{
    const string App = "app.trey", Listener = App + "/" + App + ".NoteListener";
    /// <summary>realme, OnePlus and OPPO: "false" once their switch "Disable permission monitoring" is on.</summary>
    const string Monitoring = "getprop persist.sys.permission.enable";
    static readonly TimeSpan Short = TimeSpan.FromSeconds(20), Install = TimeSpan.FromMinutes(3), WirelessTimeout = TimeSpan.FromSeconds(20);

    readonly Lock _gate = new();
    readonly SemaphoreSlim _lookGate = new(1, 1);
    CancellationTokenSource? _watching;
    string _serial = "";
    /// <summary>The phone was seen since it was finished with: when it goes now, it was unplugged or disconnected.</summary>
    bool _there;
    /// <summary>Wi-Fi debugging was let go on purpose once set-up was done: that it is gone means nothing.</summary>
    bool _dropped;
    /// <summary>What else was ready when set-up was done: only a phone plugged in after that takes the finished page away.</summary>
    HashSet<string> _known = [];
    /// <summary>The phone being set up has a security patch from before May 2026.</summary>
    bool _oldPatch;
    static readonly DateOnly SafePatch = new(2026, 5, 1);
    bool _wirelessBusy;
    string? _lastMessage;
    bool _lastSucceeded;

    public SetupState State { get; private set; } = new(SetupStep.NoPhone, null, []);
    public SetupStatus WirelessStatus { get; private set; } = new(false, null, SetupIssue.Absent, null, true, false, null, false);
    public event Action? Changed;

    /// <summary>Test seam for running <c>adb pair</c> / <c>adb connect</c> without spawning a real process.</summary>
    internal Func<ProcessStartInfo, string?, TimeSpan, CancellationToken, Task<(int ExitCode, string Output, string Error)>>? ProcessRunner { get; set; }

    // USB serials, host:port, [ipv6]:port, or mDNS names such as adb-XXXX._adb-tls-connect._tcp.
    [GeneratedRegex(@"^(\[[0-9A-Fa-f:.]+\]:[0-9]{1,5}|[A-Za-z0-9][A-Za-z0-9._-]*(:[0-9]{1,5})?)\z")] private static partial Regex Serial();
    [GeneratedRegex(@"^package:(/[A-Za-z0-9._~=/+-]+\.apk)\r?$", RegexOptions.Multiline)] private static partial Regex ApkPath();
    [GeneratedRegex(@"^[0-9a-f]{64}(?=\s)")] private static partial Regex Hash();

    internal static bool IsAllowedSerial(string serial)
    {
        if (serial.Length is 0 or > 128 || !Serial().IsMatch(serial)) return false;
        if (serial.Contains("._adb-tls-pairing.", StringComparison.OrdinalIgnoreCase)) return false;
        if (serial.StartsWith('[')) return WirelessAdb.TryParseEndpoint(serial, defaultPort: null, out _, out _);
        var colon = serial.LastIndexOf(':');
        if (colon >= 0)
        {
            if (int.TryParse(serial[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535)
                return true;
            return false;
        }
        return true;
    }

    public void Watch(bool on)
    {
        lock (_gate)
        {
            if (on == (_watching is not null)) return;
            if (!on)
            {
                _watching!.Cancel();
                _watching = null;
                return;
            }
            // Opened again it begins anew: what was done last time may be missing by now.
            if (State.Step == SetupStep.Done) Set(new(SetupStep.NoPhone, null, []));
            var token = (_watching = CancellationTokenSource.CreateLinkedTokenSource(engine.Stopping)).Token;
            engine.Run(async () =>
            {
                while (true)
                {
                    try { await LookAsync(token); }
                    // A time-out also ends as "canceled".
                    catch (Exception e) when (!token.IsCancellationRequested) { engine.Store.Log("set-up look", e); }
                    await Task.Delay(engine.Options.SetupEvery, token);
                }
            });
        }
    }

    void Set(SetupState state, SetupStatus? status = null)
    {
        lock (_gate)
        {
            var nextStatus = status ?? WirelessStatus;
            var stateSame = state.Step == State.Step && state.PhoneName == State.PhoneName && state.Items.SequenceEqual(State.Items);
            var statusSame = nextStatus == WirelessStatus;
            if (stateSame && statusSame) return;
            State = state;
            WirelessStatus = nextStatus;
            engine.Events.Post(() => Changed?.Invoke());
        }
    }

    void SetStatus(SetupStatus status)
    {
        lock (_gate)
        {
            if (status == WirelessStatus) return;
            WirelessStatus = status;
            engine.Events.Post(() => Changed?.Invoke());
        }
    }

    SetupStatus StatusFor(bool isWireless, string? serial, SetupIssue issue, string? deviceState, bool adbAvailable) =>
        new(isWireless, serial, issue, deviceState, adbAvailable, _wirelessBusy, _lastMessage, _lastSucceeded, _oldPatch && serial == _serial);

    async Task<List<(string Serial, string State)>> DevicesAsync(CancellationToken cancel) =>
        [.. (await engine.Net.AdbAllListAsync(cancel))
            .Where(d => IsAllowedSerial(d.Serial) && d.Serial.StartsWith("emulator-", StringComparison.Ordinal) == engine.Options.Emulators)];

    /// <summary>It never came to a phone: there is no adb to reach one with.</summary>
    bool NoAdb => State.Items.Any(i => i.Why == "adb");

    async Task LookAsync(CancellationToken cancel, bool wait = false)
    {
        if (State.Step == SetupStep.Working) return;
        if (!await _lookGate.WaitAsync(wait ? Timeout.Infinite : 0, cancel).ConfigureAwait(false)) return;
        try
        {
            if (State.Step == SetupStep.Working) return;
            await LookCoreAsync(cancel).ConfigureAwait(false);
        }
        finally { _lookGate.Release(); }
    }

    async Task LookCoreAsync(CancellationToken cancel)
    {
        var devices = await DevicesAsync(cancel);
        // The switch it waited for is on now.
        if (State.Step == SetupStep.Failed && State.Items.Any(i => i.Why == "guard") && devices.Contains((_serial, "device")) && await UnguardedAsync(_serial, cancel))
        {
            Run();
            return;
        }
        var missing = devices.Count == 0 && await engine.Net.AdbMissingAsync(cancel);
        string serial;
        lock (_gate)
        {
            if (State.Step == SetupStep.Working || cancel.IsCancellationRequested) return;
            if (missing && (NoAdb || State.Step is not (SetupStep.Done or SetupStep.Failed)))
            {
                Set(new(SetupStep.Failed, null, [.. Enum.GetValues<SetupPart>().Select(p => p == SetupPart.App ? new SetupItem(p, PartState.Failed, "adb") : new SetupItem(p, PartState.Waiting))]),
                    StatusFor(false, null, SetupIssue.NoAdb, null, adbAvailable: false));
                return;
            }
            var matched = devices.FirstOrDefault(d => d.Serial == _serial);
            var same = matched.Serial is not null;
            // The finished page stays until another phone is plugged in.
            var finished = State.Step == SetupStep.Done && _dropped;
            var added = devices.FirstOrDefault(d => d.State == "device" && !Net.IsWirelessAdbSerial(d.Serial) && !_known.Contains(d.Serial));
            if (finished && added.Serial is null) return;
            if (State.Step is SetupStep.Done or SetupStep.Failed && !NoAdb)
            {
                _there |= same;
                if (same && matched.State != WirelessStatus.DeviceState)
                {
                    var issue = matched.State switch
                    {
                        "device" => SetupIssue.None,
                        "unauthorized" => SetupIssue.Unauthorized,
                        "authorizing" => SetupIssue.Authorizing,
                        "offline" => SetupIssue.Offline,
                        _ => SetupIssue.Unavailable,
                    };
                    SetStatus(StatusFor(Net.IsWirelessAdbSerial(matched.Serial!), matched.Serial!, issue, matched.State, adbAvailable: true));
                }
                if (same || !_there && devices.Count == 0) return;
            }
            // Prefer the previously selected device, then USB over wireless.
            var picked = devices.FirstOrDefault(d => d.State == "device" && d.Serial == _serial);
            if (picked.Serial is null && finished) picked = added;
            if (picked.Serial is null) picked = devices.FirstOrDefault(d => d.State == "device" && !Net.IsWirelessAdbSerial(d.Serial));
            if (picked.Serial is null) picked = devices.FirstOrDefault(d => d.State == "device");
            serial = picked.Serial ?? "";
            if (serial.Length == 0)
            {
                var unauthorized = devices.FirstOrDefault(d => d.State == "unauthorized");
                var authorizing = devices.FirstOrDefault(d => d.State == "authorizing");
                var offline = devices.FirstOrDefault(d => d.State == "offline");
                if (unauthorized.Serial is not null)
                    Set(new(SetupStep.NotAllowed, null, []), StatusFor(Net.IsWirelessAdbSerial(unauthorized.Serial), unauthorized.Serial, SetupIssue.Unauthorized, unauthorized.State, adbAvailable: true));
                else if (authorizing.Serial is not null)
                    Set(new(SetupStep.NotAllowed, null, []), StatusFor(Net.IsWirelessAdbSerial(authorizing.Serial), authorizing.Serial, SetupIssue.Authorizing, authorizing.State, adbAvailable: true));
                else if (offline.Serial is not null)
                    Set(new(SetupStep.NoPhone, null, []), StatusFor(Net.IsWirelessAdbSerial(offline.Serial), offline.Serial, SetupIssue.Offline, offline.State, adbAvailable: true));
                else if (devices.Count > 0)
                {
                    var other = devices[0];
                    Set(new(SetupStep.NoPhone, null, []), StatusFor(Net.IsWirelessAdbSerial(other.Serial), other.Serial, SetupIssue.Unavailable, other.State, adbAvailable: true));
                }
                else
                    Set(new(SetupStep.NoPhone, null, []), StatusFor(false, null, SetupIssue.Absent, null, adbAvailable: !missing));
                return;
            }
            if (State.Step == SetupStep.Ready && serial == _serial)
            {
                SetStatus(StatusFor(Net.IsWirelessAdbSerial(serial), serial, SetupIssue.None, "device", adbAvailable: true));
                return;
            }
        }
        string? name;
        bool oldPatch;
        try
        {
            name = await NameAsync(serial, cancel);
            var patch = (await engine.Net.AdbExecAsync(serial, "getprop ro.build.version.security_patch", null, Short, cancel)).Trim();
            oldPatch = DateOnly.TryParseExact(patch, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date < SafePatch;
        }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or OperationCanceledException && !cancel.IsCancellationRequested)
        {
            engine.Store.Log("set-up name", e);
            lock (_gate)
            {
                if (State.Step == SetupStep.Working || cancel.IsCancellationRequested) return;
                Set(new(SetupStep.NoPhone, null, []), StatusFor(Net.IsWirelessAdbSerial(serial), serial, SetupIssue.Error, null, adbAvailable: true));
            }
            return;
        }
        lock (_gate)
        {
            // Started meanwhile, or nobody is looking any more.
            if (State.Step == SetupStep.Working || cancel.IsCancellationRequested) return;
            _serial = serial;
            _oldPatch = oldPatch;
            Set(new(SetupStep.Ready, name, []), StatusFor(Net.IsWirelessAdbSerial(serial), serial, SetupIssue.None, "device", adbAvailable: true));
        }
    }

    async Task<bool> UnguardedAsync(string serial, CancellationToken cancel) =>
        (await engine.Net.AdbExecAsync(serial, Monitoring, null, Short, cancel)).Trim() == "false";

    async Task<string?> NameAsync(string serial, CancellationToken cancel)
    {
        foreach (var command in (string[])["getprop ro.vendor.oplus.market.name", "getprop ro.product.marketname",
            "settings get global device_name", "getprop ro.product.model"])
        {
            var said = (await engine.Net.AdbExecAsync(serial, command, null, Short, cancel)).Trim();
            var name = new string([.. said.Where(c => !char.IsControl(c)).Take(64)]).Trim();
            // An error is several lines, or "cmd: ..." while the phone still starts; a setting that is not there is "null".
            if (name.Length > 0 && name != "null" && !said.Contains('\n') && !said.Contains("Exception") && !said.StartsWith("cmd: ")) return name;
        }
        return null;
    }

    public void Run()
    {
        lock (_gate)
        {
            if (State.Step is not (SetupStep.Ready or SetupStep.Done or SetupStep.Failed)) return;
            if (NoAdb)
            {
                // Nothing to work on yet: the next look says whether it is there now.
                Set(new(SetupStep.NoPhone, null, []));
                return;
            }
            var (serial, name) = (_serial, State.PhoneName);
            Set(new(SetupStep.Working, name, [.. Enum.GetValues<SetupPart>().Select(p => new SetupItem(p, PartState.Waiting))]));
            engine.Run(() => WorkAsync(serial));
        }
    }

    void Mark(SetupPart part, PartState state, string? why = null) =>
        Set(State with { Items = [.. State.Items.Select(i => i.Part == part ? new SetupItem(part, state, why) : i)] });

    /// <summary>Why a part failed.</summary>
    sealed class Refused(string why) : Exception(why);

    async Task WorkAsync(string serial)
    {
        var cancel = engine.Stopping;
        Task<string> Ask(string command) => engine.Net.AdbExecAsync(serial, command, null, Short, cancel);

        // A change: a phone that guards its permissions says so here.
        async Task Do(string command)
        {
            if ((await Ask(command)).Contains("SecurityException")) throw new Refused(await UnguardedAsync(serial, cancel) ? "restart" : "guard");
        }

        // What is being tried, in fixed words for the log.
        var at = "";

        // Android 17 writes some of it down only a moment later, and a slow phone takes seconds.
        async Task Check(string command, string expected)
        {
            for (var tries = 0; !Regex.IsMatch(await Ask(command), expected, RegexOptions.Multiline); tries++)
            {
                if (tries == 75) throw new Refused("other");
                await Task.Delay(engine.Options.SetupEvery / 5, cancel);
            }
        }

        async Task Op(string op, string mode)
        {
            at = op;
            await Do($"appops set {App} {op} {mode}");
            await Check($"appops get {App} {op}", $@"\b{op}: {mode}\b");
        }

        var sdk = 0;
        var installed = false;

        async Task<bool> Present()
        {
            var apk = ApkPath().Matches(await Ask("pm path " + App)).Select(m => m.Groups[1].Value)
                .OrderByDescending(p => p.EndsWith("/base.apk", StringComparison.Ordinal)).FirstOrDefault();
            installed = apk is not null;
            var ours = engine.Options.PhoneApk;
            if (ours is null || !File.Exists(ours)) return installed ? true : throw new Refused("apk");
            byte[] bytes;
            try { bytes = await File.ReadAllBytesAsync(ours, cancel); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new Refused("apk"); }
            if (apk is not null && Hash().Match(await Ask("sha256sum " + apk)).Value == Convert.ToHexStringLower(SHA256.HashData(bytes))) return true;
            var said = await engine.Net.AdbExecAsync(serial, $"cmd package install -r -S {bytes.Length}", bytes, Install, cancel);
            // A newer one being there is fine, too.
            if (said.TrimStart().StartsWith("Success", StringComparison.Ordinal) || said.Contains("INSTALL_FAILED_VERSION_DOWNGRADE")) return installed = true;
            throw new Refused(
                said.Contains("UPDATE_INCOMPATIBLE") ? "signer"
                : said.Contains("INSUFFICIENT_STORAGE") ? "full"
                : said.Contains("OLDER_SDK") ? "old"
                : said.Contains("USER_RESTRICTED") || said.Contains("ABORTED") || said.Contains("VERIFICATION") ? "refused"
                : said.Contains("SecurityException") ? "guard"
                : "other");
        }

        async Task Work(SetupPart part)
        {
            switch (part)
            {
                case SetupPart.App:
                    at = "install";
                    await Present();
                    break;
                case SetupPart.Copy:
                    at = "READ_LOGS";
                    await Do($"pm grant {App} android.permission.READ_LOGS");
                    await Check("dumpsys package " + App, @"android\.permission\.READ_LOGS: granted=true");
                    await Op("SYSTEM_ALERT_WINDOW", "allow");
                    break;
                case SetupPart.Bar:
                    await Op("SYSTEM_ALERT_WINDOW", "allow");
                    break;
                case SetupPart.Codes:
                    if (sdk >= 35)
                    {
                        at = "RECEIVE_SENSITIVE_NOTIFICATIONS";
                        await Do($"cmd appops set --user 0 {App} RECEIVE_SENSITIVE_NOTIFICATIONS allow");
                        await Check($"cmd appops get --user 0 {App} RECEIVE_SENSITIVE_NOTIFICATIONS", @"RECEIVE_SENSITIVE_NOTIFICATIONS: allow\b");
                    }
                    at = "notification listener";
                    await Do("cmd notification allow_listener " + Listener);
                    await Check("settings get secure enabled_notification_listeners", $@"(^|:){App}/({App})?\.NoteListener(:|\s*$)");
                    break;
                case SetupPart.Awake:
                    // These are asked on the phone too, so they never fail this.
                    at = "battery whitelist";
                    foreach (var permission in sdk >= 33 ? ["READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "POST_NOTIFICATIONS"] : (string[])["READ_EXTERNAL_STORAGE"])
                        await Ask($"pm grant {App} android.permission.{permission}");
                    await Do("cmd deviceidle whitelist +" + App);
                    await Check("cmd deviceidle whitelist", $",{Regex.Escape(App)},");
                    // Android 10 does not take unused permissions back.
                    if (sdk >= 30) await Op("AUTO_REVOKE_PERMISSIONS_IF_UNUSED", "ignore");
                    break;
            }
        }

        string? lost = null;
        try
        {
            // Once more at the end for what failed for no known reason, and what that kept from being tried.
            for (var round = 0; round < 2; round++)
            {
                if (round == 1 && !State.Items.Any(i => i.Why == "other")) break;
                foreach (var part in Enum.GetValues<SetupPart>())
                {
                    if (round == 1 && State.Items.First(i => i.Part == part) is not ({ Why: "other" } or { State: PartState.Waiting })) continue;
                    Mark(part, PartState.Working);
                    string? why = null;
                    try
                    {
                        if (part == SetupPart.App)
                        {
                            at = "Android version";
                            if (!int.TryParse((await Ask("getprop ro.build.version.sdk")).Trim(), out sdk)) throw new Refused("other");
                            if (sdk < 29) throw new Refused("old");
                        }
                        await Work(part);
                    }
                    catch (Refused e) { why = e.Message; }
                    // Too slow, unlike a cable that came off.
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { why = "other"; }
                    // One broken answer does not mean that the phone is gone: that is looked up below.
                    catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException) { why = "other"; }
                    // A pulled cable or dropped Wi-Fi ADB link also just ends the answer: it then reads like a refusal.
                    var reason = why is null ? null : await LostReasonAsync(serial, cancel);
                    if (why is not null) engine.Store.Log($"set-up part {part}: {at}: {reason ?? why}");
                    if (reason is not null)
                    {
                        lost = reason;
                        throw new IOException(reason);
                    }
                    Mark(part, why is null ? PartState.Done : PartState.Failed, why);
                    if (part == SetupPart.App && why is not null && (why == "old" || !installed)) break;
                }
            }
            // The list is long: this scrolls to the switch.
            if (State.Items.Any(i => i.Why == "guard")) await Ask("am start -a android.settings.APPLICATION_DEVELOPMENT_SETTINGS --es :settings:fragment_args_key safecenter_prohibit_monitor");
            else if (installed) await Ask($"am start -n {App}/.MainActivity --ez ask true");
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            var gone = e is IOException or System.Net.Sockets.SocketException;
            var reason = lost ?? (gone ? await SafeLostReason(serial, cancel) : "other");
            lost = reason is "gone" or "offline" or "unauthorized" ? reason : null;
            engine.Store.Log("set-up", e);
            Set(State with { Items = [.. State.Items.Select(i => i.State == PartState.Done || i.State == PartState.Failed ? i : new SetupItem(i.Part, PartState.Failed, reason))] });
        }
        var ready = (await DevicesAsync(cancel)).Where(d => d.State == "device").Select(d => d.Serial).ToHashSet();
        bool drop;
        lock (_gate)
        {
            _known = ready;
            var done = State.Items.All(i => i.State == PartState.Done);
            drop = done && Net.IsWirelessAdbSerial(serial);
            _dropped = drop;
            _there = lost is null && !drop;
            Set(State with { Step = done ? SetupStep.Done : SetupStep.Failed });
        }
        if (drop) await DisconnectAsync(serial, cancel);
    }

    /// <summary>Lets Wi-Fi debugging go again once it has done its work. Set-up is done whether or not this works.</summary>
    async Task DisconnectAsync(string serial, CancellationToken cancel)
    {
        if (!WirelessAdb.TryParseEndpoint(serial, defaultPort: null, out var endpoint, out _))
        {
            // An mDNS name has no port: adb takes it as it lists it.
            if (!IsAllowedSerial(serial)) return;
            endpoint = serial;
        }
        try
        {
            if (await Task.Run(() => engine.Net.AdbExe, cancel) is not { } exe) return;
            var runner = ProcessRunner ?? WirelessAdb.RunProcessAsync;
            var (exit, _, _) = await runner(WirelessAdb.BuildDisconnectStartInfo(exe, engine.Net.AdbPort, endpoint), null, WirelessTimeout, cancel);
            if (exit != 0) engine.Store.Log("wireless disconnect failed");
        }
        catch (Exception e) when (!cancel.IsCancellationRequested) { engine.Store.Log("wireless disconnect", e); }
    }

    /// <summary>Why the phone is out of reach, or null when it is there.</summary>
    async Task<string?> LostReasonAsync(string serial, CancellationToken cancel)
    {
        var found = (await DevicesAsync(cancel)).FirstOrDefault(d => d.Serial == serial);
        if (found.Serial is null)
        {
            // One empty list can be a passing thing.
            await Task.Delay(engine.Options.SetupEvery / 5, cancel);
            found = (await DevicesAsync(cancel)).FirstOrDefault(d => d.Serial == serial);
            if (found.Serial is null) return "gone";
        }
        return found.State switch
        {
            "device" => null,
            "offline" => "offline",
            "unauthorized" or "authorizing" => "unauthorized",
            _ => "gone",
        };
    }

    async Task<string> SafeLostReason(string serial, CancellationToken cancel)
    {
        try { return await LostReasonAsync(serial, cancel) ?? "gone"; }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            return "gone";
        }
    }

    public Task<WirelessActionResult> PairAsync(string endpoint, string pairingCode, CancellationToken cancel = default)
    {
        if (!WirelessAdb.TryParseEndpoint(endpoint, defaultPort: null, out var parsed, out var endpointError))
            return Task.FromResult(FinishWireless(new(false, endpointError)));
        if (!WirelessAdb.TryNormalizePairingCode(pairingCode, out var code, out var codeError))
            return Task.FromResult(FinishWireless(new(false, codeError)));
        return RunWirelessAsync(
            isPair: true,
            stdinLine: code,
            build: exe => WirelessAdb.BuildPairStartInfo(exe, engine.Net.AdbPort, parsed),
            classify: (exit, stdout, stderr) => WirelessAdb.ClassifyPairResult(exit, stdout, stderr, code),
            cancel);
    }

    public Task<WirelessActionResult> ConnectAsync(string endpoint, CancellationToken cancel = default)
    {
        if (!WirelessAdb.TryParseEndpoint(endpoint, defaultPort: WirelessAdb.DefaultConnectPort, out var parsed, out var endpointError))
            return Task.FromResult(FinishWireless(new(false, endpointError)));
        return RunWirelessAsync(
            isPair: false,
            stdinLine: null,
            build: exe => WirelessAdb.BuildConnectStartInfo(exe, engine.Net.AdbPort, parsed),
            classify: WirelessAdb.ClassifyConnectResult,
            cancel);
    }

    WirelessActionResult FinishWireless(WirelessActionResult result, bool completedOperation = false)
    {
        lock (_gate)
        {
            // Invalid input must not release or overwrite another in-flight action.
            if (_wirelessBusy && !completedOperation) return result;
            _wirelessBusy = false;
            _lastMessage = result.Message;
            _lastSucceeded = result.Ok;
            SetStatus(WirelessStatus with { Working = false, LastMessage = result.Message, LastSucceeded = result.Ok });
        }
        return result;
    }

    async Task<WirelessActionResult> RunWirelessAsync(
        bool isPair,
        string? stdinLine,
        Func<string, ProcessStartInfo> build,
        Func<int, string, string, WirelessActionResult> classify,
        CancellationToken cancel)
    {
        lock (_gate)
        {
            if (_wirelessBusy)
                return new(false, "Wait for the current wireless step to finish.");
            _wirelessBusy = true;
            _lastMessage = isPair ? "Pairing…" : "Connecting…";
            _lastSucceeded = false;
            SetStatus(WirelessStatus with { Working = true, LastMessage = _lastMessage, LastSucceeded = false });
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, engine.Stopping);
        var token = linked.Token;
        WirelessActionResult result;
        try
        {
            var exe = await Task.Run(() => engine.Net.AdbExe, token).ConfigureAwait(false);
            if (exe is null)
            {
                result = new(false, "adb is not installed on this laptop.");
            }
            else if (ProcessRunner is null && !await engine.Net.EnsureAdbReadyAsync(token).ConfigureAwait(false))
            {
                result = new(false, "Could not start the adb server.");
            }
            else
            {
                var info = build(exe);
                var runner = ProcessRunner ?? WirelessAdb.RunProcessAsync;
                var (exitCode, stdout, stderr) = await runner(info, stdinLine, WirelessTimeout, token).ConfigureAwait(false);
                result = classify(exitCode, stdout, stderr);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            result = new(false, isPair ? "Pairing timed out. Check both devices are on the same Wi-Fi." : "Connection timed out. Check both devices are on the same Wi-Fi.");
        }
        catch (OperationCanceledException)
        {
            result = new(false, "Cancelled.");
        }
        catch (Exception e)
        {
            // Store.Log writes only exception type and HResult — never message, endpoint secrets, or pairing code.
            engine.Store.Log(isPair ? "wireless pair" : "wireless connect", e);
            result = new(false, isPair ? "Pairing failed." : "Could not connect over Wi-Fi debugging.");
        }

        FinishWireless(result, completedOperation: true);
        if (!isPair && result.Ok && !token.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (State.Step == SetupStep.Failed && !NoAdb) _there = false;
                _dropped = false;
            }
            try { await LookAsync(token, wait: true).ConfigureAwait(false); }
            catch (Exception e) when (!token.IsCancellationRequested) { engine.Store.Log("set-up look", e); }
        }
        return result;
    }
}
