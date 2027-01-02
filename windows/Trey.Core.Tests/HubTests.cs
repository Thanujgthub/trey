using System.Text.Json;
using System.Text.Json.Nodes;
using static Trey.Core.Tests.Rig;

namespace Trey.Core.Tests;

public class HubTests
{
    sealed class Network : IAsyncDisposable
    {
        public readonly string Root = Path.Combine(AppContext.BaseDirectory, "t", Guid.NewGuid().ToString("N"));
        public readonly Dictionary<string, TestPhone> Phones = [];
        public readonly Dictionary<string, TreyEngine> Engines = [];
        public readonly HashSet<string> IdentityFolders = [];
        /// <summary>What phones are called before they connect. "Test phone" afterwards.</summary>
        public readonly Dictionary<string, string> Names = [];
        public string Received => Path.Combine(Root, "received");
        public string Devices => Path.Combine(Root, "data", "devices.json");
        public TreyHub Hub;
        public Network()
        {
            Directory.CreateDirectory(Root);
            Hub = Open();
        }
        public TreyHub Open() => new(new TreyOptions(Path.Combine(Root, "data"), "HUB", "1.5.0", Path.Combine(Root, "received")), options =>
        {
            var id = options.DataFolder == Path.Combine(Root, "data") ? "legacy" : Path.GetFileName(options.DataFolder);
            IdentityFolders.Add(options.DataFolder);
            if (!Phones.TryGetValue(id, out var phone))
            {
                phone = new TestPhone(Path.Combine(Root, "phones", id));
                Phones[id] = phone;
                IdentityFolders.Add(phone.Folder);
                Directory.CreateDirectory(options.DataFolder);
                using var identity = Identity.LoadOrCreate(options.DataFolder);
                phone.PairedPin = identity.Pin;
                File.WriteAllText(Path.Combine(options.DataFolder, "peer.json"), JsonSerializer.Serialize(new Peer { Pin = phone.Identity.Pin, Name = Names.GetValueOrDefault(id, id), Port = phone.EndPoint.Port }));
            }
            return Engines[id] = new TreyEngine(options with { OnlyEndpoints = [phone.EndPoint], RoundGap = TimeSpan.FromMilliseconds(50), PullTimeout = TimeSpan.FromSeconds(10) });
        });
        public void Start()
        {
            var context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try { Hub.Start(); } finally { SynchronizationContext.SetSynchronizationContext(context); }
        }
        public async Task<string> Add()
        {
            var id = Hub.AddPhone();
            await Until(() => Hub.Devices.Single(d => d.Id == id).Phone.State == LinkState.Connected);
            // Named and saved on another thread here, which would otherwise cross with what the test changes.
            await Until(() => Path.GetFileName(Engines[id].Settings.ReceivedFolder) != id);
            return id;
        }
        public string? Folder(string id)
        {
            using var saved = JsonDocument.Parse(File.ReadAllText(Devices));
            return saved.RootElement.TryGetProperty("Folders", out var all) && all.ValueKind == JsonValueKind.Object && all.TryGetProperty(id, out var name) ? name.GetString() : null;
        }
        public async ValueTask DisposeAsync()
        {
            await Hub.DisposeAsync();
            foreach (var phone in Phones.Values) phone.Dispose();
            foreach (var folder in IdentityFolders) Identity.Delete(folder);
            Directory.Delete(Root, true);
        }
    }

    [Fact]
    public async Task TwoPhonesStayConnectedAndClipboardRelaysExactlyOnce()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        var second = await network.Add();
        Assert.False(hub.Devices.Single(d => d.Id == second).ShareClipboard);
        hub.SetClipboardSharing(second, true);
        Assert.Equal(2, hub.Devices.Count(d => d.Phone.State == LinkState.Connected));
        hub.MirrorClipboard("from laptop");
        await Until(() => network.Phones.Values.All(p => p.Of("text").Any(m => m.Str("text") == "from laptop")));
        var received = new List<string>();
        hub.ClipboardArrived += (text, _) => { lock (received) received.Add(text); };
        await network.Phones["legacy"].SendAsync(new JsonObject { ["t"] = "text", ["how"] = "copy", ["id"] = "one", ["text"] = "from phone" });
        await Until(() => network.Phones[second].Of("text").Any(m => m.Str("text") == "from phone"));
        await network.Phones[second].SendAsync(new JsonObject { ["t"] = "text", ["how"] = "copy", ["id"] = "echo", ["text"] = "from phone" });
        await Task.Delay(150);
        lock (received) Assert.Equal(["from phone"], received);
        Assert.Single(network.Phones[second].Of("text"), m => m.Str("text") == "from phone");
        Assert.DoesNotContain(network.Phones["legacy"].Of("text"), m => m.Str("text") == "from phone");
    }

    [Fact]
    public async Task SelectionAndRestartPreserveLegacyIdentityAndPerDeviceState()
    {
        await using var network = new Network();
        var legacyCertificate = File.ReadAllBytes(Path.Combine(network.Root, "data", "identity.cer"));
        network.Start();
        var second = await network.Add();
        network.Hub.SetClipboardSharing(second, true);
        network.Hub.Update(network.Hub.Settings with { ShowShots = false });
        network.Hub.SelectPhone("legacy");
        Assert.True(network.Hub.Settings.ShowShots);
        network.Hub.SelectPhone(second);
        Assert.False(network.Hub.Settings.ShowShots);
        await network.Hub.DisposeAsync();
        network.Hub = network.Open();
        Assert.Equal(second, network.Hub.ActiveDeviceId);
        Assert.True(network.Hub.Devices.Single(d => d.Id == second).ShareClipboard);
        Assert.Equal(legacyCertificate, File.ReadAllBytes(Path.Combine(network.Root, "data", "identity.cer")));
        Assert.Equal(2, network.Hub.Devices.Count);
    }

    [Fact]
    public async Task PrivateAndQuietClipboardDoesNotFanOut()
    {
        await using var network = new Network();
        network.Start();
        var second = await network.Add();
        network.Hub.SetClipboardSharing(second, true);
        var secret = false;
        network.Hub.ClipboardArrived += (_, hidden) => secret = hidden;
        await network.Phones["legacy"].SendAsync(new JsonObject { ["t"] = "text", ["how"] = "copy", ["id"] = "secret", ["text"] = "private", ["secret"] = true });
        await Until(() => secret);
        Assert.DoesNotContain(network.Phones[second].Of("text"), m => m.Str("text") == "private");
        var status = network.Phones[second].Status("status");
        status["quietForMs"] = 60_000;
        await network.Phones[second].SendAsync(status);
        await Until(() => network.Hub.Devices.Single(d => d.Id == second).Phone.IsQuiet);
        network.Hub.MirrorClipboard("quiet test");
        await Until(() => network.Phones["legacy"].Of("text").Any(m => m.Str("text") == "quiet test"));
        Assert.DoesNotContain(network.Phones[second].Of("text"), m => m.Str("text") == "quiet test");
    }

    [Fact]
    public async Task PullRequiresConsentAndMatchesOnlyCurrentPhoneAndRequest()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        Assert.False(hub.CanPull);
        Assert.Null(await hub.PullAsync());
        var second = await network.Add();
        var phone = network.Phones[second];
        phone.Features = new JsonArray("clipboard-pull");
        await phone.SendAsync(phone.Status("status"));
        await Until(() => hub.Phone.Supports("clipboard-pull"));
        Assert.False(hub.CanPull);
        hub.SetClipboardSharing(second, true);
        // Nobody's Ctrl+V is taken before the owner asks for it.
        Assert.False(hub.Settings.PullClipboardOnPaste);
        Assert.False(hub.CanPull);
        hub.Update(hub.Settings with { PullClipboardOnPaste = true });
        Assert.True(hub.CanPull);
        var request = hub.PullAsync();
        await Until(() => phone.Of("clipboard.get").Any());
        var id = phone.Of("clipboard.get").Single().Str("id");
        JsonObject Reply(string key) => new() { ["t"] = "clipboard.result", ["id"] = key, ["secret"] = true, ["text"] = "private" };
        await phone.SendAsync(Reply("wrong"));
        await network.Phones["legacy"].SendAsync(Reply(id));
        await phone.SendAsync(Reply(id));
        Assert.Equal(new PulledClip("private", true, null), await request);
        Assert.Empty(hub.RecentClips);
        Assert.Empty(network.Phones["legacy"].Of("text"));
        var stale = hub.PullAsync();
        await Until(() => phone.Of("clipboard.get").Count() == 2);
        hub.SelectPhone("legacy");
        hub.SelectPhone(second);
        await phone.SendAsync(Reply(phone.Of("clipboard.get").Last().Str("id")));
        Assert.Null(await stale);
        hub.Locked(true);
        Assert.False(hub.CanPull);
        hub.Locked(false);
        Assert.Null(await hub.PullAsync());
    }

    [Fact]
    public async Task PicturesRequireConsentAndFilesFollowSelection()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        var second = await network.Add();
        var first = network.Phones["legacy"];
        var other = network.Phones[second];
        byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, .. Bytes(1000)];
        hub.MirrorPicture(png);
        await Until(() => first.Of("picture").Any());
        Assert.Empty(other.Of("picture"));
        hub.SetClipboardSharing(second, true);
        byte[] copied = [.. png, 1];
        await first.CopyAsync("c-1", copied);
        await Until(() => other.Of("picture").Any());
        Assert.Equal(Convert.ToBase64String(copied), other.Of("picture").Single().Str("data"));
        await other.CopyAsync("c-2", copied);
        var file = Path.Combine(network.Root, "only-second.txt");
        File.WriteAllText(file, "selected");
        hub.SendFiles([file]);
        hub.SelectPhone("legacy");
        await Until(() => other.Saved.Any());
        Assert.Empty(first.Saved);
        Assert.Single(first.Of("picture"));
        hub.SelectPhone(second);
        hub.Forget();
        await Until(() => hub.ActiveDeviceId == "legacy" && hub.Devices.Count == 1);
        Assert.Equal(LinkState.Connected, hub.Phone.State);
    }

    [Fact]
    public async Task ShareBypassesTakeClipboardAndEchoSkippedWhenNoPhoneEligible()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);

        // With TakeClipboard=false, "share" still arrives while "copy" is dropped.
        hub.Update(hub.Settings with { TakeClipboard = false });
        var arrived = new List<string>();
        hub.ClipboardArrived += (text, _) => { lock (arrived) arrived.Add(text); };
        await network.Phones["legacy"].SendAsync(new JsonObject { ["t"] = "text", ["how"] = "copy", ["id"] = "c-drop", ["text"] = "drop-me" });
        await network.Phones["legacy"].SendAsync(new JsonObject { ["t"] = "text", ["how"] = "share", ["id"] = "s-keep", ["text"] = "keep-me" });
        await Until(() => { lock (arrived) return arrived.Contains("keep-me"); });
        await Task.Delay(100);
        lock (arrived) Assert.DoesNotContain("drop-me", arrived);

        // MirrorClipboard with no eligible phone must not poison Echo for a later copy from a phone.
        hub.Update(hub.Settings with { TakeClipboard = true });
        hub.SetClipboardSharing("legacy", false);
        hub.MirrorClipboard("re-enable-me");
        hub.SetClipboardSharing("legacy", true);
        await network.Phones["legacy"].SendAsync(new JsonObject { ["t"] = "text", ["how"] = "copy", ["id"] = "c-ok", ["text"] = "re-enable-me" });
        await Until(() => { lock (arrived) return arrived.Contains("re-enable-me"); });
    }

    [Fact]
    public async Task PictureRelayWorksWhenMirrorClipboardIsOffAndRejectsInvalidPullImage()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        var second = await network.Add();
        hub.SetClipboardSharing(second, true);
        hub.Update(hub.Settings with { MirrorClipboard = false });
        hub.SelectPhone("legacy");
        hub.Update(hub.Settings with { MirrorClipboard = false });
        Assert.Equal(0, hub.PictureRoom);

        var first = network.Phones["legacy"];
        var other = network.Phones[second];
        byte[] copied = [137, 80, 78, 71, 13, 10, 26, 10, .. Bytes(256)];
        await first.CopyAsync("c-relay", copied);
        await Until(() => other.Of("picture").Any());
        Assert.Equal(Convert.ToBase64String(copied), other.Of("picture").Single().Str("data"));

        // Non-PNG/JPEG bytes in clipboard.result must be rejected.
        other.Features = new JsonArray("clipboard-pull");
        await other.SendAsync(other.Status("status"));
        hub.SelectPhone(second);
        hub.Update(hub.Settings with { PullClipboardOnPaste = true });
        await Until(() => hub.CanPull);
        var badPull = hub.PullAsync();
        await Until(() => other.Of("clipboard.get").Any());
        var id = other.Of("clipboard.get").Single().Str("id");
        await other.SendAsync(new JsonObject { ["t"] = "clipboard.result", ["id"] = id, ["secret"] = false, ["data"] = Convert.ToBase64String("not-an-image"u8.ToArray()) });
        Assert.Null(await badPull);
    }

    [Fact]
    public async Task UnpairedNonActiveSlotsAreNotPersistedAndLegacyDefaultsToTrue()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);

        // Save an unpaired GUID slot + legacy omitted from Sharing map.
        var devicesPath = Path.Combine(network.Root, "data", "devices.json");
        var unusedId = Guid.NewGuid().ToString("N");
        File.WriteAllText(devicesPath, JsonSerializer.Serialize(new { Active = unusedId, Sharing = new Dictionary<string, bool> { [unusedId] = true } }));
        await hub.DisposeAsync();

        // Open without auto-creating peer.json for unusedId so it stays genuinely unpaired.
        var opts = new TreyOptions(Path.Combine(network.Root, "data"), "HUB", "1.5.0", Path.Combine(network.Root, "received"));
        network.Hub = new TreyHub(opts, o =>
        {
            var id = o.DataFolder == opts.DataFolder ? "legacy" : Path.GetFileName(o.DataFolder);
            network.IdentityFolders.Add(o.DataFolder);
            var endpoint = network.Phones.TryGetValue(id, out var phone) ? new[] { phone.EndPoint } : [];
            return network.Engines[id] = new TreyEngine(o with { OnlyEndpoints = endpoint, RoundGap = TimeSpan.FromMilliseconds(50) });
        });
        Assert.Equal("legacy", network.Hub.ActiveDeviceId);
        Assert.True(network.Hub.Devices.Single(d => d.Id == "legacy").ShareClipboard);

        // Switching away from an unpaired slot must not persist it.
        var extra = network.Hub.AddPhone();
        // Pair isn't completed, so switching back to legacy drops extra from devices.json.
        network.Hub.SelectPhone("legacy");
        var saved = JsonDocument.Parse(File.ReadAllText(devicesPath));
        Assert.False(saved.RootElement.GetProperty("Sharing").TryGetProperty(extra, out _));
    }

    [Fact]
    public async Task TextRelayIgnoresMirrorClipboardAndMirrorOffDoesNotPoisonEcho()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        var second = await network.Add();
        hub.SetClipboardSharing(second, true);
        hub.Update(hub.Settings with { MirrorClipboard = false });
        hub.SelectPhone("legacy");
        hub.Update(hub.Settings with { MirrorClipboard = false });

        // Laptop MirrorClipboard/MirrorPicture with all phones having MirrorClipboard=false must not poison Echo.
        var arrived = new List<string>();
        hub.ClipboardArrived += (text, _) => { lock (arrived) arrived.Add(text); };
        hub.MirrorClipboard("mirror-off-text");
        var first = network.Phones["legacy"];
        var other = network.Phones[second];
        await first.SendAsync(new JsonObject { ["t"] = "text", ["how"] = "copy", ["id"] = "t-relay", ["text"] = "mirror-off-text" });
        await Until(() => other.Of("text").Any(m => m.Str("text") == "mirror-off-text"));
        lock (arrived) Assert.Contains("mirror-off-text", arrived);
        Assert.DoesNotContain(first.Of("text"), m => m.Str("text") == "mirror-off-text");

        byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, .. Bytes(64)];
        hub.MirrorPicture(png);
        await first.CopyAsync("p-relay", png);
        await Until(() => other.Of("picture").Any());
        Assert.Equal(Convert.ToBase64String(png), other.Of("picture").Single().Str("data"));
    }

    [Fact]
    public async Task AnyCallActiveTracksInactivePhoneAndClearsOnHangup()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        var second = await network.Add();
        var callEvents = new List<bool>();
        hub.CallStateChanged += () => { lock (callEvents) callEvents.Add(hub.AnyCallActive); };

        var first = network.Phones["legacy"];
        first.Features = new JsonArray("call-state");
        await first.SendAsync(first.Status("status"));
        await Until(() => hub.Devices.Single(d => d.Id == "legacy").Phone.Supports("call-state"));
        await first.SendAsync(new JsonObject { ["t"] = "call", ["on"] = true, ["from"] = "Alice", ["app"] = "Phone" });
        await Until(() => { lock (callEvents) return hub.AnyCallActive && callEvents.Count == 1; });
        Assert.True(hub.AnyCallActive);

        // Switching to idle phone keeps AnyCallActive true; hanging up inactive phone clears it.
        Assert.Equal(second, hub.ActiveDeviceId);
        await first.SendAsync(new JsonObject { ["t"] = "call", ["on"] = false, ["active"] = false });
        await Until(() => { lock (callEvents) return !hub.AnyCallActive && callEvents.Count == 2; });
        lock (callEvents) Assert.Equal([true, false], callEvents);
    }

    static JsonObject Text(string id, string text, string how = "copy") => new() { ["t"] = "text", ["how"] = how, ["id"] = id, ["text"] = text };

    [Fact]
    public void SettingsSavedBefore150LeaveCtrlVAlone() =>
        Assert.False(JsonSerializer.Deserialize<TreySettings>("""{"ReceivedFolder":"R","TakeClipboard":true,"GlobalHotkeys":true}""")!.PullClipboardOnPaste);

    [Fact]
    public async Task PullIgnoresWhatWasExchangedAlreadyUntilThePhoneHoldsSomethingElse()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        var phone = network.Phones["legacy"];
        phone.Features = new JsonArray("clipboard-pull");
        await Until(() => hub.Phone.State == LinkState.Connected);
        await phone.SendAsync(phone.Status("status"));
        hub.Update(hub.Settings with { PullClipboardOnPaste = true });
        await Until(() => hub.CanPull);
        var asked = 0;
        async Task<PulledClip?> Pull(string holds)
        {
            var pull = hub.PullAsync();
            asked++;
            await Until(() => phone.Of("clipboard.get").Count() == asked);
            await phone.SendAsync(new JsonObject { ["t"] = "clipboard.result", ["id"] = phone.Of("clipboard.get").Last().Str("id"), ["text"] = holds });
            return await pull;
        }

        var arrived = 0;
        hub.ClipboardArrived += (_, _) => Interlocked.Increment(ref arrived);
        await phone.SendAsync(Text("pushed", "from phone"));
        await Until(() => Volatile.Read(ref arrived) == 1);
        Assert.Null(await Pull("from phone"));
        hub.MirrorClipboard("from laptop");
        await Until(() => phone.Of("text").Any());
        Assert.Null(await Pull("from laptop"));
        // A newer copy here does not keep a clip away that was never here.
        var clip = await Pull("new");
        Assert.Equal("new", clip?.Text);
        // It never reached the clipboard, so it comes again.
        Assert.Equal("new", (await Pull("new"))?.Text);
        hub.Pulled(clip!);
        hub.MirrorClipboard("newer on laptop");
        // None of what was here before comes back over it, also after the laptop was locked.
        hub.Locked(true);
        hub.Locked(false);
        foreach (var old in new[] { "new", "from laptop", "from phone", "newer on laptop" }) Assert.Null(await Pull(old));

        byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, .. Bytes(64)];
        async Task<PulledClip?> PullPicture(byte[] holds)
        {
            var pull = hub.PullAsync();
            asked++;
            await Until(() => phone.Of("clipboard.get").Count() == asked);
            await phone.SendAsync(new JsonObject { ["t"] = "clipboard.result", ["id"] = phone.Of("clipboard.get").Last().Str("id"), ["data"] = Convert.ToBase64String(holds) });
            return await pull;
        }
        hub.MirrorPicture(png);
        Assert.Null(await PullPicture(png));
        byte[] pushed = [.. png, 1], unseen = [.. png, 2];
        var pictures = 0;
        hub.PictureArrived += _ => Interlocked.Increment(ref pictures);
        await phone.CopyAsync("p-1", pushed);
        await Until(() => Volatile.Read(ref pictures) == 1);
        Assert.Null(await PullPicture(pushed));
        Assert.Equal(unseen, (await PullPicture(unseen))?.Image);

        // Only the last 16 are kept.
        for (var i = 0; i < 16; i++) hub.Pulled(new PulledClip("filler " + i, false, null));
        Assert.Equal("new", (await Pull("new"))?.Text);
    }

    [Fact]
    public async Task PullWaitsOutTheGraceAndNeverBringsAnOldClipBackOverANewerLaptopCopy()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        var phone = network.Phones["legacy"];
        phone.Features = new JsonArray("clipboard-pull");
        await Until(() => hub.Phone.State == LinkState.Connected);
        await phone.SendAsync(phone.Status("status"));
        // Nothing copied here reaches the phone, so it goes on holding its old clip.
        hub.Update(hub.Settings with { PullClipboardOnPaste = true, MirrorClipboard = false });
        await Until(() => hub.CanPull);
        var arrived = 0;
        hub.ClipboardArrived += (_, _) => Interlocked.Increment(ref arrived);
        await phone.SendAsync(Text("pushed", "old on phone"));
        await Until(() => Volatile.Read(ref arrived) == 1);

        Assert.Null(await hub.PullAsync(Environment.TickCount64));
        Assert.Empty(phone.Of("clipboard.get"));

        var copied = Environment.TickCount64 - 5000;
        async Task<PulledClip?> Pull(string holds, int asked)
        {
            var pull = hub.PullAsync(copied);
            await Until(() => phone.Of("clipboard.get").Count() == asked);
            await phone.SendAsync(new JsonObject { ["t"] = "clipboard.result", ["id"] = phone.Of("clipboard.get").Last().Str("id"), ["text"] = holds });
            return await pull;
        }
        Assert.Null(await Pull("old on phone", 1));
        Assert.Equal("unseen", (await Pull("unseen", 2))?.Text);
    }

    [Fact]
    public async Task PullGivesUpSoonWhenThePhoneDoesNotAnswer()
    {
        await using var rig = new Rig();
        rig.Phone.Features = new JsonArray("clipboard-pull");
        var engine = await rig.Connected();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await engine.PullAsync());
        Assert.InRange(clock.ElapsedMilliseconds, 700, 1500);
    }

    [Fact]
    public async Task LaptopSettingsAndReceivedFolderDoNotFollowTheSelection()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        var mine = Path.Combine(network.Root, "mine");
        hub.Update(hub.Settings with { StartWithWindows = false, GlobalHotkeys = false, FollowPointer = true, BarPosition = 0.2, ReceivedFolder = mine });
        var second = await network.Add();

        void Same(double place)
        {
            var s = hub.Settings;
            Assert.Equal((false, false, true, place), (s.StartWithWindows, s.GlobalHotkeys, s.FollowPointer, s.BarPosition));
        }
        Same(0.2);
        Assert.Equal(Path.Combine(mine, "Test phone"), hub.Settings.ReceivedFolder);

        // Changed while the second is selected, also back to what that phone's own file says.
        hub.Update(hub.Settings with { BarPosition = 0.5, ShowCodes = false });
        Same(0.5);
        hub.SelectPhone("legacy");
        Same(0.5);
        Assert.True(hub.Settings.ShowCodes);
        Assert.Equal(mine, hub.Settings.ReceivedFolder);

        // The second's folder moves along until the owner chooses one for it.
        var other = Path.Combine(network.Root, "other");
        hub.Update(hub.Settings with { ReceivedFolder = other });
        Assert.Equal(Path.Combine(other, "Test phone"), network.Engines[second].Settings.ReceivedFolder);
        hub.SelectPhone(second);
        var chosen = Path.Combine(network.Root, "chosen");
        hub.Update(hub.Settings with { ReceivedFolder = chosen });
        hub.SelectPhone("legacy");
        Assert.Equal(other, hub.Settings.ReceivedFolder);
        hub.Update(hub.Settings with { ReceivedFolder = mine });
        Assert.Equal(chosen, network.Engines[second].Settings.ReceivedFolder);
    }

    [Fact]
    public async Task CopyingAgainReachesTheLaptopAndSharesStayOffOtherPhones()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        var second = await network.Add();
        hub.SetClipboardSharing(second, true);
        var (first, other) = (network.Phones["legacy"], network.Phones[second]);
        var arrived = new List<string>();
        hub.ClipboardArrived += (text, _) => { lock (arrived) arrived.Add(text); };
        await first.SendAsync(Text("a", "twice"));
        await first.SendAsync(Text("b", "twice"));
        await first.SendAsync(Text("c", "shared", "share"));
        await first.SendAsync(Text("d", "last"));
        await Until(() => other.Of("text").Any(m => m.Str("text") == "last"));
        await Until(() => { lock (arrived) return arrived.Count == 4; });
        lock (arrived) Assert.Equal(["twice", "twice", "shared", "last"], arrived);
        Assert.Equal(["twice", "last"], other.Of("text").Select(m => m.Str("text")));
    }

    [Fact]
    public async Task InactivePhonesAreTrackedSavedAndTheirSlotIsReusedClean()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        var first = network.Phones["legacy"];
        await first.SendAsync(Text("old", "of the first phone", "share"));
        await Until(() => hub.Items.Count == 1);
        var second = await network.Add();
        var told = 0;
        hub.DevicesChanged += () => Interlocked.Increment(ref told);

        bool Saved() => JsonDocument.Parse(File.ReadAllText(Path.Combine(network.Root, "data", "devices.json"))).RootElement.GetProperty("Sharing").TryGetProperty("legacy", out _);
        await first.SendAsync(new JsonObject { ["t"] = "forget" });
        await Until(() => hub.Devices.Count == 1 && Volatile.Read(ref told) > 0 && !Saved());

        // Pairing that ends after the owner went to another phone is remembered at once.
        var engine = network.Engines["legacy"];
        Volatile.Write(ref told, 0);
        engine.OnPaired(first.Identity.Pin, "again", Target.Of(first.EndPoint), () => { });
        await Until(() => Volatile.Read(ref told) > 0 && Saved());
        Assert.Equal(second, hub.ActiveDeviceId);

        await first.SendAsync(new JsonObject { ["t"] = "forget" });
        await Until(() => first.Linked);
        await first.SendAsync(new JsonObject { ["t"] = "forget" });
        await Until(() => hub.Devices.Count == 1);
        Assert.NotEmpty(engine.Items);
        var mine = Path.Combine(network.Root, "mine");
        engine.Update(engine.Settings with { AllowPhoneControl = true, PullClipboardOnPaste = true, ShowCodes = false, GlobalHotkeys = false, BarPosition = 0.2, ReceivedFolder = mine });
        Assert.Equal("legacy", hub.AddPhone());
        Assert.Empty(hub.Items);
        Assert.False(hub.Devices.Single(d => d.Id == "legacy").ShareClipboard);
        Assert.Equal(new TreySettings { ReceivedFolder = mine, GlobalHotkeys = false, BarPosition = 0.2 }, hub.Settings);

        // The same for a further phone's slot, and while it is still the selected one.
        var other = network.Engines[second];
        other.Update(other.Settings with { AllowPhoneControl = true, PullClipboardOnPaste = true });
        engine.OnPaired(first.Identity.Pin, "again", Target.Of(first.EndPoint), () => { });
        hub.SelectPhone(second);
        network.Engines["legacy"].Forget();
        await Until(() => engine.Peer is null);
        hub.Forget();
        await Until(() => other.Peer is null);
        engine.OnPaired(first.Identity.Pin, "again", Target.Of(first.EndPoint), () => { });
        Assert.Equal(second, hub.ActiveDeviceId);
        Assert.Equal(second, hub.AddPhone());
        Assert.Equal(new TreySettings { ReceivedFolder = Path.Combine(mine, second), GlobalHotkeys = false, BarPosition = 0.2 }, hub.Settings);

        // It has no name until a phone is paired here. The last one's folder is not given to another.
        Directory.CreateDirectory(Path.Combine(mine, "Test phone"));
        other.OnPaired(network.Phones[second].Identity.Pin, "Test phone", Target.Of(network.Phones[second].EndPoint), () => { });
        await Until(() => other.Settings.ReceivedFolder == Path.Combine(mine, "Test phone (2)"));
    }

    [Fact]
    public async Task FurtherPhonesGetFoldersWithTheirNamesOnceAndKeepThem()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        Directory.CreateDirectory(network.Received);
        File.WriteAllText(Path.Combine(network.Received, "Test phone"), "a file of that name");
        var (second, third) = (await network.Add(), await network.Add());
        string Of(string id) => network.Engines[id].Settings.ReceivedFolder;
        Assert.Equal(Path.Combine(network.Received, "Test phone (2)"), Of(second));
        Assert.Equal(Path.Combine(network.Received, "Test phone (3)"), Of(third));

        var renamed = network.Phones[second].Status("status");
        renamed["name"] = "Another name";
        await network.Phones[second].SendAsync(renamed);
        await Until(() => hub.Devices.Single(d => d.Id == second).Phone.Name == "Another name");
        await network.Hub.DisposeAsync();
        network.Hub = network.Open();
        Assert.Equal(Path.Combine(network.Received, "Test phone (2)"), Of(second));
        Assert.Equal(Path.Combine(network.Received, "Test phone (3)"), Of(third));
        Assert.Equal(network.Received, Of("legacy"));
    }

    [Fact]
    public async Task OldDevicesFileLoadsAndItsPhonesGetNamedFoldersForNewFilesOnly()
    {
        await using var network = new Network();
        await network.Hub.DisposeAsync();
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid().ToString("N")).ToArray();
        var (first, same, odd, custom) = (ids[0], ids[1], ids[2], ids[3]);
        (network.Names[first], network.Names[same], network.Names[odd], network.Names[custom]) = ("Tab S9", "tab s9", "..\\../CON?. ", "Tab S9");
        File.WriteAllText(network.Devices, JsonSerializer.Serialize(new { Active = same, Sharing = ids.ToDictionary(id => id, _ => true) }));
        var chosen = Path.Combine(network.Root, "chosen");
        var data = Directory.CreateDirectory(Path.Combine(network.Root, "data", "phones", custom)).FullName;
        File.WriteAllText(Path.Combine(data, "settings.json"), JsonSerializer.Serialize(new TreySettings { ReceivedFolder = chosen }));
        string Partial(string folder)
        {
            var path = Path.Combine(Directory.CreateDirectory(Transfers.PartialFolder(Path.Combine(network.Received, folder))).FullName, "left.part");
            File.WriteAllText(path, "part");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-2));
            return path;
        }
        var left = Partial(first);
        var old = Path.Combine(network.Received, first, "old.txt");
        File.WriteAllText(old, "stays");

        string Of(string id) => network.Engines[id].Settings.ReceivedFolder;
        void Check()
        {
            Assert.Equal(same, network.Hub.ActiveDeviceId);
            Assert.Equal(5, network.Hub.Devices.Count);
            Assert.Equal(Path.Combine(network.Received, "Tab S9"), Of(first));
            Assert.Equal(Path.Combine(network.Received, "tab s9 (2)"), Of(same));
            Assert.Equal(Path.Combine(network.Received, "_CON"), Of(odd));
            Assert.Equal(chosen, Of(custom));
        }
        network.Hub = network.Open();
        Check();
        Assert.Equal("Tab S9", network.Folder(first));
        Assert.False(Directory.Exists(Path.Combine(network.Received, "Tab S9")));
        await network.Hub.DisposeAsync();
        network.Hub = network.Open();
        Check();

        // The owner may also choose the old folder again.
        network.Hub.Update(network.Hub.Settings with { ReceivedFolder = Path.Combine(network.Received, same) });
        Assert.Equal(Path.Combine(network.Received, same), Of(same));

        // Unfinished files are cleaned out of both folders, and nothing else is.
        var newer = Partial("Tab S9");
        network.Start();
        await Until(() => !File.Exists(left) && !File.Exists(newer));
        Assert.Equal("stays", File.ReadAllText(old));
    }

    [Fact]
    public async Task LinksAndCodesComeFromEveryPhoneWithItsIdAndName()
    {
        await using var network = new Network();
        network.Start();
        var hub = network.Hub;
        await Until(() => hub.Phone.State == LinkState.Connected);
        Assert.False(hub.Several);
        Assert.Null(hub.Recipient);
        var second = await network.Add();
        hub.Update(hub.Settings with { AutoOpenLinks = true });
        hub.SelectPhone("legacy");
        Assert.True(hub.Several);
        Assert.Equal("Test phone", hub.Recipient);
        Assert.False(hub.Settings.AutoOpenLinks);
        Assert.True(hub.SettingsOf(second)!.AutoOpenLinks);

        var phone = network.Phones[second];
        phone.Features = new JsonArray("link-open");
        var status = phone.Status("status");
        status["name"] = "Tablet";
        await phone.SendAsync(status);
        await Until(() => hub.Devices.Single(d => d.Id == second).Phone is { Name: "Tablet" } p && p.Supports("link-open"));
        PhoneLink? link = null;
        PhoneCode? code = null;
        hub.LinkArrived += value => Volatile.Write(ref link, value);
        hub.CodeArrived += value => Volatile.Write(ref code, value);
        await phone.SendAsync(new JsonObject { ["t"] = "link.open", ["id"] = "link-1", ["url"] = "https://example.com/a" });
        await phone.SendAsync(new JsonObject { ["t"] = "code", ["code"] = "482913", ["from"] = "Bank", ["app"] = "Messages" });
        await Until(() => Volatile.Read(ref link) is not null && Volatile.Read(ref code) is not null);
        Assert.Equal(new PhoneLink("https://example.com/a", second, "Tablet"), link);
        Assert.Equal(("482913", second, "Tablet"), (code!.Code, code.DeviceId, code.Device));
        Assert.Equal("legacy", hub.ActiveDeviceId);
    }
}
