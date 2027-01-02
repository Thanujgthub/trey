using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using static Trey.Core.Tests.Rig;

namespace Trey.Core.Tests;

public class WirelessAdbTests
{
    [Fact]
    public async Task InvalidInputDoesNotReleaseAnInFlightWirelessAction()
    {
        using var shell = new FakeShell();
        var fakeAdb = "";
        await using var rig = new Rig(paired: false, (o, _) =>
        {
            fakeAdb = Path.Combine(o.DataFolder, "adb.exe");
            return o with { AdbPort = shell.Port, Adb = () => fakeAdb };
        });
        File.WriteAllText(fakeAdb, "fake");
        var setup = Assert.IsType<PhoneSetup>(rig.Start().Setup);
        var completion = new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        setup.ProcessRunner = (_, _, _, _) => { calls++; return completion.Task; };
        var pending = setup.ConnectAsync("192.168.1.23:41235");
        try
        {
            Assert.True(setup.WirelessStatus.Working);
            await Until(() => calls == 1);
            Assert.False((await setup.PairAsync("invalid endpoint", "123456")).Ok);
            Assert.True(setup.WirelessStatus.Working);
            Assert.False((await setup.ConnectAsync("192.168.1.23:41236")).Ok);
            Assert.Equal(1, calls);
        }
        finally
        {
            completion.TrySetResult((1, "", "connection refused"));
            await pending;
        }
        Assert.False(setup.WirelessStatus.Working);
    }

    [Theory]
    [InlineData("192.168.1.11:5555", true)]
    [InlineData("[fe80::1]:5555", true)]
    [InlineData("adb-R58M123456-xyz._adb-tls-connect._tcp", true)]
    [InlineData("abc123", false)]
    [InlineData("10BD1L0NXN00055", false)]
    [InlineData("emulator-5554", false)]
    public void ClassifiesWirelessAdbSerials(string serial, bool wireless)
    {
        Assert.Equal(wireless, Net.IsWirelessAdbSerial(serial));
    }

    [Theory]
    [InlineData("10BD1L0NXN00055", true)]
    [InlineData("abc_123-def.4", true)]
    [InlineData("192.168.1.11:5555", true)]
    [InlineData("[::1]:41235", true)]
    [InlineData("[fe80::1]:37123", true)]
    [InlineData("phone.local:5555", true)]
    [InlineData("adb-R58M123456-xyz123._adb-tls-connect._tcp", true)]
    [InlineData("", false)]
    [InlineData("-s", false)]
    [InlineData("abc;reboot", false)]
    [InlineData("abc def", false)]
    [InlineData("192.168.1.11:0", false)]
    [InlineData("192.168.1.11:65536", false)]
    [InlineData("[:::]:5555", false)]
    [InlineData("[::]:5555", false)]
    [InlineData("[::::1]:5555", false)]
    [InlineData("[1:2:3:4:5:6:7:8:9]:5555", false)]
    [InlineData(" [::1]:5555", false)]
    [InlineData("adb-R58M123456._adb-tls-pairing._tcp", false)]
    public void ValidatesSetupSerials(string serial, bool allowed)
    {
        Assert.Equal(allowed, PhoneSetup.IsAllowedSerial(serial));
    }

    [Fact]
    public void RejectsOverlongSerial()
    {
        Assert.False(PhoneSetup.IsAllowedSerial(new string('a', 129)));
    }

    [Fact]
    public void ParsesAdbDevicesWithCrLfAndNoise()
    {
        const string raw = "\r\n10BD1L0NXN00055\tdevice\r\n\r\nbadline\n192.168.1.11:5555\toffline \r\nadb-x._adb-tls-connect._tcp\tunauthorized\n";
        var parsed = Net.ParseAdbDevices(raw);
        Assert.Equal(
            [("10BD1L0NXN00055", "device"), ("192.168.1.11:5555", "offline"), ("adb-x._adb-tls-connect._tcp", "unauthorized")],
            parsed);
    }

    [Fact]
    public async Task UsbEnumerationExcludesWirelessWhileSetupIncludesIt()
    {
        using var shell = new FakeShell
        {
            Serial = "10BD1L0NXN00055",
            Status = "device",
            ExtraLine = "192.168.1.11:5555\tdevice\nadb-R58M-xyz._adb-tls-connect._tcp\tdevice",
        };
        await using var rig = new Rig(paired: false, (o, _) => o with { AdbPort = shell.Port, SetupEvery = TimeSpan.FromMilliseconds(50) });
        var engine = rig.Start();

        // Cable-only APIs must never mislabel wireless ADB as USB Lane.Cable.
        Assert.Equal(["10BD1L0NXN00055"], await engine.Net.AdbDevicesAsync(CancellationToken.None));
        Assert.Equal([("10BD1L0NXN00055", "device")], await engine.Net.AdbListAsync(CancellationToken.None));

        // Combined API used by setup sees both USB and wireless transports.
        var all = await engine.Net.AdbAllListAsync(CancellationToken.None);
        Assert.Contains(("10BD1L0NXN00055", "device"), all);
        Assert.Contains(("192.168.1.11:5555", "device"), all);
        Assert.Contains(("adb-R58M-xyz._adb-tls-connect._tcp", "device"), all);

        // Setup prefers USB when both USB and wireless are ready.
        engine.Setup.Watch(true);
        await Until(() => engine.Setup.State.Step == SetupStep.Ready);
        var wireless = Assert.IsAssignableFrom<IWirelessPhoneSetup>(engine.Setup);
        Assert.False(wireless.WirelessStatus.IsWireless);
        Assert.Equal("10BD1L0NXN00055", wireless.WirelessStatus.Serial);
    }

    [Theory]
    [InlineData("192.168.1.11:5555")]
    [InlineData("adb-R58M123456-xyz._adb-tls-connect._tcp")]
    [InlineData("[fe80::1]:41235")]
    public async Task SetupRunsOverAuthorizedWirelessTransport(string wirelessSerial)
    {
        using var shell = new FakeShell { Serial = wirelessSerial, Status = "device", Sdk = 35 };
        var apk = Bytes(10_000);
        await using var rig = new Rig(paired: false, (o, _) => o with
        {
            AdbPort = shell.Port,
            SetupEvery = TimeSpan.FromMilliseconds(50),
            PhoneApk = Path.Combine(o.DataFolder, "Trey.apk"),
        });
        File.WriteAllBytes(Path.Combine(rig.Data, "Trey.apk"), apk);
        var engine = rig.Start();
        var wireless = Assert.IsAssignableFrom<IWirelessPhoneSetup>(engine.Setup);

        engine.Setup.Watch(true);
        await Until(() => engine.Setup.State is { Step: SetupStep.Ready, PhoneName: "realme Demo" });
        Assert.True(wireless.WirelessStatus.IsWireless);
        Assert.Equal(wirelessSerial, wireless.WirelessStatus.Serial);
        Assert.Equal(SetupIssue.None, wireless.WirelessStatus.Issue);

        // Wireless transport must not leak into cable-only enumeration.
        Assert.Empty(await engine.Net.AdbDevicesAsync(CancellationToken.None));

        engine.Setup.Run();
        await Until(() => engine.Setup.State.Step == SetupStep.Done);
        Assert.All(engine.Setup.State.Items, i => Assert.Equal(PartState.Done, i.State));
    }

    [Theory]
    [InlineData("192.168.1.23:41235", false, true)]
    [InlineData("192.168.1.23:41235", true, true)]
    [InlineData("adb-R58M123456-xyz._adb-tls-connect._tcp", false, true)]
    [InlineData("192.168.1.23:41235", false, true, "10BD1L0NXN00055")]
    [InlineData("192.168.1.23:41235", false, true, "adb-R58M123456-xyz._adb-tls-connect._tcp")]
    [InlineData("abc123", false, false)]
    public async Task LetsWirelessDebuggingGoOnceSetUp(string serial, bool fails, bool wireless, string? other = null)
    {
        using var shell = new FakeShell { Serial = serial, Patch = "2026-04-05" };
        var fakeAdb = "";
        await using var rig = new Rig(paired: false, (o, _) =>
        {
            fakeAdb = Path.Combine(o.DataFolder, "adb.exe");
            return o with { AdbPort = shell.Port, Adb = () => fakeAdb, SetupEvery = TimeSpan.FromMilliseconds(50), PhoneApk = Path.Combine(o.DataFolder, "Trey.apk") };
        });
        File.WriteAllText(fakeAdb, "fake");
        File.WriteAllBytes(Path.Combine(rig.Data, "Trey.apk"), Bytes(10_000));
        var setup = Assert.IsType<PhoneSetup>(rig.Start().Setup);
        var ran = new List<string[]>();
        setup.ProcessRunner = (info, _, _, _) =>
        {
            lock (ran) ran.Add([.. info.ArgumentList]);
            if (fails) throw new IOException("no");
            shell.Status = "";
            return Task.FromResult((0, "disconnected", ""));
        };

        setup.Watch(true);
        await Until(() => setup.State.Step == SetupStep.Ready);
        // Only now: a cable would have been taken first.
        if (other is not null) shell.ExtraLine = other + "\tdevice";
        setup.Run();
        await Until(() => setup.State.Step == SetupStep.Done);
        if (wireless) await Until(() => { lock (ran) return ran.Count == 1; });
        shell.Status = "";
        await Task.Delay(300);

        if (!wireless)
        {
            Assert.Empty(ran);
            Assert.Equal(SetupStep.NoPhone, setup.State.Step);
            return;
        }
        Assert.Equal(["-P", shell.Port.ToString(), "disconnect", serial], Assert.Single(ran));
        Assert.Equal(SetupStep.Done, setup.State.Step);
        Assert.True(setup.WirelessStatus.IsWireless);
        Assert.True(setup.WirelessStatus.OldSecurityPatch);

        // One plugged in now is the next to set up, not one that was there all along.
        (shell.Serial, shell.Status) = ("new123", "device");
        await Until(() => setup.State.Step == SetupStep.Ready);
        Assert.Equal("new123", setup.WirelessStatus.Serial);
    }

    [Theory]
    [InlineData("offline", SetupStep.NoPhone, SetupIssue.Offline)]
    [InlineData("authorizing", SetupStep.NotAllowed, SetupIssue.Authorizing)]
    [InlineData("unauthorized", SetupStep.NotAllowed, SetupIssue.Unauthorized)]
    [InlineData("recovery", SetupStep.NoPhone, SetupIssue.Unavailable)]
    public async Task ReportsNonReadyDeviceDiagnostics(string deviceState, SetupStep expectedStep, SetupIssue expectedIssue)
    {
        using var shell = new FakeShell { Serial = "192.168.1.23:41235", Status = deviceState };
        await using var rig = new Rig(paired: false, (o, _) => o with { AdbPort = shell.Port, SetupEvery = TimeSpan.FromMilliseconds(50) });
        var engine = rig.Start();
        var wireless = Assert.IsAssignableFrom<IWirelessPhoneSetup>(engine.Setup);

        engine.Setup.Watch(true);
        await Until(() => wireless.WirelessStatus.Issue == expectedIssue);
        Assert.Equal(expectedStep, engine.Setup.State.Step);
        Assert.Equal(deviceState, wireless.WirelessStatus.DeviceState);
        Assert.True(wireless.WirelessStatus.IsWireless);
    }

    [Fact]
    public async Task ReportsNameLookupErrorAsDiagnosticError()
    {
        using var shell = new FakeShell { Serial = "192.168.1.23:41235", Status = "device", FailTransport = true };
        await using var rig = new Rig(paired: false, (o, _) => o with { AdbPort = shell.Port, SetupEvery = TimeSpan.FromMilliseconds(50) });
        var engine = rig.Start();
        var wireless = Assert.IsAssignableFrom<IWirelessPhoneSetup>(engine.Setup);

        engine.Setup.Watch(true);
        await Until(() => wireless.WirelessStatus.Issue == SetupIssue.Error);
        Assert.Equal(SetupStep.NoPhone, engine.Setup.State.Step);
    }

    [Fact]
    public void ClassifiesSuccessAfterLongDaemonBannerAndRefreshesStatusAfterFailure()
    {
        var banner = new string('x', 260);
        Assert.True(WirelessAdb.ClassifyPairResult(0, $"{banner}\nSuccessfully paired to 192.168.1.23:37123", "").Ok);
        Assert.True(WirelessAdb.ClassifyConnectResult(0, $"{banner}\nconnected to 192.168.1.23:41235", "").Ok);
        Assert.False(WirelessAdb.ClassifyConnectResult(0, $"{banner}\nfailed to connect to 192.168.1.23:41235", "").Ok);
    }

    [Fact]
    public async Task RefreshesWirelessStatusWhenDeviceStateChangesAfterFailure()
    {
        using var shell = new FakeShell { Serial = "192.168.1.23:41235", Status = "device", Sdk = 35, Guarded = "READ_LOGS" };
        await using var rig = new Rig(paired: false, (o, _) => o with
        {
            AdbPort = shell.Port,
            SetupEvery = TimeSpan.FromMilliseconds(50),
            PhoneApk = Path.Combine(o.DataFolder, "Trey.apk"),
        });
        File.WriteAllBytes(Path.Combine(rig.Data, "Trey.apk"), Bytes(10_000));
        var engine = rig.Start();
        var wireless = Assert.IsAssignableFrom<IWirelessPhoneSetup>(engine.Setup);
        engine.Setup.Watch(true);
        await Until(() => engine.Setup.State.Step == SetupStep.Ready);

        engine.Setup.Run();
        await Until(() => engine.Setup.State.Step == SetupStep.Failed);
        shell.Status = "offline";
        await Until(() => wireless.WirelessStatus.Issue == SetupIssue.Offline);
        Assert.Equal("offline", wireless.WirelessStatus.DeviceState);
    }

    [Theory]
    [InlineData("offline", "offline")]
    [InlineData("unauthorized", "unauthorized")]
    public async Task DistinguishesOfflineAndUnauthorizedDuringSetupRun(string newState, string expectedWhy)
    {
        using var shell = new FakeShell { Serial = "192.168.1.23:41235", Status = "device", Sdk = 35 };
        await using var rig = new Rig(paired: false, (o, _) => o with
        {
            AdbPort = shell.Port,
            SetupEvery = TimeSpan.FromMilliseconds(50),
            PhoneApk = Path.Combine(o.DataFolder, "Trey.apk"),
        });
        File.WriteAllBytes(Path.Combine(rig.Data, "Trey.apk"), Bytes(10_000));
        var engine = rig.Start();
        engine.Setup.Watch(true);
        await Until(() => engine.Setup.State.Step == SetupStep.Ready);

        // Make READ_LOGS fail with a simulated drop while adb reports offline/unauthorized instead of absent.
        shell.Guarded = "READ_LOGS";
        shell.Status = newState;
        engine.Setup.Run();
        await Until(() => engine.Setup.State.Step == SetupStep.Failed);
        Assert.Equal(expectedWhy, engine.Setup.State.Items[0].Why);
    }

    [Fact]
    public async Task AdbRequestAsyncCompletesFullWriteAndHandlesRefusal()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        var accept = listener.AcceptSocketAsync();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var server = await accept;

        var payload = "host:transport:192.168.1.23:41235";
        var serverTask = Task.Run(async () =>
        {
            await using var stream = new NetworkStream(server, ownsSocket: false);
            var head = new byte[4];
            await stream.ReadExactlyAsync(head);
            var len = Convert.ToInt32(Encoding.ASCII.GetString(head), 16);
            var body = new byte[len];
            await stream.ReadExactlyAsync(body);
            await stream.WriteAsync("OKAY"u8.ToArray());
            return Encoding.UTF8.GetString(body);
        });

        await Net.AdbRequestAsync(client, payload, CancellationToken.None);
        Assert.Equal(payload, await serverTask);

        // Verify refusal throws IOException.
        var failTask = Task.Run(async () =>
        {
            await using var stream = new NetworkStream(server, ownsSocket: false);
            var head = new byte[4];
            await stream.ReadExactlyAsync(head);
            var len = Convert.ToInt32(Encoding.ASCII.GetString(head), 16);
            var body = new byte[len];
            await stream.ReadExactlyAsync(body);
            await stream.WriteAsync("FAIL0000"u8.ToArray());
        });

        await Assert.ThrowsAsync<IOException>(() => Net.AdbRequestAsync(client, "host:bad", CancellationToken.None));
        await failTask;
    }

    [Theory]
    [InlineData("192.168.1.23:37123", null, true, "192.168.1.23:37123")]
    [InlineData(" 192.168.1.23:41235 ", null, true, "192.168.1.23:41235")]
    [InlineData("[::1]:37123", null, true, "[::1]:37123")]
    [InlineData("[fe80::1]:41235", null, true, "[fe80::1]:41235")]
    [InlineData("phone.local:37123", null, true, "phone.local:37123")]
    [InlineData("192.168.1.23", 5555, true, "192.168.1.23:5555")]
    [InlineData("192.168.1.23", null, false, "")]
    [InlineData("", 5555, false, "")]
    [InlineData("-P 5037", 5555, false, "")]
    [InlineData("192.168.1.23:0", 5555, false, "")]
    [InlineData("192.168.1.23:65536", 5555, false, "")]
    [InlineData("192.168.1.23:abc", 5555, false, "")]
    [InlineData("192.168.1.23:5555;calc", 5555, false, "")]
    [InlineData("192.168.1.23:5555 & whoami", 5555, false, "")]
    [InlineData("0.0.0.0:5555", 5555, false, "")]
    [InlineData("999.999.999.999:5555", 5555, false, "")]
    [InlineData("fe80::1:5555", 5555, false, "")]
    [InlineData("12345", 5555, false, "")]
    [InlineData("192.168.1:5555", 5555, false, "")]
    [InlineData("0x7f000001:5555", 5555, false, "")]
    [InlineData("010.0.0.1:5555", 5555, false, "")]
    public void ValidatesWirelessEndpoints(string input, int? defaultPort, bool ok, string expected)
    {
        Assert.Equal(ok, WirelessAdb.TryParseEndpoint(input, defaultPort, out var parsed, out var error));
        if (ok) Assert.Equal(expected, parsed);
        else Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("123456", true, "123456")]
    [InlineData("123 456", true, "123456")]
    [InlineData("123-456", true, "123456")]
    [InlineData("12345", false, "")]
    [InlineData("1234567", false, "")]
    [InlineData("12ab56", false, "")]
    [InlineData("123\n456", false, "")]
    public void ValidatesPairingCodeWithoutEchoing(string input, bool ok, string expected)
    {
        Assert.Equal(ok, WirelessAdb.TryNormalizePairingCode(input, out var code, out var error));
        if (ok) Assert.Equal(expected, code);
        else Assert.DoesNotContain(input.Trim(), error, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildsSafeArgumentListWithoutShellOrSecret()
    {
        var pair = WirelessAdb.BuildPairStartInfo(@"C:\sdk\adb.exe", 5037, "192.168.1.23:37123");
        Assert.False(pair.UseShellExecute);
        Assert.True(pair.CreateNoWindow);
        Assert.True(pair.RedirectStandardInput);
        Assert.Equal("0", pair.Environment["ADB_MDNS"]);
        Assert.Equal(["-P", "5037", "pair", "192.168.1.23:37123"], pair.ArgumentList);

        var connect = WirelessAdb.BuildConnectStartInfo(@"C:\sdk\adb.exe", 5037, "192.168.1.23:41235");
        Assert.False(connect.UseShellExecute);
        Assert.Equal("0", connect.Environment["ADB_MDNS"]);
        Assert.Equal(["-P", "5037", "connect", "192.168.1.23:41235"], connect.ArgumentList);
    }

    [Fact]
    public void SanitizesSecretsAndClassifiesAdbOutputsAccurately()
    {
        Assert.Equal("bad code *** / *** / ***", WirelessAdb.SanitizeOutput("bad code 482913 / 482 913 / 482-913", "482913"));

        var pairOk = WirelessAdb.ClassifyPairResult(0, "Successfully paired to 192.168.1.23:37123 [guid=abc]", "", "482913");
        Assert.True(pairOk.Ok);

        var pairBad = WirelessAdb.ClassifyPairResult(1, "Failed: Wrong password 482913", "", "482913");
        Assert.False(pairBad.Ok);
        Assert.DoesNotContain("482913", pairBad.Message, StringComparison.Ordinal);

        // adb connect historically exits 0 even when failing.
        var connectFail = WirelessAdb.ClassifyConnectResult(0, "failed to connect to 192.168.1.23:41235", "");
        Assert.False(connectFail.Ok);

        var connectCannot = WirelessAdb.ClassifyConnectResult(0, "cannot connect to 192.168.1.23:41235: (10061)", "");
        Assert.False(connectCannot.Ok);

        var connectOk = WirelessAdb.ClassifyConnectResult(0, "connected to 192.168.1.23:41235", "");
        Assert.True(connectOk.Ok);

        var connectAlready = WirelessAdb.ClassifyConnectResult(0, "already connected to 192.168.1.23:41235", "");
        Assert.True(connectAlready.Ok);
    }

    [Fact]
    public async Task PairAndConnectWorkflowNeverLogsOrPassesCodeInArgs()
    {
        using var shell = new FakeShell { Serial = "192.168.1.23:41235", Status = "" };
        var fakeAdb = "";
        await using var rig = new Rig(paired: false, (o, _) =>
        {
            fakeAdb = Path.Combine(o.DataFolder, "adb.exe");
            return o with { AdbPort = shell.Port, SetupEvery = TimeSpan.FromMilliseconds(50), Adb = () => fakeAdb };
        });
        File.WriteAllText(fakeAdb, "fake");
        var engine = rig.Start();
        var setup = Assert.IsType<PhoneSetup>(engine.Setup);

        var seen = new List<(string[] Args, string? Stdin)>();
        setup.ProcessRunner = (info, stdin, _, _) =>
        {
            seen.Add(([.. info.ArgumentList], stdin));
            if (info.ArgumentList.Contains("pair"))
                return Task.FromResult((0, "Successfully paired to 192.168.1.23:37123\n", ""));
            shell.Status = "device";
            return Task.FromResult((0, "connected to 192.168.1.23:41235\n", ""));
        };

        // Invalid input never invokes adb.
        var bad = await setup.PairAsync("192.168.1.23", "918273");
        Assert.False(bad.Ok);
        Assert.Empty(seen);

        // Valid pair sends code on stdin ONLY, never in ArgumentList.
        const string secretCode = "918273";
        var paired = await setup.PairAsync("192.168.1.23:37123", secretCode);
        Assert.True(paired.Ok);
        Assert.Single(seen);
        Assert.Equal(["-P", shell.Port.ToString(), "pair", "192.168.1.23:37123"], seen[0].Args);
        Assert.DoesNotContain(secretCode, string.Join(' ', seen[0].Args), StringComparison.Ordinal);
        Assert.Equal(secretCode, seen[0].Stdin);
        Assert.DoesNotContain(secretCode, paired.Message, StringComparison.Ordinal);

        // Connect runs and immediately refreshes setup state to Ready over wireless.
        var connected = await setup.ConnectAsync("192.168.1.23:41235");
        Assert.True(connected.Ok);
        Assert.Equal(SetupStep.Ready, setup.State.Step);
        Assert.True(setup.WirelessStatus.IsWireless);
        Assert.Equal("192.168.1.23:41235", setup.WirelessStatus.Serial);

        // Exception path must never leak pairing code to status or trey.log.
        setup.ProcessRunner = (_, _, _, _) => throw new InvalidOperationException("boom " + secretCode);
        var failed = await setup.PairAsync("192.168.1.23:37123", secretCode);
        Assert.False(failed.Ok);
        Assert.DoesNotContain(secretCode, failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secretCode, setup.WirelessStatus.LastMessage ?? "", StringComparison.Ordinal);
        var logPath = Path.Combine(rig.Data, "trey.log");
        if (File.Exists(logPath))
            Assert.DoesNotContain(secretCode, File.ReadAllText(logPath), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, "", "")]
    [InlineData(0, "Usage: adb pair HOST[:PORT] [PAIRING CODE]", "")]
    [InlineData(0, "something unexpected happened", "")]
    [InlineData(1, "Successfully paired to 192.168.1.23:37123", "")]
    public void ClassifyPairResultRequiresExitZeroAndSuccessMarker(int exitCode, string stdout, string stderr)
    {
        var result = WirelessAdb.ClassifyPairResult(exitCode, stdout, stderr, "482913");
        Assert.False(result.Ok);
    }

    [Fact]
    public async Task ConnectAsyncOffloadsAdbExeLookupFromCallerSyncContext()
    {
        var callerThreadId = -1;
        var lookupThreadId = -1;
        SynchronizationContext? lookupContext = null;

        await using var rig = new Rig(paired: false, (o, _) => o with
        {
            Adb = () =>
            {
                lookupThreadId = Environment.CurrentManagedThreadId;
                lookupContext = SynchronizationContext.Current;
                return null;
            },
        });
        var setup = Assert.IsType<PhoneSetup>(rig.Start().Setup);

        using var uiContext = new DedicatedThreadSyncContext();
        var result = await uiContext.InvokeAsync(() =>
        {
            callerThreadId = Environment.CurrentManagedThreadId;
            return setup.ConnectAsync("192.168.1.23:41235");
        });

        Assert.False(result.Ok);
        Assert.NotEqual(-1, lookupThreadId);
        Assert.NotEqual(callerThreadId, lookupThreadId);
        Assert.Null(lookupContext);
    }

    [Fact]
    public async Task EnsureReadyAsyncDoesNotResumeOntoCallerSyncContextToLaunch()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trey-adb-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var fakeExe = Path.Combine(tempDir, "adb.exe");
            File.WriteAllText(fakeExe, "not a valid pe");
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var unusedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            using var server = new AdbServer(unusedPort, () => fakeExe);
            using var uiContext = new DedicatedThreadSyncContext();
            using var cts = new CancellationTokenSource(200);

            var task = await uiContext.InvokeOnThreadAsync(() => server.EnsureReadyAsync(cts.Token));
            try { await task; }
            catch (OperationCanceledException) { }

            Assert.Equal(0, uiContext.PostCount);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task RunProcessAsyncDrainsOutputBeyond64KiBWithoutStalling()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trey-proc-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var bigFile = Path.Combine(tempDir, "big.txt");
            var payload = new string('a', 128 * 1024);
            File.WriteAllText(bigFile, payload);

            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            info.ArgumentList.Add("/d");
            info.ArgumentList.Add("/c");
            info.ArgumentList.Add("type");
            info.ArgumentList.Add(bigFile);

            var (exitCode, stdout, _) = await WirelessAdb.RunProcessAsync(info, null, TimeSpan.FromSeconds(3), CancellationToken.None);

            Assert.Equal(0, exitCode);
            Assert.Equal(64 * 1024, stdout.Length);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task RunProcessAsyncReturnsWhenAnotherProcessKeepsThePipesOpen()
    {
        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // As adb does with its server: it lives on with the same pipes.
        info.Arguments = "/d /c echo connected to phone& start /b ping -n 15 127.0.0.1";
        var clock = Stopwatch.StartNew();
        var (exitCode, stdout, _) = await WirelessAdb.RunProcessAsync(info, null, TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.InRange(clock.Elapsed.TotalSeconds, 1.5, 9);
        Assert.Equal(0, exitCode);
        Assert.Contains("connected to phone", stdout);
    }

    [Fact]
    public async Task RunProcessAsyncKillsSubprocessWhenCancelledDuringWait()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trey-kill-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        Process? spawned = null;
        try
        {
            var pidFile = Path.Combine(tempDir, "pid.txt");
            var info = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-Command");
            info.ArgumentList.Add($"[IO.File]::WriteAllText('{pidFile.Replace("'", "''")}', $PID); Start-Sleep -Seconds 30");

            using var cts = new CancellationTokenSource();
            var runTask = WirelessAdb.RunProcessAsync(info, null, TimeSpan.FromSeconds(30), cts.Token);

            await Until(() => File.Exists(pidFile) && new FileInfo(pidFile).Length > 0);
            var pid = int.Parse(File.ReadAllText(pidFile).Trim());
            spawned = Process.GetProcessById(pid);
            Assert.False(spawned.HasExited);

            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runTask);
            Assert.True(spawned.WaitForExit(2000));
        }
        finally
        {
            try { if (spawned is { HasExited: false }) spawned.Kill(); } catch { }
            spawned?.Dispose();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task RunProcessAsyncKillsSubprocessWhenCancelledDuringStdinWrite()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trey-stdin-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var marker = Path.Combine(tempDir, "leaked.txt");
            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                WorkingDirectory = tempDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            info.ArgumentList.Add("/d");
            info.ArgumentList.Add("/c");
            info.ArgumentList.Add("ping -n 2 127.0.0.1 >nul & echo leaked > leaked.txt");

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                WirelessAdb.RunProcessAsync(info, "123456", TimeSpan.Zero, CancellationToken.None));

            await Task.Delay(1500);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void ClassifyConnectResultRejectsNegativeOrNonZeroAndSerialAllowsMappedIpv6()
    {
        Assert.False(WirelessAdb.ClassifyConnectResult(0, "not connected to 192.168.1.23:41235", "").Ok);
        Assert.False(WirelessAdb.ClassifyConnectResult(1, "connected to 192.168.1.23:41235", "").Ok);
        Assert.True(WirelessAdb.ClassifyConnectResult(0, "connected to 192.168.1.23:41235", "").Ok);
        Assert.True(PhoneSetup.IsAllowedSerial("[::ffff:192.168.1.23]:41235"));
    }

    sealed class DedicatedThreadSyncContext : SynchronizationContext, IDisposable
    {
        readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        readonly Thread _thread;

        public int PostCount { get; private set; }

        public DedicatedThreadSyncContext()
        {
            _thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach (var (cb, state) in _queue.GetConsumingEnumerable())
                    cb(state);
            })
            { IsBackground = true };
            _thread.Start();
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            PostCount++;
            _queue.Add((d, state));
        }

        public Task<T> InvokeOnThreadAsync<T>(Func<T> func)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add((_ =>
            {
                try { tcs.SetResult(func()); }
                catch (Exception e) { tcs.SetException(e); }
            }, null));
            return tcs.Task;
        }

        public async Task<T> InvokeAsync<T>(Func<Task<T>> func) => await await InvokeOnThreadAsync(func);

        public void Dispose()
        {
            _queue.CompleteAdding();
            _thread.Join(1000);
            _queue.Dispose();
        }
    }
}
