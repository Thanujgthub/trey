using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using static Trey.Core.Tests.Rig;

namespace Trey.Core.Tests;

public class ReleaseTests
{
    static Rig Modern()
    {
        var rig = new Rig();
        rig.Phone.Features = ["clipboard-pull", "link-open", "text-inbox", "capture-clipboard", "phone-quiet", "call-state", "media-lock", "transfer-sha256"];
        return rig;
    }

    static JsonObject Text(string id, string value, string how) =>
        new() { ["t"] = "text", ["id"] = id, ["text"] = value, ["how"] = how };

    [Fact]
    public async Task ForgetDropsBothDirectionsAndPendingFolders()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        rig.Phone.HoldGets = new();
        rig.Phone.Offer("partial", "item.bin", [1, 2]);
        await Until(() => rig.Phone.Gets == 1);
        rig.Phone.Away = true;
        rig.Phone.DropAll();
        await Until(() => engine.Phone.State == LinkState.Searching);
        engine.SendText("first phone only");
        engine.SendFiles([rig.Make("private.txt", [1])]);
        await Until(() => engine.Items.Count == 3);
        Assert.All(engine.Items, i => Assert.Equal(rig.Phone.Identity.Pin, i.PeerPin));
        engine.ItemList.Enqueue(new PendingFiles("pending", [rig.Make("late.txt", [2])], engine.Peer!.Pin));
        engine.RecordLocalClip("ephemeral");
        engine.Forget();
        await Until(() => engine.Phone.State == LinkState.Unpaired);
        Assert.Empty(engine.Items);
        Assert.Empty(engine.RecentClips);
        Assert.Empty(engine.ItemList.Pending);
        await engine.DisposeAsync();
        Assert.Empty(rig.Start().Items);
    }

    [Fact]
    public async Task NewPinDropsLegacyWaitingItemsAndKeepsFinishedHistory()
    {
        await using var rig = new Rig();
        rig.Phone.Away = true;
        var engine = rig.Start();
        engine.SendText("legacy");
        engine.SendText("done");
        engine.ItemList.Update(engine.Items[0].Id, i => i with { State = ItemState.Done });
        engine.ItemList.Update(engine.Items[1].Id, i => i with { PeerPin = null });
        engine.OnPaired(new string('a', 64), "another", Target.Of(rig.Phone.EndPoint), () => { });
        Assert.Equal("done", Assert.Single(engine.Items).Text);
    }

    [Fact]
    public async Task CleanupOnlyReclaimsAbandonedTreyParts()
    {
        await using var rig = new Rig();
        var store = new Store(rig.Data);
        var parts = Transfers.PartialFolder(rig.Received);
        Assert.Equal(".trey-partial", Path.GetFileName(parts));
        var legacy = Path.Combine(rig.Received, ".partial");
        Directory.CreateDirectory(parts);
        Directory.CreateDirectory(legacy);
        string Old(string folder, string name)
        {
            var file = Path.Combine(folder, name);
            File.WriteAllText(file, "keep");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-2));
            return file;
        }
        var orphan = Old(parts, "orphan.part");
        string[] kept = [Old(parts, "active.part"), Old(parts, "user-data"), Old(parts, "name.txt"),
            Old(legacy, "other.part"), Old(legacy, "other"), Path.Combine(parts, "fresh.part")];
        File.WriteAllText(kept[^1], "fresh");
        store.Clean([], parts, id => id == "active");
        store.Clean([], legacy, _ => false);
        Assert.False(File.Exists(orphan));
        Assert.All(kept, path => Assert.True(File.Exists(path)));
    }

    [Fact]
    public void ZeroMasksAndOverlayAddressesDoNotClaimLocalRoutes()
    {
        var target = Target.Of(IPEndPoint.Parse("100.101.102.103:28739"));
        var nic = new Nic(IPAddress.Parse("100.101.102.1"), IPAddress.Any, false, []);
        Assert.False(nic.Holds(target.Ip!.Address));
        Assert.Equal(Lane.Remote, Net.LaneOf(target, [nic]));
        nic = nic with { Mask = IPAddress.Parse("255.192.0.0") };
        Assert.Equal(Lane.Remote, Net.LaneOf(target, [nic]));
        Assert.Equal(Lane.Wifi, Net.LaneOf(target, [nic with { Physical = true }]));
        Assert.Equal(1021, nic.Neighbors().Count());
        Assert.Equal([IPAddress.Parse("100.101.102.2")], (nic with { Mask = IPAddress.Parse("255.255.255.252") }).Neighbors());
        Assert.Empty((nic with { Mask = IPAddress.Broadcast }).Neighbors());
    }

    [Fact]
    public async Task StaleSharesReplayAsHistoryAndNotesWaitForSupport()
    {
        await using var rig = new Rig();
        rig.Phone.Away = true;
        var engine = rig.Start();
        engine.SendText("old");
        engine.ItemList.Update(engine.Items[0].Id, i => i with { At = DateTimeOffset.Now.AddMinutes(-2) });
        engine.SendNote("note");
        await engine.DisposeAsync();
        rig.Phone.Away = false;
        engine = await rig.Connected();
        await Until(() => rig.Phone.Of("text").Any());
        Assert.True(Assert.Single(rig.Phone.Of("text")).Bool("old"));
        Assert.False(engine.OpenLinkOnPhone("https://example.com"));
        Assert.False(engine.RequestPhoneCapture(true));
        rig.Phone.Features = ["text-inbox"];
        await rig.Phone.SendAsync(rig.Phone.Status("status"));
        await Until(() => engine.Items.All(i => i.State == ItemState.Done));
        Assert.Equal("inbox", rig.Phone.Of("text").Last().Str("how"));
        Assert.False(rig.Phone.Of("text").Last().Bool("old"));
    }

    [Fact]
    public async Task InboxAndOldSharesNeverWriteTheClipboard()
    {
        await using var rig = Modern();
        var engine = await rig.Connected();
        var old = Text("old", "earlier", "share");
        old["old"] = true;
        await rig.Phone.SendAsync(old);
        await rig.Phone.SendAsync(Text("note", new string('é', 8192), "inbox"));
        await rig.Phone.SendAsync(Text("note", "duplicate", "inbox"));
        await rig.Phone.SendAsync(Text("oversize", new string('é', 8193), "inbox"));
        await Until(() => rig.Phone.Of("got").Count() == 3 && rig.Phone.Of("failed").Any());
        Assert.Equal("bad", rig.Phone.Of("failed").Single().Str("why"));
        Assert.Equal(2, engine.Items.Count);
        Assert.Empty(rig.Clipboard);
        Assert.Empty(engine.RecentClips);
    }

    [Fact]
    public async Task CopiesDedupeAndQueuedCopiesDoNotOutliveTheSetting()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        engine.MirrorClipboard("first");
        engine.MirrorClipboard("first");
        await rig.Phone.SendAsync(Text("from", "remote", "copy"));
        await Until(() => rig.Clipboard.Count == 1 && rig.Phone.Of("text").Any());
        engine.MirrorClipboard("remote");
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.InOrder(() => barrier.Task);
        engine.MirrorClipboard("stale");
        engine.MirrorPicture([0xff, 0xd8, 0xff, 0x11]);
        Assert.True(engine.SendSecret("private"));
        engine.Update(engine.Settings with { MirrorClipboard = false });
        engine.Update(engine.Settings with { MirrorClipboard = true });
        barrier.SetResult();
        engine.MirrorClipboard("last");
        await Until(() => rig.Phone.Of("text").Any(t => t.Str("text") == "last"));
        Assert.Equal(["first", "last"], rig.Phone.Of("text").Select(t => t.Str("text")));
        Assert.Empty(rig.Phone.Of("picture"));
        Assert.DoesNotContain(engine.RecentClips, c => c.Text == "private");
    }

    [Fact]
    public async Task ReCopyingAfterPhoneCopyOrSecretReachesPhone()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();

        // Laptop A -> Phone B -> Laptop A
        engine.MirrorClipboard("alpha");
        await Until(() => rig.Phone.Of("text").Count() == 1);
        await rig.Phone.SendAsync(Text("from-b", "beta", "copy"));
        await Until(() => rig.Clipboard.Count == 1);
        engine.MirrorClipboard("alpha");
        await Until(() => rig.Phone.Of("text").Count() == 2);

        // Phone B -> Laptop C -> Laptop B
        engine.MirrorClipboard("gamma");
        await Until(() => rig.Phone.Of("text").Count() == 3);
        engine.MirrorClipboard("beta");
        await Until(() => rig.Phone.Of("text").Count() == 4);

        // Laptop A -> SendSecret S -> Laptop A
        engine.MirrorClipboard("alpha");
        await Until(() => rig.Phone.Of("text").Count() == 5);
        Assert.True(engine.SendSecret("secret-s"));
        await Until(() => rig.Phone.Of("text").Count() == 6);
        engine.MirrorClipboard("alpha");
        await Until(() => rig.Phone.Of("text").Count() == 7);

        Assert.Equal(
            ["alpha", "alpha", "gamma", "beta", "alpha", "secret-s", "alpha"],
            rig.Phone.Of("text").Select(t => t.Str("text")));
    }

    [Fact]
    public async Task ClipsAreNewestFirstPrivateAndClearedOnLock()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        for (var n = 0; n < 7; n++) engine.RecordLocalClip($"clip{n}");
        engine.RecordLocalClip("clip4");
        await rig.Phone.SendAsync(Text("url", "https://example.org", "copy"));
        var secret = Text("secret", "password", "copy");
        secret["secret"] = true;
        await rig.Phone.SendAsync(secret);
        await Until(() => rig.Clipboard.Count == 2);
        engine.RecordLocalClip("password");
        Assert.Equal(["https://example.org", "clip4", "clip6", "clip5", "clip3"], engine.RecentClips.Select(c => c.Text));
        Assert.True(engine.RecentClips[0].IsLink);
        Assert.Equal(Direction.FromPhone, engine.RecentClips[0].From);
        engine.Locked(true);
        engine.RecordLocalClip("locked");
        Assert.Empty(engine.RecentClips);
        engine.Locked(false);
        engine.RecordLocalClip("again");
        await engine.DisposeAsync();
        Assert.Empty(engine.RecentClips);
        Assert.DoesNotContain("password", File.ReadAllText(Path.Combine(rig.Data, "items.json")));
    }

    [Fact]
    public async Task FourPinnedThingsSurviveTrimmingAndRestart()
    {
        await using var rig = new Rig(paired: false);
        var engine = rig.Start();
        for (var n = 0; n < 80; n++)
        {
            engine.SendText(n.ToString());
            var id = engine.Items[0].Id;
            engine.ItemList.Update(id, i => i with { State = ItemState.Done });
            if (n < 5) engine.Pin(id, true);
        }
        await engine.DisposeAsync();
        engine = rig.Start();
        Assert.Equal(60, engine.Items.Count);
        Assert.Equal(["3", "2", "1", "0"], engine.Items.Where(i => i.Pinned).Select(i => i.Text));
        engine.Pin(engine.Items[^1].Id, false);
        engine.Pin(engine.Items[0].Id, true);
        Assert.True(engine.Items[0].Pinned);
    }

    [Fact]
    public async Task LinkOpenRequiresWebUrlsAndAcknowledgesDuplicatesOncePerFrame()
    {
        await using var rig = Modern();
        var engine = await rig.Connected();
        Assert.True(JsonNode.DeepEquals(rig.Phone.Features, rig.Phone.LinkOpen!["features"]));
        var opened = new ConcurrentQueue<string>();
        engine.LinkArrived += opened.Enqueue;
        const string url = "https://example.org/a?q=1#foo";
        string[] bad = ["file:///C:/x", "http:///none", "https://x@y.test", "https://@example.org", "https://x\ny",
            "javascript:alert(1)", "https://example.org/" + new string('é', 2048)];
        foreach (var invalid in bad) Assert.False(engine.OpenLinkOnPhone(invalid));
        Assert.True(engine.OpenLinkOnPhone(url));
        var frame = new JsonObject { ["t"] = "link.open", ["id"] = "good", ["url"] = url };
        await rig.Phone.SendAsync(frame);
        await rig.Phone.SendAsync(frame);
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "link.open", ["id"] = "bad", ["url"] = bad[2] });
        await Until(() => opened.Count > 0 && rig.Phone.Of("got").Count() == 2 && rig.Phone.Of("failed").Any() && rig.Phone.Of("link.open").Any());
        Assert.Equal(url, Assert.Single(opened));
        Assert.Equal("bad", rig.Phone.Of("failed").Single().Str("why"));
        Assert.Empty(rig.Clipboard);
    }

    [Fact]
    public async Task QuietAndCallAreEphemeral()
    {
        await using var rig = Modern();
        var engine = await rig.Connected();
        engine.SetPhoneQuiet(12);
        engine.SetPhoneQuiet(900_000);
        engine.SetPhoneQuiet(3_600_000);
        engine.SetPhoneQuiet(0);
        var status = rig.Phone.Status("status");
        status["quietForMs"] = 350;
        await rig.Phone.SendAsync(status);
        await Until(() => engine.Phone.IsQuiet && rig.Phone.Of("quiet.set").Count() == 3);
        Assert.Equal([900_000L, 3_600_000L, 0L], rig.Phone.Of("quiet.set").Select(m => m.Num("ms")));
        await Until(() => !engine.Phone.IsQuiet);
        var call = new JsonObject { ["t"] = "call", ["on"] = true, ["from"] = "caller", ["app"] = "dialer" };
        await rig.Phone.SendAsync(call);
        await Until(() => engine.Phone.Call?.From == "caller" && engine.Phone.InCall);
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "call", ["on"] = false, ["active"] = true });
        await Until(() => engine.Phone.Call is null && engine.Phone.InCall);
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "call", ["on"] = false, ["active"] = false });
        await Until(() => !engine.Phone.InCall);
        await rig.Phone.SendAsync(call);
        await Until(() => engine.Phone.Call is not null && engine.Phone.InCall);
        rig.Phone.Away = true;
        rig.Phone.DropAll();
        await Until(() => engine.Phone.State == LinkState.Searching);
        Assert.Null(engine.Phone.Call);
        Assert.False(engine.Phone.InCall);
        Assert.Empty(engine.Phone.Features);
    }

    [Theory]
    [InlineData(true, "application/pdf")]
    [InlineData(false, "image/jpeg")]
    public async Task OnlyFreshRequestedCapturesPaste(bool scan, string mime)
    {
        await using var rig = Modern();
        var engine = await rig.Connected();
        Assert.True(engine.RequestPhoneCapture(scan));
        await Until(() => rig.Phone.Of("capture.ask").Any());
        Assert.Equal(scan, Assert.Single(rig.Phone.Of("capture.ask")).Bool("scan"));
        async Task Offer(string id, bool paste, int age)
        {
            rig.Phone.Files[id] = [1, 2, 3];
            await rig.Phone.SendAsync(new JsonObject
            {
                ["t"] = "offer", ["id"] = id, ["name"] = id + (scan ? ".pdf" : ".jpg"),
                ["how"] = "capture", ["paste"] = paste, ["mime"] = mime, ["size"] = 3,
                ["mtime"] = DateTimeOffset.UtcNow.AddMinutes(-age).ToUnixTimeMilliseconds(),
            });
        }
        await Offer("fresh", true, 0);
        await Offer("old", true, 5);
        await Offer("item", false, 0);
        await Until(() => rig.Pictures.Count > 0 && rig.Phone.Of("got").Count() == 3);
        Assert.Equal(3, engine.Items.Count);
        var picture = Assert.Single(rig.Pictures);
        Assert.True(picture.Capture);
        Assert.Equal(scan, picture.IsPdf);
        Assert.StartsWith("fresh", Path.GetFileName(picture.Path));
    }

    [Fact]
    public async Task LaptopReportsChangesAndOnlyAcceptsAllowedCommands()
    {
        await using var rig = Modern();
        var engine = await rig.Connected();
        var received = new ConcurrentQueue<string>();
        engine.PhoneCommandArrived += received.Enqueue;
        Task Command(string command) => rig.Phone.SendAsync(new JsonObject { ["t"] = "laptop.cmd", ["do"] = command });
        void Report() => engine.ReportLaptopState(75, true, true, false, "title", true);
        Report();
        Report();
        await Command("sleep");
        await rig.Phone.SendAsync(Text("barrier", "arrived", "copy"));
        await Until(() => rig.Clipboard.Count == 1 && rig.Phone.Of("laptop.status").Any());
        Assert.False(Assert.Single(rig.Phone.Of("laptop.status")).Bool("canControl"));
        Assert.Empty(received);
        engine.Update(engine.Settings with { AllowPhoneControl = true });
        Report();
        await Command("invalid");
        string[] allowed = ["play-pause", "next", "mute", "lock", "sleep"];
        foreach (var command in allowed) await Command(command);
        await Until(() => received.Count >= 5 && rig.Phone.Of("laptop.status").Count() >= 2);
        Assert.Equal(allowed, received.ToArray());
        var status = rig.Phone.Of("laptop.status").ToArray();
        Assert.Equal(2, status.Length);
        Assert.True(status[1].Bool("canControl"));
        Assert.Equal(75, status[1].Num("battery"));
        Assert.Equal("title", status[1].Str("title"));
    }

    [Fact]
    public async Task DowngradeDiscardsAParkedPipeAndRestartsAnActiveOne()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var pipe = await Pipe.OpenAsync(engine, engine.Stopping);
        Assert.Equal(Lane.Wifi, pipe.Lane);
        await engine.Transfers.ParkAsync(pipe);
        Assert.Same(pipe, engine.Transfers.TakeSpare());
        await engine.Transfers.ParkAsync(pipe);
        engine.Transfers.LaneIs(Lane.Remote);
        Assert.Null(engine.Transfers.TakeSpare());
        engine.Transfers.LaneIs(Lane.Wifi);
        var hold = rig.Phone.HoldGets = new();
        rig.Phone.Offer("down", "down.bin", [1, 2, 3]);
        await Until(() => rig.Phone.Gets == 1);
        engine.Transfers.LaneIs(Lane.Remote);
        await Until(() => rig.Phone.Gets > 1);
        hold.SetResult();
        await Until(() => engine.Items[0].State == ItemState.Done);
    }

    [Fact]
    public async Task QueuedCopiesNeverCrossAReconnect()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.InOrder(() => barrier.Task);
        engine.MirrorClipboard("prior session");
        Assert.True(engine.SendSecret("sensitive"));
        engine.MirrorPicture([0xff, 0xd8, 0xff, 1]);
        rig.Phone.DropAll();
        await Until(() => rig.Phone.Links >= 2 && engine.Link.Connected && engine.Phone.State == LinkState.Connected);
        barrier.SetResult();
        engine.SendText("new session");
        await Until(() => engine.Items is [{ State: ItemState.Done }]);
        Assert.Equal("new session", Assert.Single(rig.Phone.Of("text")).Str("text"));
        Assert.Empty(rig.Phone.Of("picture"));
    }

    [Fact]
    public async Task PendingRootsResumeAndTheLastSettingsWin()
    {
        await using var rig = new Rig();
        var engine = new TreyEngine(rig.Options);
        engine.SendFiles([rig.Make("pending.txt", [1, 2, 3])]);
        for (var n = 0; n < 10; n++) engine.Update(engine.Settings with { BarPosition = n / 10.0 });
        await engine.DisposeAsync();
        engine = await rig.Connected();
        Assert.Equal(0.9, engine.Settings.BarPosition);
        await Until(() => engine.Items is [{ State: ItemState.Done }]);
        Assert.Equal("pending.txt", engine.Items[0].Name);
        Assert.Empty(engine.ItemList.Pending);
    }

    [Fact]
    public async Task UpdatedStatusRetainsHistoryOnlyForLinkDiscovery()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var status = rig.Phone.Status("status");
        status["addrs"] = new JsonArray("192.0.2.1", "192.0.2.2");
        await rig.Phone.SendAsync(status);
        await Until(() => engine.Peer?.LiveAddresses.Length == 2);
        status["addrs"] = new JsonArray("192.0.2.2");
        await rig.Phone.SendAsync(status);
        await Until(() => engine.Peer?.LiveAddresses.Length == 1);
        Assert.Equal("192.0.2.2", engine.Peer!.LiveAddresses[0].Address.ToString());
        Assert.Contains(engine.Peer.Addresses, a => a.StartsWith("192.0.2.1:", StringComparison.Ordinal));
        Assert.DoesNotContain("LiveAddresses", File.ReadAllText(Path.Combine(rig.Data, "peer.json")));
    }

    [Fact]
    public async Task OnlyTheAnswerToTheLastQuestionIsShown()
    {
        await using var rig = new Rig();
        rig.Phone.AnswerPhotos = false;
        for (var n = 0; n < 3; n++) rig.Phone.AddShot("m-" + n, 1000 - n, [1]);
        var engine = await rig.Connected();
        await Until(() => rig.Phone.Of("photos").Count() == 1);
        Task Answer(int from, int count, bool end) => rig.Phone.SendAsync(new JsonObject
        {
            ["t"] = "shots", ["items"] = new JsonArray([.. rig.Phone.Roll.Skip(from).Take(count).Select(s => s.DeepClone())]), ["end"] = end,
        });
        await Answer(0, 1, end: false);
        await rig.Phone.SendAsync(Text("barrier", "arrived", "copy"));
        await Until(() => rig.Clipboard.Count == 1);
        engine.Update(engine.Settings with { ShowShots = false });
        engine.Update(engine.Settings with { ShowShots = true });
        await Answer(1, 2, end: true);
        await Answer(0, 3, end: true);
        await Until(() => engine.Shots.Count > 0);
        Assert.Equal(3, engine.Shots.Count);
    }

    [Fact]
    public async Task SameSizeEditedShotGetsItsOwnCacheEntry()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var shot = new Shot("m-1", "image.jpg", "image/jpeg", 3, DateTimeOffset.Now, 1, 1, default, []);
        rig.Phone.Files[shot.Id] = [1, 2, 3];
        var original = await engine.FetchAsync(shot);
        rig.Phone.Files[shot.Id] = [4, 5, 6];
        var edited = await engine.FetchAsync(shot with { Taken = shot.Taken.AddSeconds(1) });
        Assert.NotEqual(original, edited);
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(edited));
    }
}
