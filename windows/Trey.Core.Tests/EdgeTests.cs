using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using static Trey.Core.Tests.Rig;

namespace Trey.Core.Tests;

/// <summary>What went wrong once: bad moments, old leftovers, things that change under way.</summary>
public class EdgeTests
{
    static bool Is(Rig rig, ItemState state) => rig.Engine.Items is [var only] && only.State == state;

    static async Task<Shot> FirstShot(Rig rig)
    {
        await rig.Connected();
        await Until(() => rig.Engine.Shots.Count == 1);
        return rig.Engine.Shots[0];
    }

    static async Task Lose(Rig rig)
    {
        rig.Phone.Away = true;
        rig.Phone.DropAll();
        await Until(() => rig.Engine.Phone.State == LinkState.Searching);
    }

    static async Task Return(Rig rig)
    {
        var links = rig.Phone.Links;
        rig.Phone.Away = false;
        await Until(() => rig.Phone.Links > links);
    }

    [Fact]
    public async Task KilledRightAfterAFileArrivedItDoesNotComeTwice()
    {
        await using var rig = new Rig();
        await rig.Connected();
        var hold = rig.Phone.HoldGets = new();
        rig.Phone.Offer("s-1", "a.jpg", Bytes(50_000));
        var items = Path.Combine(rig.Data, "items.json");
        await Until(() => File.Exists(items) && File.ReadAllText(items).Contains("s-1"));
        File.Copy(items, items + ".old");
        hold.SetResult();
        await Until(() => Is(rig, ItemState.Done) && rig.Phone.Of("got").Any());
        await rig.Engine.DisposeAsync();
        // The file and done.json were written in time, the list was not.
        File.Move(items + ".old", items, true);
        await rig.Connected();
        await Task.Delay(500);
        Assert.Single(Directory.GetFiles(rig.Received));
    }

    [Fact]
    public async Task RemovingAFailedDownloadDeletesItsPart()
    {
        await using var rig = new Rig();
        await rig.Connected();
        rig.Phone.CutGetAfter = 7_000_000;
        rig.Phone.Offer("s-1", "big.bin", Bytes(20_000_000));
        var part = new FileInfo(Path.Combine(rig.Received, ".trey-partial", "s-1.part"));
        await Until(() => { part.Refresh(); return part is { Exists: true, Length: > 0 }; });
        rig.Phone.Files.Clear();
        await Until(() => Is(rig, ItemState.Failed));
        rig.Engine.Remove("s-1");
        Assert.False(File.Exists(part.FullName));
    }

    [Fact]
    public async Task APhotoIsKeptAndLoadedOnce()
    {
        await using var rig = new Rig();
        rig.Phone.AddShot("m-1", 1000, Bytes(100_000));
        var shot = await FirstShot(rig);
        for (var n = 0; n < 501; n++) rig.Engine.ItemList.Keep("old-" + n, "x");
        var first = await rig.Engine.KeepAsync(shot);
        await Lose(rig);
        Assert.Equal(first, await rig.Engine.FetchAsync(shot).WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(first, await rig.Engine.KeepAsync(shot));
        Assert.Equal(1, rig.Phone.Gets);
    }

    [Fact]
    public async Task AnEditedPhotoIsKeptAsItIsNow()
    {
        await using var rig = new Rig();
        rig.Phone.AddShot("m-1", 1000, Bytes(100_000));
        var shot = await FirstShot(rig);
        await rig.Engine.KeepAsync(shot);
        // Cropped on the phone: the same id, other bytes.
        var after = Bytes(80_000);
        rig.Phone.Roll.Clear();
        rig.Phone.AddShot("m-1", 1000, after);
        rig.Phone.DropAll();
        await Until(() => rig.Engine.Shots is [{ Size: 80_000 }]);
        Assert.Equal(Hash(after), Hash(File.ReadAllBytes(await rig.Engine.KeepAsync(rig.Engine.Shots[0]))));
    }

    [Fact]
    public async Task AnOldPartOfAPhotoIsNotContinued()
    {
        await using var rig = new Rig();
        var data = Bytes(400_000);
        var part = Path.Combine(rig.Data, "cache", "m-1", "m-1.jpg.part");
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        File.WriteAllBytes(part, Bytes(100_000));
        rig.Phone.AddShot("m-1", 1000, data);
        var shot = await FirstShot(rig);
        Assert.Equal(Hash(data), Hash(File.ReadAllBytes(await rig.Engine.FetchAsync(shot))));
    }

    [Fact]
    public async Task TryAgainUsesTheNewReceivedFolder()
    {
        await using var rig = new Rig();
        File.WriteAllText(rig.Received, "in the way");
        await rig.Connected();
        rig.Phone.Offer("s-1", "a.bin", Bytes(1000));
        await Until(() => Is(rig, ItemState.Failed));
        var other = Path.Combine(rig.Root, "other");
        rig.Engine.Update(rig.Engine.Settings with { ReceivedFolder = other });
        rig.Engine.Retry("s-1");
        await Until(() => Is(rig, ItemState.Done));
        Assert.Equal(1000, new FileInfo(Path.Combine(other, "a.bin")).Length);
    }

    [Fact]
    public async Task ADriveWithoutRoomIsNotFilled()
    {
        await using var rig = new Rig();
        await rig.Connected();
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "offer", ["id"] = "s-1", ["name"] = "all.bin", ["mime"] = "x/y", ["size"] = 1L << 50, ["mtime"] = 1 });
        await Until(() => Is(rig, ItemState.Failed));
        Assert.Equal("full", rig.Engine.Items[0].Why);
        Assert.Equal(0, rig.Phone.Gets);
    }

    [Fact]
    public async Task AFileChangedWhileItIsSentArrivesAsOneVersion()
    {
        await using var rig = new Rig();
        await rig.Connected();
        var second = new byte[30_000_000];
        Array.Fill(second, (byte)2);
        var path = rig.Make("doc.bin", new byte[30_000_000]);
        var written = 0;
        rig.Phone.PutAt = (_, at) =>
        {
            if (at < 5_000_000 || Interlocked.Exchange(ref written, 1) == 1) return;
            using var again = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            again.Write(second);
        };
        rig.Engine.SendFiles([path]);
        await Until(() => Is(rig, ItemState.Done));
        Assert.Equal(Hash(second), Hash(rig.Phone.Put("doc.bin")));
    }

    [Fact]
    public async Task AFileThatNeverRestsIsSentToo()
    {
        await using var rig = new Rig();
        await rig.Connected();
        var path = rig.Make("log.txt", Bytes(1000));
        using var stop = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            using var log = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 0);
            while (!stop.IsCancellationRequested) { log.Write([1, 2, 3]); Thread.Yield(); }
        });
        rig.Engine.SendFiles([path]);
        try { await Until(() => rig.Engine.Items.Any(i => i.State == ItemState.Done)); }
        finally { stop.Cancel(); }
        await writer;
        Assert.InRange(rig.Phone.Of("cancel").Count(), 0, 50);
    }

    [Fact]
    public async Task ALockedFileIsSentOnceItIsFree()
    {
        await using var rig = new Rig();
        await rig.Connected();
        var (whole, range) = (rig.Make("whole.bin", Bytes(1000)), rig.Make("range.bin", Bytes(5_000_000)));
        using (new FileStream(whole, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (var part = new FileStream(range, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            part.Lock(3_000_000, 1000);
            rig.Engine.SendFiles([whole, range]);
            await Until(() => rig.Engine.Items.Count == 2);
            await Task.Delay(500);
            Assert.DoesNotContain(rig.Engine.Items, i => i.State is ItemState.Failed or ItemState.Done);
        }
        await Until(() => rig.Engine.Items.All(i => i.State == ItemState.Done));
        Assert.Equal(Hash(File.ReadAllBytes(range)), Hash(rig.Phone.Put("range.bin")));
    }

    [Fact]
    public async Task AFileFromBefore1970IsSent()
    {
        await using var rig = new Rig();
        await rig.Connected();
        var path = rig.Make("old.txt", Bytes(100));
        File.SetLastWriteTimeUtc(path, new DateTime(1965, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        rig.Engine.SendFiles([path]);
        await Until(() => Is(rig, ItemState.Done));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelledBatchDoesNotComeBack(bool away)
    {
        await using var rig = new Rig();
        await rig.Connected();
        var hold = rig.Phone.HoldGets = new();
        void Offer(int from, int to) { for (var n = from; n <= to; n++) rig.Phone.Offer("s-" + n, n + ".jpg", Bytes(1000), batch: ("b-1", n, 20)); }
        Offer(1, 5);
        await Until(() => rig.Engine.Items.Count == 5);
        if (away) await Lose(rig);
        rig.Engine.Cancel("b-1");
        Assert.Empty(rig.Engine.Items);
        hold.SetResult();
        if (away) await Return(rig);
        // The phone had not heard of it yet.
        Offer(6, 20);
        await Until(() => rig.Phone.Offers.IsEmpty);
        await Task.Delay(300);
        Assert.Empty(rig.Engine.Items);
        Assert.Empty(Directory.Exists(rig.Received) ? Directory.GetFiles(rig.Received, "*", SearchOption.AllDirectories) : []);
    }

    [Fact]
    public async Task ACancelStopsAFolderThatIsStillBeingRead()
    {
        await using var rig = new Rig();
        await rig.Connected();
        var path = rig.Make("tiny.bin", Bytes(100));
        rig.Engine.SendFiles([.. Enumerable.Repeat(path, 20_000)]);
        await Until(() => rig.Engine.Items.Count > 200);
        rig.Engine.Cancel(rig.Engine.Items[0].Batch!);
        await Until(() => rig.Phone.Of("cancel").Any());
        await Task.Delay(500);
        Assert.InRange(rig.Engine.Items.Count, 0, 5_000);
        Assert.All(rig.Engine.Items, i => Assert.Equal(ItemState.Done, i.State));
    }

    [Fact]
    public async Task ACancelIntoADeadLinkIsToldAgain()
    {
        await using var rig = new Rig();
        await rig.Connected();
        rig.Phone.PutBytesPerSecond = 1_000_000;
        rig.Engine.SendFiles([rig.Make("a.bin", Bytes(5_000_000))]);
        await Until(() => rig.Engine.Items.SingleOrDefault()?.Done > 0);
        var id = rig.Engine.Items[0].Id;
        // Written, never read: what a half open connection does.
        rig.Phone.Mute = true;
        rig.Engine.Cancel(id);
        await Task.Delay(200);
        Assert.Empty(rig.Phone.Of("cancel"));
        rig.Phone.Mute = false;
        rig.Phone.DropAll();
        await Until(() => rig.Phone.Of("cancel").Any(m => m.Str("id") == id));
    }

    [Fact]
    public async Task ForgottenWhileThePhoneIsAnswering()
    {
        await using var rig = new Rig();
        rig.Phone.WelcomeDelay = 500;
        rig.Start();
        await Until(() => !rig.Phone.ClientPins.IsEmpty);
        rig.Engine.Forget();
        await Until(() => rig.Phone.Links == 1);
        await Task.Delay(300);
        Assert.Equal(LinkState.Unpaired, rig.Engine.Phone.State);
    }

    [Fact]
    public async Task APhotoDoesNotWaitForFilms()
    {
        await using var rig = new Rig();
        rig.Phone.PutBytesPerSecond = 2_000_000;
        rig.Phone.AddShot("m-1", 1000, Bytes(100_000));
        var shot = await FirstShot(rig);
        rig.Engine.SendFiles([.. Enumerable.Range(0, 5).Select(n => rig.Make($"film{n}.mp4", Bytes(30_000_000)))]);
        await Until(() => rig.Engine.Items.Count(i => i.State == ItemState.Moving) == 3);
        await rig.Engine.FetchAsync(shot).WaitAsync(TimeSpan.FromSeconds(3));
        rig.Engine.SendFiles([rig.Make("small.txt", Bytes(100))]);
        await Until(() => rig.Engine.Items.Any(i => i is { Name: "small.txt", State: ItemState.Done }), 3);
    }

    [Fact]
    public async Task TextsArriveInOrder()
    {
        await using var rig = new Rig();
        rig.Phone.Away = true;
        rig.Start();
        for (var n = 0; n < 50; n++) rig.Engine.SendText($"text {n:000}");
        rig.Phone.Away = false;
        await Until(() => rig.Phone.Of("text").Any());
        for (var n = 50; n < 300; n++) rig.Engine.MirrorClipboard($"text {n:000}");
        await Until(() => rig.Phone.Of("text").Count() == 300);
        var order = rig.Phone.Of("text").Select(m => m.Str("text")).ToArray();
        Assert.Equal(order.Order(), order);
    }

    [Fact]
    public async Task AParkedPipeIsStillGoodLater()
    {
        await using var rig = new Rig(tune: (o, _) => o with { PipeStall = TimeSpan.FromMilliseconds(300), SpareTtl = TimeSpan.FromSeconds(9) });
        rig.Phone.AddShot("m-1", 1000, Bytes(1000));
        var shot = await FirstShot(rig);
        rig.Engine.Nudge();
        await Until(() => rig.Phone.Pipes == 1);
        await Task.Delay(700);
        await rig.Engine.FetchAsync(shot);
        Assert.Equal(1, rig.Phone.Pipes);
    }

    [Theory]
    [InlineData("peer.json")]
    [InlineData("items.json")]
    [InlineData("identity.cer")]
    public async Task ADataFileInUseWhileTreyStartsCostsNothing(string name)
    {
        await using var rig = new Rig();
        await rig.Connected();
        await Lose(rig);
        rig.Engine.SendText("waiting");
        await rig.Engine.DisposeAsync();
        var scanner = new FileStream(Path.Combine(rig.Data, name), FileMode.Open, FileAccess.Read, FileShare.None);
        _ = Task.Delay(500).ContinueWith(_ => scanner.Dispose());
        rig.Phone.Away = false;
        await rig.Connected();
        await Until(() => Is(rig, ItemState.Done));
    }

    [Theory]
    [InlineData(200, 1_000_000)]
    [InlineData(3, 60_000_000)]
    public async Task ABatchMovesOverToTheCable(int count, int size)
    {
        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var port = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        await using var rig = new Rig(tune: (o, _) => o with { AdbPort = port, LaneTtl = TimeSpan.FromMilliseconds(300), PingIdle = TimeSpan.FromSeconds(2) });
        rig.Phone.PutBytesPerSecond = 5_000_000;
        await rig.Connected();
        rig.Engine.SendFiles([.. Enumerable.Repeat(rig.Make("photo.jpg", Bytes(size)), count)]);
        await Until(() => rig.Phone.Received.Count >= 3);
        var before = rig.Phone.Pipes;
        using var adb = new FakeAdb(rig.Phone.EndPoint.Port, port);
        // Every pipe that carries something: the last one may have nothing to do.
        await Until(() => rig.Phone.Pipes >= before + 3 && rig.Engine.Phone.Lane == Lane.Cable);
        Assert.Contains(rig.Engine.Items, i => i.State != ItemState.Done);
    }

    [Fact]
    public async Task ALongFrameKeepsTheLinkAlive()
    {
        await using var rig = new Rig(tune: (o, _) => o with { PokeStale = TimeSpan.Zero, PokeWait = TimeSpan.FromMilliseconds(300) });
        await rig.Connected();
        var sending = rig.Phone.SendSlowAsync(new JsonObject { ["t"] = "text", ["id"] = "t-1", ["how"] = "share", ["text"] = new string('a', 500_000) }, 30);
        await Task.Delay(200);
        rig.Engine.Nudge();
        await sending;
        await Until(() => Is(rig, ItemState.Done));
        Assert.Equal(1, rig.Phone.Links);
    }

    [Fact]
    public async Task AnotherNetworkEndsADeadLinkAtOnce()
    {
        await using var rig = new Rig(tune: (o, _) => o with { PokeWait = TimeSpan.FromMilliseconds(300) });
        await rig.Connected();
        // Something came just now, over the network that is gone.
        await rig.Phone.SendAsync(rig.Phone.Status("status"));
        await Task.Delay(100);
        rig.Phone.Mute = true;
        rig.Engine.Link.NetworkChanged();
        await Until(() => rig.Phone.Links == 2, 5);
    }

    [Fact]
    public async Task APhoneThatHangsUpIsNotCalledWithoutPause()
    {
        await using var rig = new Rig();
        rig.Phone.HangUp = true;
        rig.Start();
        await Task.Delay(2000);
        Assert.InRange(rig.Phone.Links, 2, 12);
    }
}
