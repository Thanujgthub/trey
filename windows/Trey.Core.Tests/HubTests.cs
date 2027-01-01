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
                File.WriteAllText(Path.Combine(options.DataFolder, "peer.json"), JsonSerializer.Serialize(new Peer { Pin = phone.Identity.Pin, Name = id, Port = phone.EndPoint.Port }));
            }
            return Engines[id] = new TreyEngine(options with { OnlyEndpoints = [phone.EndPoint], RoundGap = TimeSpan.FromMilliseconds(50) });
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
            return id;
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
}
