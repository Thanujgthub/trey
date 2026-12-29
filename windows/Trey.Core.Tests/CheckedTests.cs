using System.Text.Json.Nodes;
using static Trey.Core.Tests.Rig;
using static Trey.Core.Tests.TestPhone;

namespace Trey.Core.Tests;

/// <summary>transfer-sha256 (section 7), and what a power cut leaves behind.</summary>
public class CheckedTests
{
    static Rig Checking()
    {
        var rig = new Rig();
        rig.Phone.Features = ["transfer-sha256"];
        return rig;
    }

    static string Part(Rig rig, string id) => Path.Combine(Transfers.PartialFolder(rig.Received), id + ".part");

    static void Leave(Rig rig, string id, byte[] data)
    {
        Directory.CreateDirectory(Transfers.PartialFolder(rig.Received));
        File.WriteAllBytes(Part(rig, id), data);
    }

    static bool Is(Rig rig, ItemState state) => rig.Engine.Items is [var only] && only.State == state;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3_000_000)]
    public async Task FilesAreCheckedBothWays(int size)
    {
        await using var rig = Checking();
        var engine = await rig.Connected();
        Assert.Contains("transfer-sha256", rig.Phone.LinkOpen!["features"]!.AsArray().Select(f => f!.ToString()));
        var data = Bytes(size);
        engine.SendFiles([rig.Make("up.bin", data)]);
        await Until(() => Is(rig, ItemState.Done));
        Assert.Equal(data, rig.Phone.Put("up.bin"));
        Assert.Equal(Sha(data), Assert.Single(rig.Phone.Dones).Str("sha256"));

        rig.Phone.Offer("s-1", "down.bin", data);
        await Until(() => rig.Phone.Of("got").Any());
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(rig.Received, "down.bin")));
        Assert.All(rig.Phone.Requests, r => Assert.Equal("sha256", r.Str("hash")));
        Assert.All(rig.Phone.Requests, r => Assert.Null(r["prefixSha256"]));
        // Nothing is left on the pipe that the next request would stumble over.
        Assert.Equal(1, rig.Phone.Pipes);
    }

    [Theory]
    [InlineData(7_000_000)]
    [InlineData(20_000_000)] // Every byte came, the "done" did not.
    public async Task ACutDownloadGoesOnFromACheckedPrefix(int cut)
    {
        await using var rig = Checking();
        await rig.Connected();
        var data = Bytes(20_000_000);
        rig.Phone.CutGetAfter = cut;
        rig.Phone.Offer("s-1", "big.bin", data);
        await Until(() => Is(rig, ItemState.Done));
        Assert.Equal([0, cut], rig.Phone.GetOffsets);
        Assert.Equal(Sha(data.AsSpan(0, cut)), rig.Phone.Requests.Last().Str("prefixSha256"));
        Assert.Equal(Hash(data), Hash(File.ReadAllBytes(Path.Combine(rig.Received, "big.bin"))));
    }

    [Theory]
    [InlineData(7_000_000)]
    [InlineData(20_000_000)] // Every byte came, the "done" did not.
    public async Task ACutUploadGoesOnFromACheckedPrefix(int cut)
    {
        await using var rig = Checking();
        await rig.Connected();
        var data = Bytes(20_000_000);
        rig.Phone.CutPutAfter = cut;
        rig.Engine.SendFiles([rig.Make("big.bin", data)]);
        await Until(() => Is(rig, ItemState.Done));
        Assert.Equal([0, cut], rig.Phone.PutOffsets);
        Assert.Equal(Hash(data), Hash(rig.Phone.Put("big.bin")));
        Assert.Equal(Sha(data), rig.Phone.Dones.Last().Str("sha256"));
        Assert.Empty(rig.Phone.Of("cancel"));
    }

    [Fact]
    public async Task AWrongPartIsReplacedOnTheSamePipe()
    {
        await using var rig = Checking();
        await rig.Connected();
        var data = Bytes(400_000);
        Leave(rig, "s-1", Bytes(100_000));
        rig.Phone.Offer("s-1", "a.bin", data);
        await Until(() => rig.Phone.Of("got").Any());
        Assert.Equal([100_000], rig.Phone.GetOffsets);
        Assert.Equal(1, rig.Phone.Pipes);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(rig.Received, "a.bin")));
    }

    [Fact]
    public async Task APartLongerThanTheFileIsReplacedOnTheSamePipe()
    {
        await using var rig = Checking();
        await rig.Connected();
        var hold = rig.Phone.HoldGets = new();
        var before = Bytes(400_000);
        Leave(rig, "s-1", before[..300_000]);
        rig.Phone.Offer("s-1", "a.bin", before);
        await Until(() => rig.Phone.Gets == 1);
        // It became shorter after it was offered.
        var after = Bytes(200_000);
        rig.Phone.Files["s-1"] = after;
        hold.SetResult();
        await Until(() => rig.Phone.Of("got").Any());
        Assert.Equal([300_000], rig.Phone.GetOffsets);
        Assert.Equal(1, rig.Phone.Pipes);
        Assert.Equal(after, File.ReadAllBytes(Path.Combine(rig.Received, "a.bin")));
        Assert.Equal(200_000, rig.Engine.Items[0].Size);
    }

    [Fact]
    public async Task AWrongPrefixOnThePhoneSendsTheFileUnderANewId()
    {
        await using var rig = Checking();
        await rig.Connected();
        var data = Bytes(3_000_000);
        rig.Phone.WrongPrefixes = 1;
        rig.Engine.SendFiles([rig.Make("a.bin", data)]);
        await Until(() => Is(rig, ItemState.Done));
        var ids = rig.Phone.Requests.Select(r => r.Str("id")).ToArray();
        Assert.Equal(2, ids.Distinct().Count());
        await Until(() => rig.Phone.Of("cancel").Any());
        Assert.Equal(ids[0], Assert.Single(rig.Phone.Of("cancel")).Str("id"));
        Assert.Equal(ids[1], Assert.Single(rig.Phone.Saved).Key);
        Assert.Equal(data, rig.Phone.Put("a.bin"));
        Assert.Single(rig.Phone.Dones);
    }

    [Fact]
    public async Task WrongPrefixesDoNotGoOnForever()
    {
        await using var rig = Checking();
        await rig.Connected();
        rig.Phone.WrongPrefixes = 1000;
        rig.Engine.SendFiles([rig.Make("a.bin", Bytes(1000))]);
        await Until(() => Is(rig, ItemState.Failed) && rig.Phone.Of("failed").Any());
        Assert.Equal("corrupt", rig.Engine.Items[0].Why);
        Assert.Equal("corrupt", Assert.Single(rig.Phone.Of("failed")).Str("why"));
        Assert.Equal(4, rig.Phone.Requests.Count);
        Assert.Empty(rig.Phone.Dones);
        // Its owner may try again, with all tries.
        rig.Phone.WrongPrefixes = 2;
        rig.Engine.Retry(rig.Engine.Items[0].Id);
        await Until(() => Is(rig, ItemState.Done));
    }

    [Fact]
    public async Task ACorruptDownloadIsLoadedAgain()
    {
        await using var rig = Checking();
        await rig.Connected();
        var data = Bytes(2_000_000);
        rig.Phone.CorruptGets = 3;
        rig.Phone.Offer("s-1", "a.bin", data);
        await Until(() => rig.Phone.Of("got").Any());
        Assert.Equal([0, 0, 0, 0], rig.Phone.GetOffsets);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(rig.Received, "a.bin")));
        Assert.Empty(rig.Phone.Of("failed"));
    }

    [Theory]
    [InlineData(false, "corrupt")]
    [InlineData(true, "gone")]
    public async Task ADownloadThatStaysWrongFails(bool changing, string why)
    {
        await using var rig = Checking();
        await rig.Connected();
        if (changing) rig.Phone.AbortGets = 1000; else rig.Phone.CorruptGets = 1000;
        rig.Phone.Offer("s-1", "a.bin", Bytes(100_000));
        await Until(() => Is(rig, ItemState.Failed) && rig.Phone.Of("failed").Any());
        Assert.Equal(why, rig.Engine.Items[0].Why);
        Assert.Equal(why, Assert.Single(rig.Phone.Of("failed")).Str("why"));
        Assert.Equal([0, 0, 0, 0], rig.Phone.GetOffsets);
        Assert.Empty(rig.Phone.Of("got"));
        Assert.False(File.Exists(Part(rig, "s-1")));
        Assert.Empty(Directory.GetFiles(rig.Received));
    }

    [Fact]
    public async Task AFileThatChangedOnThePhoneIsLoadedAgain()
    {
        await using var rig = Checking();
        await rig.Connected();
        var data = Bytes(100_000);
        rig.Phone.AbortGets = 1;
        rig.Phone.Offer("s-1", "a.bin", data);
        await Until(() => rig.Phone.Of("got").Any());
        Assert.Equal([0, 0], rig.Phone.GetOffsets);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(rig.Received, "a.bin")));
    }

    [Fact]
    public async Task CorruptPhotosAndCopiesAreNotHandedOn()
    {
        await using var rig = Checking();
        var engine = await rig.Connected();
        rig.Phone.CorruptGets = 1000;
        rig.Phone.Files["m-1"] = [1, 2, 3];
        var shot = new Shot("m-1", "a.jpg", "image/jpeg", 3, DateTimeOffset.Now, 1, 1, default, []);
        Assert.Equal("corrupt", (await Assert.ThrowsAsync<IOException>(() => engine.FetchAsync(shot))).Message);
        await rig.Phone.CopyAsync("c-1", Bytes(1000));
        await Until(() => rig.Phone.Of("failed").Any());
        Assert.Equal("corrupt", rig.Phone.Of("failed").Single().Str("why"));
        Assert.Empty(rig.Pictures);
        rig.Phone.CorruptGets = 1;
        Assert.Equal([1, 2, 3], File.ReadAllBytes(await engine.FetchAsync(shot)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    public async Task AnUploadThatArrivedCorruptIsSentAgain(int times)
    {
        await using var rig = Checking();
        await rig.Connected();
        var data = Bytes(100_000);
        rig.Phone.CorruptPuts = times;
        rig.Engine.SendFiles([rig.Make("a.bin", data)]);
        await Until(() => Is(rig, times == 1 ? ItemState.Done : ItemState.Failed));
        Assert.Equal(times == 1 ? 2 : 4, rig.Phone.Dones.Count);
        if (times == 1) Assert.Equal(data, rig.Phone.Put("a.bin"));
        else Assert.Equal("corrupt", rig.Engine.Items[0].Why);
    }

    [Fact]
    public async Task AFileChangedWhileItIsSentIsTakenBack()
    {
        await using var rig = Checking();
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
        var dones = rig.Phone.Dones.ToArray();
        Assert.True(dones[0].Bool("aborted"));
        Assert.Equal("changed", dones[0].Str("why"));
        Assert.Null(dones[0]["sha256"]);
        Assert.Equal(Sha(second), dones[^1].Str("sha256"));
        Assert.Equal(Hash(second), Hash(rig.Phone.Put("doc.bin")));
        // The old id is taken back on the link, and the pipe is still good.
        await Until(() => rig.Phone.Of("cancel").Any());
        Assert.Equal(rig.Phone.Requests.First().Str("id"), rig.Phone.Of("cancel").First().Str("id"));
        Assert.Equal(1, rig.Phone.Pipes);
    }

    [Fact]
    public async Task AFileThatNeverRestsIsSentToo()
    {
        await using var rig = Checking();
        await rig.Connected();
        var path = rig.Make("log.txt", Bytes(1000));
        using var stop = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            using var log = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 0);
            while (!stop.IsCancellationRequested) { log.Write([1, 2, 3]); Thread.Yield(); }
        });
        rig.Engine.SendFiles([path]);
        try { await Until(() => Is(rig, ItemState.Done)); }
        finally { stop.Cancel(); }
        await writer;
        Assert.InRange(rig.Phone.Dones.Count(d => d.Bool("aborted")), 0, 3);
    }

    [Fact]
    public async Task APhoneBefore14IsAskedAsBefore()
    {
        await using var rig = new Rig();
        rig.Phone.Features = ["link-open"];
        var engine = await rig.Connected();
        var data = Bytes(5_000_000);
        rig.Phone.CutPutAfter = 2_000_000;
        engine.SendFiles([rig.Make("up.bin", data)]);
        await Until(() => Is(rig, ItemState.Done));
        rig.Phone.CutGetAfter = 2_000_000;
        rig.Phone.Offer("s-1", "down.bin", data);
        await Until(() => rig.Phone.Of("got").Any());
        Assert.Equal(["put", "put", "get", "get"], rig.Phone.Requests.Select(r => r.Str("t")));
        Assert.All(rig.Phone.Requests, r => Assert.True(r["hash"] is null && r["prefixSha256"] is null));
        Assert.Empty(rig.Phone.Dones);
        Assert.Equal([0, 2_000_000], rig.Phone.GetOffsets);
        Assert.Equal([0, 2_000_000], rig.Phone.PutOffsets);
        Assert.Equal(data, rig.Phone.Put("up.bin"));
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(rig.Received, "down.bin")));
    }

    [Theory]
    [InlineData(70, true, 64)]
    [InlineData(200, true, 192)]
    // Exactly there: that it was flushed is not certain yet.
    [InlineData(128, true, 64)]
    [InlineData(10, true, 0)]
    [InlineData(0, true, 0)]
    [InlineData(70, false, 70)]
    // From a clock that was ahead: it may be from before Windows started as well.
    [InlineData(70, null, 64)]
    public async Task APartFromBeforeWindowsStartedIsTrustedUpToTheLastFlush(int size, bool? old, int trusted)
    {
        await using var rig = new Rig();
        var part = Path.Combine(rig.Root, "x.part");
        using (var file = File.Create(part)) file.SetLength((long)size << 20);
        if (old is null) File.SetLastWriteTimeUtc(part, DateTime.UtcNow.AddHours(1));
        if (old is true) File.SetLastWriteTimeUtc(part, DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64) - TimeSpan.FromMinutes(1));
        Assert.Equal((long)trusted << 20, Transfers.Trusted(new FileInfo(part)));
        Assert.Equal(0, Transfers.Trusted(new FileInfo(part + ".none")));
    }

    [Theory]
    [InlineData(true, 2020)]
    [InlineData(false, 2020)]
    [InlineData(true, 2100)]
    [InlineData(false, 2100)]
    public async Task ZerosAfterAPowerCutAreLoadedAgain(bool check, int year)
    {
        await using var rig = new Rig();
        if (check) rig.Phone.Features = ["transfer-sha256"];
        await rig.Connected();
        var data = Bytes(80 << 20);
        var left = data[..(70 << 20)];
        left.AsSpan(65 << 20).Clear();
        Leave(rig, "s-1", left);
        File.SetLastWriteTimeUtc(Part(rig, "s-1"), new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        // And cut again before it is past the old end: the zeros must not count as arrived then.
        rig.Phone.CutGetAfter = 1 << 20;
        rig.Phone.Offer("s-1", "film.mp4", data);
        await Until(() => rig.Phone.Of("got").Any());
        Assert.Equal([64 << 20, 65 << 20], rig.Phone.GetOffsets);
        Assert.Equal(Hash(data), Hash(File.ReadAllBytes(Path.Combine(rig.Received, "film.mp4"))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APhoneMayHashALongPrefixForLongerThanAStall(bool up)
    {
        await using var rig = new Rig(tune: (o, _) => o with { PipeStall = TimeSpan.FromSeconds(1) });
        rig.Phone.Features = ["transfer-sha256"];
        await rig.Connected();
        var data = Bytes(80 << 20);
        const int cut = 60 << 20;
        // A stall is one second, 60 MB of hashing are three more.
        rig.Phone.PrefixDelay = 2000;
        if (up)
        {
            rig.Phone.CutPutAfter = cut;
            rig.Engine.SendFiles([rig.Make("big.bin", data)]);
        }
        else
        {
            rig.Phone.CutGetAfter = cut;
            rig.Phone.Offer("s-1", "big.bin", data);
        }
        await Until(() => Is(rig, ItemState.Done));
        Assert.Equal([0, cut], up ? rig.Phone.PutOffsets : rig.Phone.GetOffsets);
        Assert.Equal(Hash(data), Hash(up ? rig.Phone.Put("big.bin") : File.ReadAllBytes(Path.Combine(rig.Received, "big.bin"))));
    }

    [Fact]
    public void PatienceGrowsWithWhatIsHashed()
    {
        var stall = TimeSpan.FromSeconds(30);
        Assert.Equal(stall, Pipe.Patience(stall, 0));
        Assert.Equal(TimeSpan.FromSeconds(30 + 1024), Pipe.Patience(stall, 20L << 30));
    }

    [Fact]
    public async Task ALostLinkEndsALongWaitAtOnce()
    {
        await using var rig = Checking();
        var engine = await rig.Connected();
        rig.Phone.Files["s-1"] = Bytes(10);
        rig.Phone.HoldGets = new();
        await using var pipe = await Pipe.OpenAsync(engine, default);
        var asked = pipe.AskAsync(new JsonObject { ["t"] = "get", ["id"] = "s-1", ["offset"] = 0 }, 20L << 30);
        await Until(() => rig.Phone.Gets == 1);
        pipe.Abort();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    sealed class FullAtTheEdge(string path) : FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 0, FileOptions.Asynchronous)
    {
        public override void Flush(bool flushToDisk)
        {
            if (flushToDisk) throw new IOException("no", unchecked((int)0x80070070));
            base.Flush(flushToDisk);
        }
    }

    [Fact]
    public async Task AFlushThatFailsLeavesNothingTwice()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        const int before = 300_000;
        var data = rig.Phone.Files["s-1"] = Bytes(2 << 20);
        var path = Path.Combine(rig.Root, "x.part");
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        await using var pipe = await Pipe.OpenAsync(engine, default);
        await using (var file = new FullAtTheEdge(path))
        {
            file.Position = Pipe.FlushEvery - before;
            Assert.Equal("data", (await pipe.AskAsync(new JsonObject { ["t"] = "get", ["id"] = "s-1", ["offset"] = 0 })).Str("t"));
            Assert.Equal("full", (await Assert.ThrowsAsync<Final>(() => pipe.ReceiveAsync(file, data.Length, _ => { }, sha))).Why);
        }
        using var left = File.OpenRead(path);
        Assert.Equal(Pipe.FlushEvery, left.Length);
        left.Position = Pipe.FlushEvery - before;
        var tail = new byte[before];
        left.ReadExactly(tail);
        Assert.Equal(Sha(data.AsSpan(0, before)), Sha(tail));
        // The hash is that of what was written.
        Assert.Equal(Sha(tail), Convert.ToHexStringLower(sha.GetCurrentHash()));
    }

    [Fact]
    public async Task WhatStandsStillHasNoSpeed()
    {
        await using var rig = Checking();
        await rig.Connected();
        using var go = new ManualResetEventSlim();
        var stopped = false;
        var slept = 0L;
        rig.Phone.PutAt = (_, at) =>
        {
            if (stopped) return;
            // Slow enough to have a speed, and then nothing more is taken.
            if (at - slept >= 256 << 10) { slept = at; Thread.Sleep(10); }
            if (rig.Engine.Items[0].BytesPerSecond == 0) return;
            Volatile.Write(ref stopped, true);
            go.Wait(30_000);
        };
        rig.Engine.SendFiles([rig.Make("big.bin", Bytes(100_000_000))]);
        await Until(() => Volatile.Read(ref stopped));
        await Until(() => rig.Engine.Items is [{ BytesPerSecond: 0, State: ItemState.Moving }], 8);
        go.Set();
        await Until(() => Is(rig, ItemState.Done));
    }
}
