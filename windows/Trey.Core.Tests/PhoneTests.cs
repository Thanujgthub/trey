using System.Text;
using System.Text.Json.Nodes;
using static Trey.Core.Tests.Rig;

namespace Trey.Core.Tests;

/// <summary>What 1.2.0 added to the link: codes, ringing, and what is copied or captured on the phone.</summary>
public class PhoneTests
{
    static byte[] Png(int count)
    {
        var data = Bytes(count);
        byte[] head = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        head.CopyTo(data, 0);
        return data;
    }

    static JsonObject Code(string code, string from = "Demo Bank") => new() { ["t"] = "code", ["id"] = "k-1", ["code"] = code, ["from"] = from, ["app"] = "Messages" };

    static int Count<T>(List<T> list) { lock (list) return list.Count; }

    static bool Want(Rig rig, params bool[] said) => rig.Phone.Of("want").Select(m => m.Bool("codes")).SequenceEqual(said);

    /// <summary>Comes back once the laptop has seen everything the phone said before.</summary>
    static async Task Settle(Rig rig)
    {
        var id = "x-" + Guid.NewGuid().ToString("N");
        // An offer that cannot be: answered at once, and nothing else happens.
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "offer", ["id"] = id, ["size"] = -1 });
        await Until(() => rig.Phone.Of("failed").Any(m => m.Str("id") == id));
        await Task.Delay(50);
    }

    [Fact]
    public async Task WhatThePhoneLacks()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        // As a phone before 1.2.0 says it.
        Assert.Equal(("1.0.0", Lacks.Nothing), (engine.Phone.App, engine.Phone.Lacks));
        (rig.Phone.App, rig.Phone.Lacks) = ("1.2.0", new JsonArray("bar", "codes", "something new", 5));
        await rig.Phone.SendAsync(rig.Phone.Status("status"));
        await Until(() => engine.Phone.App == "1.2.0");
        Assert.Equal(Lacks.Bar | Lacks.Codes, engine.Phone.Lacks);
        rig.Phone.Lacks = new JsonArray("copy");
        await rig.Phone.SendAsync(rig.Phone.Status("status"));
        await Until(() => engine.Phone.Lacks == Lacks.Copy);
    }

    [Fact]
    public async Task AStatusWithoutItsVersionLeavesThePhoneAsItWas()
    {
        await using var rig = new Rig();
        rig.Phone.App = "1.4.0";
        var engine = await rig.Connected();
        Assert.True(engine.Phone.CanRing);
        var status = rig.Phone.Status("status");
        status.Remove("app");
        status.Remove("name");
        status["battery"] = 41;
        await rig.Phone.SendAsync(status);
        await Until(() => engine.Phone.Battery == 41);
        Assert.Equal(("1.4.0", "Test phone", true), (engine.Phone.App, engine.Phone.Name, engine.Phone.CanRing));

        // A new link starts anew: an old Trey does not say it.
        rig.Phone.App = "";
        rig.Phone.DropAll();
        await Until(() => rig.Phone.Links == 2 && engine.Phone.State == LinkState.Connected);
        Assert.Equal((null, false), (engine.Phone.App, engine.Phone.CanRing));
    }

    [Fact]
    public async Task CodesAreAskedForOnlyWhileTheyCanBeShown()
    {
        await using var rig = new Rig();
        var engine = rig.Start();
        await engine.DisposeAsync();
        engine = new TreyEngine(rig.Options);
        rig.Engine = engine;
        engine.Locked(true);
        engine.Start();
        await Until(() => Want(rig, false));
        engine.Locked(false);
        await Until(() => Want(rig, false, true));
        engine.Locked(false);
        engine.Update(engine.Settings with { ShowCodes = false });
        await Until(() => Want(rig, false, true, false));
        engine.Locked(true);
        engine.Locked(false);
        engine.Update(engine.Settings with { ShowCodes = true });
        await Until(() => Want(rig, false, true, false, true));
        rig.Phone.DropAll();
        await Until(() => Want(rig, false, true, false, true, true));
    }

    [Fact]
    public async Task CodesArriveCleanedAndAreKeptNowhere()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        await rig.Phone.SendAsync(Code("482913", "Demo\n Bank " + new string('x', 100)));
        await Until(() => Count(rig.Codes) == 1);
        Assert.Equal(("482913", "Messages", 60), (rig.Codes[0].Code, rig.Codes[0].App, rig.Codes[0].From.Length));
        Assert.StartsWith("Demo Bank", rig.Codes[0].From);

        foreach (var bad in new[] { "123", "123456789", "12a456", "１２３４", "" }) await rig.Phone.SendAsync(Code(bad));
        engine.Locked(true);
        await rig.Phone.SendAsync(Code("111111"));
        await Settle(rig);
        engine.Locked(false);
        engine.Update(engine.Settings with { ShowCodes = false });
        await rig.Phone.SendAsync(Code("222222"));
        await Settle(rig);
        Assert.Single(rig.Codes);

        await engine.DisposeAsync();
        foreach (var file in Directory.GetFiles(rig.Data, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("482913", Encoding.Latin1.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public async Task RingsUntilThePhoneStopsTheLinkDropsOrAMinutePasses()
    {
        await using var rig = new Rig(tune: (o, _) => o with { RingFor = TimeSpan.FromMilliseconds(600) });
        var engine = rig.Start();
        engine.Ring(true);
        Assert.False(engine.Phone.Rings);
        await Until(() => engine.Phone.State == LinkState.Connected && rig.Phone.Linked);

        engine.Ring(true);
        Assert.True(engine.Phone.Rings);
        engine.Ring(false);
        await Until(() => rig.Phone.Of("ring").Count() == 2);
        Assert.Equal([true, false], rig.Phone.Of("ring").Select(m => m.Bool("on")));
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "ring", ["on"] = false });
        await Until(() => !engine.Phone.Rings);

        engine.Ring(true);
        await Until(() => !engine.Phone.Rings, 3);

        engine.Ring(true);
        rig.Phone.Away = true;
        rig.Phone.DropAll();
        await Until(() => engine.Phone.State == LinkState.Searching);
        Assert.False(engine.Phone.Rings);
    }

    [Fact]
    public async Task CopiedPicturesGoToThePhone()
    {
        await using var rig = new Rig();
        var engine = rig.Start();
        engine.MirrorPicture(Png(100));
        Assert.Equal(0, engine.PictureRoom);
        await Until(() => engine.Phone.State == LinkState.Connected && rig.Phone.Linked);
        Assert.Equal(3_000_000, engine.PictureRoom);
        engine.MirrorPicture(Bytes(100));
        engine.MirrorPicture(Png(3_000_001));
        engine.MirrorPicture([]);
        engine.Update(engine.Settings with { MirrorClipboard = false });
        engine.MirrorPicture(Png(100));
        engine.Update(engine.Settings with { MirrorClipboard = true });

        var big = Png(3_000_000);
        engine.MirrorPicture(big);
        await Until(() => rig.Phone.Of("picture").Any());
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 1];
        engine.MirrorPicture(jpeg);
        await Until(() => rig.Phone.Of("picture").Count() == 2);
        var sent = rig.Phone.Of("picture").ToArray();
        Assert.Equal(("image/png", Hash(big)), (sent[0].Str("mime"), Hash(sent[0].Base64("data"))));
        Assert.Equal("image/jpeg", sent[1].Str("mime"));
        Assert.Equal(jpeg, sent[1].Base64("data"));
        Assert.Equal(1, rig.Phone.Links);
    }

    [Fact]
    public async Task APictureCopiedOnThePhoneArrivesForTheClipboard()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var data = Png(200_000);
        await rig.Phone.CopyAsync("c-1", data);
        await Until(() => Count(rig.Pictures) == 1 && rig.Phone.Of("got").Any());
        Assert.False(rig.Pictures[0].Screenshot);
        Assert.Equal([4, 5], rig.Pictures[0].Thumb);
        Assert.Equal(Hash(data), Hash(File.ReadAllBytes(rig.Pictures[0].Path)));
        Assert.StartsWith(Path.Combine(rig.Data, "cache"), rig.Pictures[0].Path);
        Assert.Empty(engine.Items);

        await rig.Phone.CopyAsync("c-2", data, "application/pdf");
        await Until(() => rig.Phone.Of("failed").Any(m => m.Str("id") == "c-2" && m.Str("why") == "bad"));
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "offer", ["id"] = "c-3", ["name"] = "x.png", ["mime"] = "image/png", ["size"] = 5, ["mtime"] = 1, ["how"] = "copy" });
        await Until(() => rig.Phone.Of("failed").Any(m => m.Str("id") == "c-3" && m.Str("why") == "gone"));

        engine.Update(engine.Settings with { TakeClipboard = false });
        var gets = rig.Phone.Gets;
        await rig.Phone.CopyAsync("c-4", data);
        await Until(() => rig.Phone.Of("got").Any(m => m.Str("id") == "c-4"));
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "text", ["id"] = "x-1", ["text"] = "not wanted", ["how"] = "copy" });
        await Settle(rig);
        Assert.Equal(gets, rig.Phone.Gets);
        Assert.Single(rig.Pictures);
        Assert.DoesNotContain("not wanted", rig.Clipboard);
        Assert.Empty(engine.Items);
    }

    [Theory]
    [InlineData("picture")]
    [InlineData("text")]
    [InlineData("cancel")]
    [InlineData("drop")]
    public async Task OnlyTheNewestCopyArrives(string then)
    {
        await using var rig = new Rig();
        await rig.Connected();
        var hold = rig.Phone.HoldGets = new();
        await rig.Phone.CopyAsync("c-1", Png(50_000));
        await Until(() => rig.Phone.Gets == 1);
        var newer = Png(60_000);
        switch (then)
        {
            case "picture": await rig.Phone.CopyAsync("c-2", newer); break;
            case "text": await rig.Phone.SendAsync(new JsonObject { ["t"] = "text", ["id"] = "x-1", ["text"] = "newer", ["how"] = "copy" }); break;
            case "cancel": await rig.Phone.SendAsync(new JsonObject { ["t"] = "cancel", ["id"] = "c-1" }); break;
            case "drop": rig.Phone.DropAll(); await Until(() => rig.Phone.Links == 2); break;
        }
        if (then != "drop") await Settle(rig);
        hold.SetResult();
        if (then == "picture")
        {
            await Until(() => Count(rig.Pictures) == 1);
            Assert.Equal(Hash(newer), Hash(File.ReadAllBytes(rig.Pictures[0].Path)));
        }
        await Task.Delay(300);
        Assert.Equal(then == "picture" ? 1 : 0, Count(rig.Pictures));
        Assert.DoesNotContain(rig.Phone.Of("got"), m => m.Str("id") == "c-1");
    }

    static JsonObject New(params JsonObject[] shots) => new() { ["t"] = "shot.new", ["items"] = new JsonArray([.. shots.Select(s => s.DeepClone())]) };

    [Fact]
    public async Task ANewScreenshotArrivesByItself()
    {
        await using var rig = new Rig();
        var engine = rig.Start();
        engine.Update(engine.Settings with { ShowShots = false });
        await Until(() => engine.Phone.State == LinkState.Connected && rig.Phone.Linked);
        JsonObject Shot(string id, long taken, bool screen)
        {
            var shot = rig.Phone.AddShot(id, taken, Png(10_000 + (int)(taken % 1000)));
            if (screen) shot["screen"] = true;
            return shot;
        }

        await rig.Phone.SendAsync(New(Shot("m-1", 1_800_000_000_001, false)));
        await rig.Phone.SendAsync(New(Shot("m-3", 1_800_000_000_003, true), Shot("m-2", 1_800_000_000_002, true)));
        await Until(() => Count(rig.Pictures) == 1);
        Assert.True(rig.Pictures[0].Screenshot);
        Assert.Contains("m-3", rig.Pictures[0].Path);
        // The rest of a burst comes afterwards, and is older.
        await rig.Phone.SendAsync(New(Shot("m-0", 1_800_000_000_000, true)));
        engine.Update(engine.Settings with { TakeScreenshots = false });
        await rig.Phone.SendAsync(New(Shot("m-4", 1_800_000_000_004, true)));
        await Settle(rig);
        Assert.Single(rig.Pictures);
        Assert.Equal(1, rig.Phone.Gets);
        Assert.Empty(engine.Shots);
        // Nothing was offered, so there is nothing to answer.
        Assert.DoesNotContain(rig.Phone.Of("got"), m => m.Str("id").StartsWith('m'));
    }
}
