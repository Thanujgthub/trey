using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using static Trey.Core.Tests.Rig;

namespace Trey.Core.Tests;

/// <summary>An adb server with one phone on the cable that runs the few commands of the set-up.</summary>
internal sealed class FakeShell : IDisposable
{
    readonly TcpListener _listener;

    public volatile string Serial = "abc123", Status = "device";
    /// <summary>Optional extra wireless entry returned alongside <see cref="Serial"/> in host:devices.</summary>
    public volatile string? ExtraLine;
    public volatile string TransportSerial = "";
    public int Sdk = 35;
    public string? Installed;
    public string Refusal = "", Guarded = "no such thing", PullAt = "no such thing";
    /// <summary>What realme's switch leaves behind.</summary>
    public volatile string Monitoring = "";
    public bool Nonsense;
    public bool FailTransport;
    /// <summary>This often a setting is still the old one.</summary>
    public int Behind;
    /// <summary>This often the grant, or the overlay setting, cannot be read back yet.</summary>
    public int LogsLate, OverlayLate;
    /// <summary>After a command with this in it, the next device list comes empty.</summary>
    public string BlankAfter = "no such thing";
    /// <summary>After a command with this in it, the next one is refused by adb, once.</summary>
    public string RefuseAfter = "no such thing";
    volatile bool _blank, _refuse;
    public string Patch = "";
    public readonly List<string> Commands = [];
    readonly HashSet<string> _set = [];

    public FakeShell(int port = 0)
    {
        _listener = new(IPAddress.Loopback, port);
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public bool Ran(string part) { lock (Commands) return Commands.Any(c => c.Contains(part)); }
    public string Opened { get { lock (Commands) return Commands.Last(c => c.StartsWith("am start ")); } }

    async Task AcceptAsync()
    {
        try { while (true) _ = ServeAsync(await _listener.AcceptTcpClientAsync()); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
    }

    async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            async Task<string> Read()
            {
                var head = new byte[4];
                await stream.ReadExactlyAsync(head);
                var body = new byte[Convert.ToInt32(Encoding.ASCII.GetString(head), 16)];
                await stream.ReadExactlyAsync(body);
                return Encoding.ASCII.GetString(body);
            }
            Task Say(string text) => stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();

            var first = await Read();
            if (first == "host:devices")
            {
                var list = (ExtraLine is { Length: > 0 } extra ? extra + "\n" : "")
                    + (Status.Length == 0 ? "" : $"{Serial}\t{Status}\n");
                if (_blank) (_blank, list) = (false, "");
                await Say($"OKAY{list.Length:x4}{list}");
                return;
            }
            var allowed = TransportSerial.Length > 0 ? TransportSerial : Serial;
            if (FailTransport || first != "host:transport:" + allowed || Status != "device") { await Say("FAIL0000"); return; }
            if (_refuse) { _refuse = false; await Say("FAIL0000"); return; }
            await Say("OKAY");
            var command = (await Read())["exec:".Length..];
            await Say("OKAY");
            lock (Commands) Commands.Add(command);
            if (command.Contains(BlankAfter)) _blank = true;
            if (command.Contains(RefuseAfter)) (RefuseAfter, _refuse) = ("no such thing", true);
            if (command.Contains(PullAt))
            {
                Status = "";
                return;
            }
            if (command.StartsWith("cmd package install"))
            {
                var bytes = new byte[int.Parse(command.Split(' ')[^1])];
                await stream.ReadExactlyAsync(bytes);
                if (Refusal.Length == 0) Installed = Convert.ToHexStringLower(SHA256.HashData(bytes));
                await Say(Refusal.Length == 0 ? "Success\n" : $"Failure [{Refusal}]\n");
                return;
            }
            await Say(Answer(command));
        }
        catch (Exception e) when (e is IOException or SocketException) { }
    }

    string Answer(string command)
    {
        if (command == "getprop ro.build.version.sdk") return Sdk + "\n";
        if (command == "getprop ro.product.marketname") return "realme Demo\n";
        if (command == "getprop persist.sys.permission.enable") return Monitoring + "\n";
        if (command == "getprop ro.build.version.security_patch") return Patch + "\n";
        if (command.StartsWith("getprop")) return "\n";
        if (Nonsense) return command.StartsWith("pm path") ? "package:/data/app/x; reboot.apk\n" : "<<\0 what?\nnot the answer";
        if (command.StartsWith("pm path")) return Installed is null ? "" : "package:/data/app/~~Ab1==/app.trey-Cd2==/base.apk\n";
        if (command.StartsWith("sha256sum")) return $"{Installed}  {command.Split(' ')[1]}\n";
        var words = command.Split(' ');
        lock (_set)
        {
            var change = command.StartsWith("pm grant") || command.Contains("appops set") || command.Contains("allow_listener") || command.Contains("whitelist +");
            if (change)
            {
                if (command.Contains(Guarded)) return "java.lang.SecurityException: grantRuntimePermission\n\tat somewhere\n";
                _set.Add(command.Contains("appops set") ? words[^2] + ": " + words[^1] : words[^1]);
                return "";
            }
            if (command.StartsWith("dumpsys")) return "  runtime permissions:\n" + (_set.Contains("android.permission.READ_LOGS") && LogsLate-- <= 0 ? "    android.permission.READ_LOGS: granted=true\n" : "");
            if (command.StartsWith("appops get") && words[^1] == "SYSTEM_ALERT_WINDOW" && OverlayLate-- > 0) return "No operations.";
            if (command.Contains("appops get")) return _set.FirstOrDefault(s => s.StartsWith(words[^1] + ":")) ?? "No operations.";
            if (command.StartsWith("settings get secure"))
                return "other/.Listener" + (_set.Contains("app.trey/app.trey.NoteListener") && Behind-- <= 0 ? ":app.trey/app.trey.NoteListener\n" : "\n");
            if (command == "cmd deviceidle whitelist") return _set.Contains("+app.trey") ? "system-excidle,com.a,1000\nuser,app.trey,10234\n" : "";
            return "";
        }
    }

    public void Dispose() => _listener.Stop();
}

public class SetupTests
{
    sealed class Cable : IAsyncDisposable
    {
        public readonly FakeShell Shell = new();
        public readonly Rig Rig;
        public IPhoneSetup Setup => Rig.Engine.Setup;
        public SetupState State => Setup.State;
        public readonly byte[] Apk = Bytes(300_000);

        public Cable(bool apk = true)
        {
            Rig = new Rig(paired: false, (o, _) => o with
            {
                AdbPort = Shell.Port, SetupEvery = TimeSpan.FromMilliseconds(50),
                PhoneApk = apk ? Path.Combine(o.DataFolder, "Trey.apk") : null,
            });
            File.WriteAllBytes(Path.Combine(Rig.Data, "Trey.apk"), Apk);
        }

        public async Task<SetupState> Run(int seconds = 15)
        {
            if (Rig.Engine is null) Rig.Start();
            Setup.Watch(true);
            await Until(() => State.Step is SetupStep.Ready or SetupStep.Done or SetupStep.Failed);
            Setup.Run();
            await Until(() => State.Step is SetupStep.Done or SetupStep.Failed, seconds);
            return State;
        }

        public string Parts => string.Join(' ', State.Items.Select(i => i.State == PartState.Done ? "ok" : i.State == PartState.Failed ? i.Why : "-"));

        public async ValueTask DisposeAsync()
        {
            await Rig.DisposeAsync();
            Shell.Dispose();
        }
    }

    [Theory]
    [InlineData(29)]
    [InlineData(33)]
    [InlineData(35)]
    public async Task SetsAPhoneUp(int sdk)
    {
        await using var cable = new Cable();
        cable.Shell.Sdk = sdk;
        var state = await cable.Run();
        Assert.Equal((SetupStep.Done, "realme Demo"), (state.Step, state.PhoneName));
        Assert.Equal("ok ok ok ok ok", cable.Parts);
        Assert.Equal(Hash(cable.Apk), cable.Shell.Installed!.ToUpperInvariant());
        Assert.Equal(sdk >= 35, cable.Shell.Ran("RECEIVE_SENSITIVE_NOTIFICATIONS"));
        Assert.Equal(sdk >= 33, cable.Shell.Ran("POST_NOTIFICATIONS"));
        Assert.Equal(sdk < 33, cable.Shell.Ran("READ_EXTERNAL_STORAGE"));
        Assert.Equal("am start -n app.trey/.MainActivity --ez ask true", cable.Shell.Commands[^1]);

        // The same file is not installed again.
        cable.Shell.Commands.Clear();
        cable.Setup.Run();
        await Until(() => cable.State.Step == SetupStep.Done);
        Assert.False(cable.Shell.Ran("package install"));
    }

    [Theory]
    [InlineData("INSTALL_FAILED_UPDATE_INCOMPATIBLE: signatures do not match", "signer")]
    [InlineData("INSTALL_FAILED_USER_RESTRICTED", "refused")]
    [InlineData("INSTALL_FAILED_ABORTED", "refused")]
    [InlineData("INSTALL_FAILED_VERIFICATION_FAILURE", "refused")]
    [InlineData("INSTALL_FAILED_INSUFFICIENT_STORAGE", "full")]
    [InlineData("INSTALL_FAILED_INVALID_APK", "other")]
    public async Task AnInstallThatFails(string refusal, string why)
    {
        await using var cable = new Cable();
        cable.Shell.Refusal = refusal;
        // Without Trey on the phone nothing else is tried.
        Assert.Equal(SetupStep.Failed, (await cable.Run()).Step);
        Assert.Equal(why + " - - - -", cable.Parts);
        Assert.False(cable.Shell.Ran("am start"));
        // With an older one there the rest is still done.
        cable.Shell.Installed = new string('a', 64);
        cable.Setup.Run();
        await Until(() => cable.State.Step == SetupStep.Failed && cable.State.Items[4].State == PartState.Done);
        Assert.Equal(why + " ok ok ok ok", cable.Parts);
    }

    [Fact]
    public async Task ANewerTreyOnThePhoneIsFine()
    {
        await using var cable = new Cable();
        (cable.Shell.Installed, cable.Shell.Refusal) = (new string('a', 64), "INSTALL_FAILED_VERSION_DOWNGRADE");
        Assert.Equal(SetupStep.Done, (await cable.Run()).Step);
    }

    [Theory]
    [InlineData(null, "apk - - - -", false)]
    [InlineData("there", "ok ok ok ok ok", false)]
    public async Task WithoutTheAppThatCameWithTrey(string? installed, string parts, bool install)
    {
        await using var cable = new Cable(apk: false);
        cable.Shell.Installed = installed;
        await cable.Run();
        Assert.Equal(parts, cable.Parts);
        Assert.Equal(install, cable.Shell.Ran("package install"));
    }

    [Theory]
    [InlineData(null, "apk - - - -")]
    [InlineData("there", "apk ok ok ok ok")]
    public async Task WithAnAppThatCannotBeRead(string? installed, string parts)
    {
        await using var cable = new Cable();
        cable.Shell.Installed = installed;
        using var held = new FileStream(Path.Combine(cable.Rig.Data, "Trey.apk"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await cable.Run();
        Assert.Equal(parts, cable.Parts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutAnyAdb(bool serverStarts)
    {
        // Nobody listens there any more.
        var gone = new FakeShell();
        var port = gone.Port;
        gone.Dispose();
        var exe = "";
        await using var rig = new Rig(paired: false, (o, _) =>
        {
            exe = Path.Combine(o.DataFolder, "adb.exe");
            return o with { AdbPort = port, SetupEvery = TimeSpan.FromMilliseconds(50), Adb = () => exe };
        });
        var setup = rig.Start().Setup;
        bool Lacks() => setup.State.Step == SetupStep.Failed && setup.State.Items.Count(i => i.Why == "adb") == 1 && setup.State.Items[0].Why == "adb";
        setup.Watch(true);
        await Until(Lacks);

        // Trying again looks again, and still says so.
        var steps = new List<SetupStep>();
        setup.Changed += () => { lock (steps) steps.Add(setup.State.Step); };
        setup.Run();
        await Until(() => { lock (steps) return steps.Count >= 2; });
        await Until(Lacks);

        // It goes on by itself, whichever of the two comes.
        if (serverStarts)
        {
            using var shell = new FakeShell(port);
            await Until(() => setup.State is { Step: SetupStep.Ready, PhoneName: "realme Demo" });
        }
        else
        {
            File.WriteAllText(exe, "not really");
            await Until(() => setup.State.Step == SetupStep.NoPhone);
            await Task.Delay(300);
            Assert.Equal(SetupStep.NoPhone, setup.State.Step);
        }
    }

    [Fact]
    public async Task APhoneThatWritesItDownLater()
    {
        await using var cable = new Cable();
        cable.Shell.Behind = 3;
        Assert.Equal(SetupStep.Done, (await cable.Run()).Step);
    }

    [Fact]
    public async Task ASlowPhoneIsWaitedFor()
    {
        await using var cable = new Cable();
        (cable.Shell.LogsLate, cable.Shell.OverlayLate) = (12, 40);
        Assert.Equal(SetupStep.Done, (await cable.Run()).Step);
    }

    [Fact]
    public async Task APermissionThatNeverComesFailsAndIsLogged()
    {
        await using var cable = new Cable();
        (cable.Shell.Serial, cable.Shell.LogsLate) = ("192.168.1.23:41235", int.MaxValue);
        Assert.Equal(SetupStep.Failed, (await cable.Run(seconds: 60)).Step);
        Assert.Equal("ok other ok ok ok", cable.Parts);
        // Tried once more at the end.
        lock (cable.Shell.Commands) Assert.Equal(2, cable.Shell.Commands.Count(c => c.StartsWith("pm grant app.trey android.permission.READ_LOGS")));
        var log = File.ReadAllText(Path.Combine(cable.Rig.Data, "trey.log"));
        Assert.Contains("set-up part Copy: READ_LOGS: other", log);
        Assert.DoesNotContain("192.168", log);
        Assert.DoesNotContain("realme", log);
    }

    [Fact]
    public async Task OneEmptyDeviceListIsNotAGonePhone()
    {
        await using var cable = new Cable();
        (cable.Shell.Guarded, cable.Shell.BlankAfter) = ("READ_LOGS", "pm grant app.trey android.permission.READ_LOGS");
        await cable.Run();
        Assert.Equal("ok guard ok ok ok", cable.Parts);
    }

    [Fact]
    public async Task OneBrokenAnswerIsNotAGonePhone()
    {
        await using var cable = new Cable();
        cable.Shell.RefuseAfter = "pm grant app.trey android.permission.READ_LOGS";
        Assert.Equal(SetupStep.Done, (await cable.Run()).Step);
        Assert.Contains("set-up part Copy: READ_LOGS: other", File.ReadAllText(Path.Combine(cable.Rig.Data, "trey.log")));
    }

    [Theory]
    [InlineData("2026-04-05", true)]
    [InlineData("2026-05-01", false)]
    [InlineData("2026-10-05", false)]
    [InlineData("", false)]
    [InlineData("2026-4-5", false)]
    [InlineData("soon", false)]
    public async Task TellsAnOldSecurityPatch(string patch, bool old)
    {
        await using var cable = new Cable();
        cable.Shell.Patch = patch;
        await cable.Run();
        Assert.Equal(old, ((IWirelessPhoneSetup)cable.Setup).WirelessStatus.OldSecurityPatch);
    }

    [Fact]
    public async Task AnOldPhoneIsLeftAlone()
    {
        await using var cable = new Cable();
        cable.Shell.Sdk = 28;
        await cable.Run();
        Assert.Equal("old - - - -", cable.Parts);
        Assert.False(cable.Shell.Ran("pm "));
    }

    [Theory]
    [InlineData("READ_LOGS", "ok guard ok ok ok")]
    [InlineData("SYSTEM_ALERT_WINDOW", "ok guard guard ok ok")]
    [InlineData("allow_listener", "ok ok ok guard ok")]
    [InlineData("whitelist", "ok ok ok ok guard")]
    [InlineData("READ_MEDIA", "ok ok ok ok ok")]
    public async Task APhoneThatGuardsItsPermissions(string guarded, string parts)
    {
        await using var cable = new Cable();
        cable.Shell.Guarded = guarded;
        await cable.Run();
        Assert.Equal(parts, cable.Parts);
    }

    [Fact]
    public async Task GoesOnOnceTheSwitchIsOn()
    {
        await using var cable = new Cable();
        (cable.Shell.Guarded, cable.Shell.Monitoring) = ("app.trey", "true");
        await cable.Run();
        Assert.Equal("ok guard guard guard guard", cable.Parts);
        // It shows where the switch is, and waits for it.
        Assert.StartsWith("am start -a android.settings.APPLICATION_DEVELOPMENT_SETTINGS", cable.Shell.Opened);
        await Task.Delay(300);
        Assert.Equal(SetupStep.Failed, cable.State.Step);

        (cable.Shell.Guarded, cable.Shell.Monitoring) = ("no such thing", "false");
        await Until(() => cable.State.Step == SetupStep.Done);
        Assert.Equal("am start -n app.trey/.MainActivity --ez ask true", cable.Shell.Opened);
    }

    [Fact]
    public async Task ThatStillRefusesWithTheSwitchOn()
    {
        await using var cable = new Cable();
        (cable.Shell.Guarded, cable.Shell.Monitoring) = ("app.trey", "false");
        await cable.Run();
        Assert.Equal("ok restart restart restart restart", cable.Parts);
        // Trying again by itself would never end.
        cable.Shell.Commands.Clear();
        await Task.Delay(300);
        Assert.Empty(cable.Shell.Commands);
    }

    [Theory]
    [InlineData("package install", "gone gone gone gone gone")]
    [InlineData("READ_LOGS", "ok gone gone gone gone")]
    [InlineData("enabled_notification_listeners", "ok ok ok gone gone")]
    public async Task ThePulledCable(string at, string parts)
    {
        await using var cable = new Cable();
        cable.Shell.PullAt = at;
        Assert.Equal(SetupStep.Failed, (await cable.Run()).Step);
        Assert.Equal(parts, cable.Parts);
        // It says so until a phone is there again.
        await Task.Delay(300);
        Assert.Equal(SetupStep.Failed, cable.State.Step);
        (cable.Shell.PullAt, cable.Shell.Status) = ("no such thing", "device");
        await Task.Delay(300);
        Assert.Equal(SetupStep.Failed, cable.State.Step);
        cable.Setup.Run();
        await Until(() => cable.State.Step == SetupStep.Done);
    }

    [Fact]
    public async Task AnswersThatAreNonsense()
    {
        await using var cable = new Cable();
        cable.Shell.Nonsense = true;
        // Every part waits its full time, twice.
        await cable.Run(seconds: 90);
        // The path it made up is not put into a command; the install goes through and nothing can be read back.
        Assert.False(cable.Shell.Ran("reboot"));
        Assert.Equal("ok other other other other", cable.Parts);
    }

    [Fact]
    public async Task FollowsWhatIsOnTheCable()
    {
        await using var cable = new Cable();
        cable.Shell.Status = "";
        var engine = cable.Rig.Start();
        var changes = 0;
        engine.Setup.Changed += () => Interlocked.Increment(ref changes);
        engine.Setup.Run();
        Assert.Equal(SetupStep.NoPhone, cable.State.Step);
        engine.Setup.Watch(true);
        cable.Shell.Status = "unauthorized";
        await Until(() => cable.State.Step == SetupStep.NotAllowed);
        cable.Shell.Status = "device";
        await Until(() => cable.State.Step == SetupStep.Ready && cable.State.PhoneName == "realme Demo");
        await cable.Run();
        await Task.Delay(300);
        Assert.Equal(SetupStep.Done, cable.State.Step);

        // Its page opened again offers it again.
        engine.Setup.Watch(false);
        engine.Setup.Watch(true);
        await Until(() => cable.State.Step == SetupStep.Ready && cable.State.PhoneName == "realme Demo");
        await cable.Run();
        cable.Shell.Status = "";
        await Until(() => cable.State.Step == SetupStep.NoPhone);
        Assert.Empty(cable.State.Items);
        Assert.True(changes > 0);

        // An emulator is no phone on the cable.
        (cable.Shell.Serial, cable.Shell.Status) = ("emulator-5554", "device");
        await Task.Delay(300);
        Assert.Equal(SetupStep.NoPhone, cable.State.Step);
        engine.Setup.Watch(false);
        cable.Shell.Serial = "abc123";
        await Task.Delay(300);
        Assert.Equal(SetupStep.NoPhone, cable.State.Step);
    }
}
