using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Trey.Core;

/// <summary>Sets a phone up over the cable (section 11), talking to the adb server itself.</summary>
internal sealed partial class PhoneSetup(TreyEngine engine) : IPhoneSetup
{
    const string App = "app.trey", Listener = App + "/" + App + ".NoteListener";
    /// <summary>realme, OnePlus and OPPO: "false" once their switch "Disable permission monitoring" is on.</summary>
    const string Monitoring = "getprop persist.sys.permission.enable";
    static readonly TimeSpan Short = TimeSpan.FromSeconds(20), Install = TimeSpan.FromMinutes(3);

    readonly Lock _gate = new();
    CancellationTokenSource? _watching;
    string _serial = "";
    /// <summary>The phone was seen since it was finished with: when it goes now, it was unplugged.</summary>
    bool _there;

    public SetupState State { get; private set; } = new(SetupStep.NoPhone, null, []);
    public event Action? Changed;

    // What a phone says goes into a command only when it looks like this.
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z")] private static partial Regex Serial();
    [GeneratedRegex(@"^package:(/[A-Za-z0-9._~=/+-]+\.apk)\r?$", RegexOptions.Multiline)] private static partial Regex ApkPath();
    [GeneratedRegex(@"^[0-9a-f]{64}(?=\s)")] private static partial Regex Hash();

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

    void Set(SetupState state)
    {
        lock (_gate)
        {
            if (state.Step == State.Step && state.PhoneName == State.PhoneName && state.Items.SequenceEqual(State.Items)) return;
            State = state;
            engine.Events.Post(() => Changed?.Invoke());
        }
    }

    async Task<List<(string Serial, string State)>> DevicesAsync(CancellationToken cancel) =>
        [.. (await engine.Net.AdbListAsync(cancel))
            .Where(d => Serial().IsMatch(d.Serial) && d.Serial.StartsWith("emulator-", StringComparison.Ordinal) == engine.Options.Emulators)];

    /// <summary>It never came to a phone: there is no adb to reach one with.</summary>
    bool NoAdb => State.Items.Any(i => i.Why == "adb");

    async Task LookAsync(CancellationToken cancel)
    {
        if (State.Step == SetupStep.Working) return;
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
                Set(new(SetupStep.Failed, null, [.. Enum.GetValues<SetupPart>().Select(p => p == SetupPart.App ? new SetupItem(p, PartState.Failed, "adb") : new SetupItem(p, PartState.Waiting))]));
                return;
            }
            var same = devices.Any(d => d.Serial == _serial);
            if (State.Step is SetupStep.Done or SetupStep.Failed && !NoAdb)
            {
                _there |= same;
                if (same || !_there && devices.Count == 0) return;
            }
            serial = devices.FirstOrDefault(d => d.State == "device" && d.Serial == _serial).Serial
                ?? devices.FirstOrDefault(d => d.State == "device").Serial ?? "";
            if (serial.Length == 0)
            {
                var asks = devices.Any(d => d.State is "unauthorized" or "authorizing");
                Set(new(asks ? SetupStep.NotAllowed : SetupStep.NoPhone, null, []));
                return;
            }
            if (State.Step == SetupStep.Ready && serial == _serial) return;
        }
        var name = await NameAsync(serial, cancel);
        lock (_gate)
        {
            // Started meanwhile, or nobody is looking any more.
            if (State.Step == SetupStep.Working || cancel.IsCancellationRequested) return;
            _serial = serial;
            Set(new(SetupStep.Ready, name, []));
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

        // Android 17 writes some of it down only a moment later.
        async Task Check(string command, string expected)
        {
            for (var tries = 0; !Regex.IsMatch(await Ask(command), expected, RegexOptions.Multiline); tries++)
            {
                if (tries == 10) throw new Refused("other");
                await Task.Delay(engine.Options.SetupEvery / 5, cancel);
            }
        }

        async Task Op(string op, string mode)
        {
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
                    await Present();
                    break;
                case SetupPart.Copy:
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
                        await Do($"cmd appops set --user 0 {App} RECEIVE_SENSITIVE_NOTIFICATIONS allow");
                        await Check($"cmd appops get --user 0 {App} RECEIVE_SENSITIVE_NOTIFICATIONS", @"RECEIVE_SENSITIVE_NOTIFICATIONS: allow\b");
                    }
                    await Do("cmd notification allow_listener " + Listener);
                    await Check("settings get secure enabled_notification_listeners", $@"(^|:){App}/({App})?\.NoteListener(:|\s*$)");
                    break;
                case SetupPart.Awake:
                    // These are asked on the phone too, so they never fail this.
                    foreach (var permission in sdk >= 33 ? ["READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "POST_NOTIFICATIONS"] : (string[])["READ_EXTERNAL_STORAGE"])
                        await Ask($"pm grant {App} android.permission.{permission}");
                    await Do("cmd deviceidle whitelist +" + App);
                    await Check("cmd deviceidle whitelist", $",{Regex.Escape(App)},");
                    // Android 10 does not take unused permissions back.
                    if (sdk >= 30) await Op("AUTO_REVOKE_PERMISSIONS_IF_UNUSED", "ignore");
                    break;
            }
        }

        async Task<bool> Gone() => !(await DevicesAsync(cancel)).Any(d => d.Serial == serial && d.State == "device");

        var gone = false;
        try
        {
            foreach (var part in Enum.GetValues<SetupPart>())
            {
                Mark(part, PartState.Working);
                string? why = null;
                try
                {
                    if (part == SetupPart.App)
                    {
                        if (!int.TryParse((await Ask("getprop ro.build.version.sdk")).Trim(), out sdk)) throw new Refused("other");
                        if (sdk < 29) throw new Refused("old");
                    }
                    await Work(part);
                }
                catch (Refused e) { why = e.Message; }
                // Too slow, unlike a cable that came off.
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { why = "other"; }
                // A pulled cable also just ends the answer: it then reads like a refusal.
                if (why is not null && await Gone()) throw new IOException("gone");
                Mark(part, why is null ? PartState.Done : PartState.Failed, why);
                if (part == SetupPart.App && why is not null && (why == "old" || !installed)) break;
            }
            // The list is long: this scrolls to the switch.
            if (State.Items.Any(i => i.Why == "guard")) await Ask("am start -a android.settings.APPLICATION_DEVELOPMENT_SETTINGS --es :settings:fragment_args_key safecenter_prohibit_monitor");
            else if (installed) await Ask($"am start -n {App}/.MainActivity --ez ask true");
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            gone = e is IOException or System.Net.Sockets.SocketException;
            engine.Store.Log("set-up", e);
            Set(State with { Items = [.. State.Items.Select(i => i.State == PartState.Done || i.State == PartState.Failed ? i : new SetupItem(i.Part, PartState.Failed, gone ? "gone" : "other"))] });
        }
        lock (_gate)
        {
            _there = !gone;
            Set(State with { Step = State.Items.All(i => i.State == PartState.Done) ? SetupStep.Done : SetupStep.Failed });
        }
    }
}
