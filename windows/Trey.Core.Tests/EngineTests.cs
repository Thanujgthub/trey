using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using Xunit.Abstractions;
using static Trey.Core.Tests.Rig;

namespace Trey.Core.Tests;

public class EngineTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ClientCertificateReachesThePhone()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        Assert.Equal(engine.Identity.Pin, rig.Phone.ClientPins.First());
        Assert.Equal("Test phone", engine.Phone.Name);
        Assert.Equal(82, engine.Phone.Battery);
        Assert.Equal(Lane.Wifi, engine.Phone.Lane);
    }

    [Fact]
    public async Task SameKeyAfterRestartAndNewOneWhenTheCertificateIsGone()
    {
        await using var rig = new Rig();
        string first;
        using (var a = Identity.LoadOrCreate(rig.Data)) first = a.Pin;
        using (var b = Identity.LoadOrCreate(rig.Data)) Assert.Equal(first, b.Pin);
        File.Delete(Path.Combine(rig.Data, "identity.cer"));
        using var c = Identity.LoadOrCreate(rig.Data);
        Assert.NotEqual(first, c.Pin);
    }

    [Fact]
    public async Task WrongPinIsRejected()
    {
        await using var rig = new Rig();
        using var stranger = new TestPhone(Path.Combine(rig.Root, "stranger"));
        var net = new Net(rig.Start().Identity, new AdbServer(0, null), TimeSpan.FromSeconds(1.5));
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(
            () => net.ConnectAsync(Target.Of(stranger.EndPoint), rig.Phone.Identity.Pin, default));
        Assert.Empty(stranger.Messages);
    }

    [Fact]
    public void PairingTestVector()
    {
        static string Pin(string s) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(s)));
        var nonceL = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var nonceP = Enumerable.Range(32, 32).Select(i => (byte)i).ToArray();
        Assert.Equal("Yw3NKWbEM2aRElRIu7JbT/QSpJxzLbLIq8G4WBvXEN0=", Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(nonceL)));
        Assert.Equal("814171", Pairing.Code(Pin("laptop"), Pin("phone"), nonceL, nonceP));
    }

    [Fact]
    public async Task FindsAPhoneAndPairsEndToEnd()
    {
        await using var rig = new Rig(paired: false, (o, phone) => o with { ProbeTargets = [phone.UdpEndPoint], OnlyEndpoints = [phone.EndPoint] });
        rig.Phone.PairingOpen = true;
        var engine = rig.Start();
        Assert.Equal(LinkState.Unpaired, engine.Phone.State);
        engine.StartFinding();
        await Until(() => engine.Found.Count == 1);
        Assert.Equal("Test phone", engine.Found[0].Name);
        engine.Pair(engine.Found[0]);
        await Until(() => engine.Pairing.Step == PairStep.Compare && rig.Phone.Code is not null);
        Assert.Equal(engine.Pairing.Code, rig.Phone.Code);
        engine.AnswerPairing(true);
        await Until(() => engine.Pairing.Step == PairStep.Done && engine.Phone.State == LinkState.Connected);
        engine.StopFinding();
        Assert.Empty(engine.Found);
    }

    [Fact]
    public async Task APhoneOnlyThisLaptopForgotIsFoundAndPairedAgain()
    {
        await using var rig = new Rig(tune: (o, phone) => o with { ProbeTargets = [phone.UdpEndPoint] });
        File.Delete(Path.Combine(rig.Data, "peer.json"));
        var engine = rig.Start();
        engine.StartFinding();
        await Until(() => engine.Found.Count == 1);
        engine.Pair(engine.Found[0]);
        await Until(() => engine.Pairing.Step == PairStep.Compare);
        engine.AnswerPairing(true);
        await Until(() => engine.Phone.State == LinkState.Connected);
        // Known again, and not open: nothing new to show.
        await Until(() => engine.Found.Count == 0);
    }

    [Theory]
    [InlineData(false, true, true, "closed")]
    [InlineData(true, false, true, "no")]
    [InlineData(true, true, false, "no")]
    public async Task PairingCanFail(bool open, bool phoneYes, bool laptopYes, string why)
    {
        await using var rig = new Rig(paired: false);
        (rig.Phone.PairingOpen, rig.Phone.SayYes) = (open, phoneYes);
        var engine = rig.Start();
        engine.PairAddress(rig.Phone.EndPoint.ToString());
        if (open)
        {
            await Until(() => engine.Pairing.Step is PairStep.Compare or PairStep.Failed);
            engine.AnswerPairing(laptopYes);
        }
        await Until(() => engine.Pairing.Step == PairStep.Failed);
        Assert.Equal(why, engine.Pairing.Why);
        Assert.Equal(LinkState.Unpaired, engine.Phone.State);
    }

    [Fact]
    public async Task SendsOneFileAndAZeroByteFile()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var data = Bytes(3_000_000);
        engine.SendFiles([rig.Make("a.bin", data), rig.Make("empty.txt", [])]);
        await Until(() => engine.Items.Count == 2 && engine.Items.All(i => i.State == ItemState.Done));
        Assert.Equal(Hash(data), Hash(rig.Phone.Put("a.bin")));
        Assert.Empty(rig.Phone.Put("empty.txt"));
        Assert.Single(engine.Items.Select(i => i.Batch).Distinct());
        await Until(() => { lock (rig.Changes) return rig.Changes.Any(i => i.Name == "a.bin" && i.State == ItemState.Done && i.Done == data.Length); });
    }

    [Fact]
    public async Task SendsAFolderAndReportsAMissingFile()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        rig.Make(@"trip\one.txt", [1]);
        rig.Make(@"trip\sub\two.txt", [2]);
        rig.Make(@"trip\Thumbs.db", [3]);
        rig.Make(@"trip\sub\desktop.ini", [4]);
        engine.SendFiles([Path.Combine(rig.Root, "out", "trip"), Path.Combine(rig.Root, "nothing.txt")]);
        await Until(() => engine.Items.Count == 3 && engine.Items.All(i => i.State != ItemState.Waiting && i.State != ItemState.Moving));
        Assert.Equal("gone", engine.Items.Single(i => i.State == ItemState.Failed).Why);
        Assert.Equal(["trip/one.txt", "trip/sub/two.txt"], rig.Phone.Saved.Values.Select(s => s.Str("dir") + "/" + s.Str("name")).Order());
    }

    [Fact]
    public async Task SendsTwoHundredSmallFiles()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        engine.SendFiles([.. Enumerable.Range(0, 200).Select(n => rig.Make($"s{n}.txt", [(byte)n]))]);
        await Until(() => rig.Phone.Saved.Count == 200 && engine.Items.All(i => i.State == ItemState.Done), 30);
        Assert.InRange(rig.Phone.ClientPins.Count, 2, 6);

        // Files sent together are one thing, and the last 60 things stay.
        Assert.Equal(200, engine.Items.Count);
        for (var n = 0; n < 59; n++) engine.SendText("note " + n);
        await Until(() => engine.Items.Count == 259 && engine.Items.All(i => i.State == ItemState.Done));
        engine.SendText("one more");
        await Until(() => engine.Items.Count == 60);
    }

    [Fact]
    public async Task ReceivesAnOfferAndAnswersARepeatWithGot()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var data = Bytes(2_500_000);
        rig.Phone.Offer("s-1", "../..\\bad:name?.jpg. ", data, "image/jpeg", thumb: [9, 9]);
        await Until(() => rig.Phone.Of("got").Any());
        var item = Assert.Single(engine.Items);
        Assert.Equal((ItemState.Done, ItemKind.Photo, "badname.jpg"), (item.State, item.Kind, item.Name));
        Assert.Equal(Path.Combine(rig.Received, "badname.jpg"), item.Path);
        Assert.Equal([9, 9], item.Thumb!);
        Assert.Equal(Hash(data), Hash(File.ReadAllBytes(item.Path!)));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000).UtcDateTime, File.GetLastWriteTimeUtc(item.Path!));
        Assert.Contains("ZoneId=3", File.ReadAllText(item.Path + ":Zone.Identifier"));
        Assert.True(new DirectoryInfo(Path.Combine(rig.Received, ".trey-partial")).Attributes.HasFlag(FileAttributes.Hidden));

        rig.Phone.Offer("s-1", "badname.jpg", data);
        await Until(() => rig.Phone.Of("got").Count() == 2);
        Assert.Single(Directory.GetFiles(rig.Received));
        Assert.Equal(1, rig.Phone.Gets);

        rig.Phone.Offer("s-2", "badname.jpg", [1]);
        await Until(() => rig.Phone.Of("got").Count() == 3);
        Assert.True(File.Exists(Path.Combine(rig.Received, "badname (1).jpg")));
    }

    [Fact]
    public async Task SendContinuesAfterACut()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var data = Bytes(20_000_000);
        rig.Phone.CutPutAfter = 7_000_000;
        engine.SendFiles([rig.Make("big.bin", data)]);
        await Until(() => engine.Items.Any(i => i.State == ItemState.Done));
        Assert.Equal([0, 7_000_000], rig.Phone.PutOffsets);
        Assert.Equal(Hash(data), Hash(rig.Phone.Put("big.bin")));
    }

    [Fact]
    public async Task ReceiveContinuesAfterACut()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var data = Bytes(20_000_000);
        rig.Phone.CutGetAfter = 7_000_000;
        rig.Phone.Offer("s-cut", "big.bin", data);
        await Until(() => engine.Items.Any(i => i.State == ItemState.Done));
        Assert.Equal([0, 7_000_000], rig.Phone.GetOffsets);
        Assert.Equal(Hash(data), Hash(File.ReadAllBytes(Path.Combine(rig.Received, "big.bin"))));
    }

    [Theory]
    [InlineData("a.txt", "a.txt")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData(@"C:\x\y.doc", "y.doc")]
    [InlineData("a<b>c:d\"e|f?g*h\u0001.txt", "abcdefgh.txt")]
    [InlineData("name. . ", "name")]
    [InlineData("..", "file")]
    [InlineData("", "file")]
    [InlineData("CON", "_CON")]
    [InlineData("com1.tar.gz", "_com1.tar.gz")]
    [InlineData("lpt9 .txt", "_lpt9 .txt")]
    [InlineData("console.txt", "console.txt")]
    [InlineData("holiday\u202Egpj.exe", "holidaygpj.exe")]
    [InlineData("👨\u200D👩\u200D👧.jpg", "👨\u200D👩\u200D👧.jpg")]
    public void NamesAreCleaned(string given, string expected) => Assert.Equal(expected, Names.Clean(given));

    [Fact]
    public void LongNamesKeepTheirExtension()
    {
        var name = Names.Clean(new string('x', 300) + ".jpeg");
        Assert.Equal(180, name.Length);
        Assert.EndsWith(".jpeg", name);
    }

    [Fact]
    public async Task QueueSurvivesARestart()
    {
        await using var rig = new Rig();
        var data = Bytes(100_000);
        var paired = rig.Phone.PairedPin;
        rig.Phone.PairedPin = null;
        var engine = rig.Start();
        var inTemp = Path.Combine(engine.TempFolder, "dropped.png");
        File.WriteAllBytes(inTemp, data);
        engine.SendFiles([inTemp]);
        engine.SendText("later");
        await engine.DisposeAsync();

        rig.Phone.PairedPin = paired;
        engine = rig.Start();
        Assert.Equal(2, engine.Items.Count);
        await Until(() => engine.Items.All(i => i.State == ItemState.Done));
        Assert.Equal(Hash(data), Hash(rig.Phone.Put("dropped.png")));
        Assert.Equal("later", rig.Phone.Of("text").Single().Str("text"));
    }

    [Fact]
    public async Task TextsAndLinks()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        engine.SendText("https://example.com/a?b=1");
        await Until(() => engine.Items.Count == 1 && engine.Items[0].State == ItemState.Done);
        Assert.Equal(ItemKind.Link, engine.Items[0].Kind);

        var share = new JsonObject { ["t"] = "text", ["id"] = "x-1", ["text"] = "see https://example.com", ["how"] = "share" };
        await rig.Phone.SendAsync(share);
        await rig.Phone.SendAsync(share);
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "text", ["id"] = "x-2", ["text"] = "copied", ["how"] = "copy" });
        await Until(() => { lock (rig.Clipboard) return rig.Clipboard.Count == 2; });
        Assert.Equal(["see https://example.com", "copied"], rig.Clipboard);
        Assert.Equal(2, engine.Items.Count);
        Assert.Equal(ItemKind.Text, engine.Items[0].Kind);
        await Until(() => rig.Phone.Of("got").Count() == 2);
    }

    [Fact]
    public async Task ClipboardMirrorRules()
    {
        await using var rig = new Rig();
        var engine = rig.Start();
        engine.MirrorClipboard("before the link");
        await Until(() => rig.Phone.Linked && engine.Phone.State == LinkState.Connected);
        engine.MirrorClipboard(new string('a', (1 << 20) + 1));
        engine.Update(engine.Settings with { MirrorClipboard = false });
        engine.MirrorClipboard("not wanted");
        engine.Update(engine.Settings with { MirrorClipboard = true });
        engine.MirrorClipboard("yes");
        await Until(() => rig.Phone.Of("text").Any());
        await Task.Delay(100);
        var sent = Assert.Single(rig.Phone.Of("text"));
        Assert.Equal(("yes", "copy"), (sent.Str("text"), sent.Str("how")));

        // Pasted on purpose, so also when mirroring is off.
        engine.Update(engine.Settings with { MirrorClipboard = false });
        Assert.True(engine.SendSecret("hunter2"));
        await Until(() => rig.Phone.Of("text").Count() == 2);
        var secret = rig.Phone.Of("text").Last();
        Assert.Equal(("hunter2", "copy", true), (secret.Str("text"), secret.Str("how"), secret.Bool("secret")));
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "text", ["id"] = "x-1", ["text"] = "1234", ["how"] = "copy", ["secret"] = true });
        await Until(() => { lock (rig.Clipboard) return rig.Clipboard.Contains("secret 1234"); });
        Assert.Empty(engine.Items);
    }

    [Fact]
    public async Task ShotsLoadMoreNewGoneFetchKeep()
    {
        await using var rig = new Rig();
        var data = Bytes(400_000);
        for (var n = 0; n < 45; n++) rig.Phone.AddShot($"m-{n}", 1_800_000_000_000 - n * 1000, data);
        var engine = await rig.Connected();
        await Until(() => engine.Shots.Count == 30);
        engine.LoadMoreShots();
        await Until(() => engine.Shots.Count == 45);
        engine.LoadMoreShots();
        await Task.Delay(100);
        Assert.Equal(2, rig.Phone.Of("photos").Count());

        // A burst in one second, in two frames, newest first.
        foreach (var id in new[] { "m-101", "m-100", "m-99" })
        {
            var fresh = rig.Phone.AddShot(id, 1_800_000_001_000, data);
            await rig.Phone.SendAsync(new JsonObject { ["t"] = "shot.new", ["items"] = new JsonArray(fresh.DeepClone()) });
        }
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "shot.gone", ["ids"] = new JsonArray("m-0", "m-1") });
        await Until(() => engine.Shots.Count == 46);
        Assert.Equal(["m-101", "m-100", "m-99", "m-2"], engine.Shots.Take(4).Select(s => s.Id));

        var shot = engine.Shots[1];
        var both = await Task.WhenAll(engine.FetchAsync(shot), engine.FetchAsync(shot));
        Assert.Equal(both[0], both[1]);
        Assert.Equal(1, rig.Phone.Gets);
        Assert.Equal(Hash(data), Hash(File.ReadAllBytes(both[0])));

        var kept = await engine.KeepAsync(shot);
        Assert.Equal(kept, await engine.KeepAsync(shot));
        Assert.StartsWith(rig.Received, kept);
        Assert.Equal((ItemState.Done, kept), (engine.Items.Single().State, engine.Items.Single().Path));

        rig.Phone.DropAll();
        await Until(() => rig.Phone.Links == 2);
        Assert.NotEmpty(engine.Shots);

        engine.Update(engine.Settings with { ShowShots = false });
        Assert.Empty(engine.Shots);
        engine.Update(engine.Settings with { ShowShots = true });
        await Until(() => engine.Shots.Count == 30);
        rig.Phone.Photos = false;
        await rig.Phone.SendAsync(rig.Phone.Status("status"));
        await Until(() => engine.Shots.Count == 0);
    }

    [Fact]
    public async Task FetchWaitsForTheLinkAndCanBeCancelled()
    {
        await using var rig = new Rig();
        rig.Phone.Files["m-9"] = [1, 2, 3];
        var shot = new Shot("m-9", "n.jpg", "image/jpeg", 3, DateTimeOffset.Now, 1, 1, default, []);
        var paired = rig.Phone.PairedPin;
        rig.Phone.PairedPin = "0";
        var engine = rig.Start();
        using var cancel = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.FetchAsync(shot, cancel: cancel.Token));
        var missing = engine.FetchAsync(shot with { Id = "m-missing" });
        rig.Phone.PairedPin = paired;
        rig.Phone.PairingOpen = true;
        engine.PairAddress(rig.Phone.EndPoint.ToString());
        await Until(() => engine.Pairing.Step == PairStep.Compare);
        engine.AnswerPairing(true);
        await Assert.ThrowsAsync<IOException>(() => missing.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task ANudgeKeepsOnePipeReady()
    {
        await using var rig = new Rig(tune: (o, _) => o with { SpareTtl = TimeSpan.FromSeconds(1) });
        rig.Phone.AddShot("s1", 1000, Rig.Bytes(50_000));
        rig.Phone.AddShot("s2", 900, Rig.Bytes(50_000));
        var engine = await rig.Connected();
        await Until(() => engine.Shots.Count == 2);
        engine.Nudge();
        engine.Nudge();
        await Until(() => rig.Phone.Pipes == 1);
        await Task.Delay(100);
        await engine.FetchAsync(engine.Shots[0]);
        await Task.Delay(100);
        await engine.FetchAsync(engine.Shots[1]);
        Assert.Equal(1, rig.Phone.Pipes);
        await Task.Delay(1500);
        engine.Nudge();
        await Until(() => rig.Phone.Pipes == 2);
    }

    [Fact]
    public async Task ASilentLinkIsNoticed()
    {
        await using var rig = new Rig(tune: (o, _) => o with { PingIdle = TimeSpan.FromMilliseconds(200), PingAway = TimeSpan.FromMilliseconds(200), PongWait = TimeSpan.FromMilliseconds(300) });
        await rig.Connected();
        await Task.Delay(800);
        Assert.Equal(1, rig.Phone.Links);
        rig.Phone.Mute = true;
        await Until(() => rig.Phone.Links >= 2, 5);
    }

    [Fact]
    public async Task RefusedAsUnpairedStopsDialing()
    {
        await using var rig = new Rig();
        rig.Phone.PairedPin = null;
        var engine = rig.Start();
        await Until(() => engine.Phone.Trouble == "unpaired");
        await Task.Delay(600);
        Assert.Single(rig.Phone.ClientPins);
    }

    [Fact]
    public async Task ForgetFromTheLaptop()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        engine.Forget();
        await Until(() => engine.Phone.State == LinkState.Unpaired && rig.Phone.PairedPin is null);
        Assert.False(File.Exists(Path.Combine(rig.Data, "peer.json")));
    }

    [Fact]
    public async Task ForgetFromThePhone()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        await rig.Phone.CopyAsync("c-1", Bytes(5000));
        await Until(() => { lock (rig.Pictures) return rig.Pictures.Count == 1; });
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "forget" });
        await Until(() => engine.Phone.State == LinkState.Unpaired);
        Assert.False(File.Exists(Path.Combine(rig.Data, "peer.json")));
        // Nor its pictures.
        await Until(() => !File.Exists(rig.Pictures[0].Path));
    }

    [Fact]
    public async Task OtherAccountsOfTheLaptopDoNotGetIntoTheData()
    {
        await using var rig = new Rig();
        // As a folder on another drive starts out, with something in it already.
        var before = Path.Combine(rig.Data, "old.txt");
        File.WriteAllText(before, "");
        rig.Start();
        foreach (FileSystemInfo there in (FileSystemInfo[])[new DirectoryInfo(rig.Data), new FileInfo(before), new DirectoryInfo(Path.Combine(rig.Data, "cache"))])
        {
            var rules = (there is DirectoryInfo d ? (FileSystemSecurity)d.GetAccessControl() : ((FileInfo)there).GetAccessControl())
                .GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => r.IdentityReference.Value).Distinct().Order();
            Assert.Equal(new[] { WindowsIdentity.GetCurrent().User!.Value, "S-1-5-18", "S-1-5-32-544" }.Order(), rules);
        }
    }

    [Fact]
    public async Task BrokenJsonStartsClean()
    {
        await using var rig = new Rig();
        File.WriteAllText(Path.Combine(rig.Data, "items.json"), "{\"Items\":[{\"Item\":{");
        File.WriteAllText(Path.Combine(rig.Data, "settings.json"), "nonsense");
        var engine = await rig.Connected();
        Assert.Empty(engine.Items);
        Assert.Equal(rig.Received, engine.Settings.ReceivedFolder);
        Assert.True(File.Exists(Path.Combine(rig.Data, "items.json.bad")));
    }

    [Fact]
    public async Task CancelRemovesAndTellsThePhone()
    {
        await using var rig = new Rig();
        rig.Phone.PairedPin = null;
        var engine = rig.Start();
        engine.SendText("never");
        var id = engine.Items.Single().Id;
        engine.Cancel(id);
        Assert.Empty(engine.Items);
        await Until(() => { lock (rig.Removed) return rig.Removed.Contains(id); });

        // The phone was away: it hears of it once it is back, also after a restart.
        await engine.DisposeAsync();
        rig.Pair();
        await rig.Connected();
        await Until(() => rig.Phone.Of("cancel").Any());
        Assert.Equal(id, rig.Phone.Of("cancel").Single().Str("id"));
    }

    [Fact]
    public async Task ABatchIsCancelledWithOneWord()
    {
        await using var rig = new Rig();
        rig.Phone.CutPutAfter = 0;
        var engine = await rig.Connected();
        var files = Enumerable.Range(0, 20).Select(n => rig.Make($"{n}.bin", Bytes(3_000_000))).ToArray();
        engine.SendFiles(files);
        await Until(() => engine.Items.Count == 20);
        Assert.All(engine.Items, i => Assert.Equal(20, i.BatchOf));
        var batch = engine.Items[0].Batch!;
        engine.Cancel(batch);
        Assert.DoesNotContain(engine.Items, i => i.State is ItemState.Waiting or ItemState.Moving);
        await Until(() => rig.Phone.Of("cancel").Any());
        Assert.Equal(batch, rig.Phone.Of("cancel").Single().Str("id"));

        engine.SendFiles(files);
        await Until(() => engine.Items.Count(i => i.Batch != batch) == 20);
        batch = engine.Items[0].Batch!;
        await rig.Phone.SendAsync(new JsonObject { ["t"] = "cancel", ["id"] = batch });
        await Until(() => !engine.Items.Any(i => i.State is ItemState.Waiting or ItemState.Moving));
    }

    [Fact]
    public async Task OnlyWholeThingsLeaveTheList()
    {
        // No phone: it would be asked to take the waiting one, which has no file.
        await using var rig = new Rig(paired: false);
        var list = rig.Start().ItemList;
        void Add(string name, int files, int waiting = 0)
        {
            for (var n = 0; n < files; n++)
                list.Add(new Entry
                {
                    Item = new BarItem
                    {
                        Id = $"p-{name}-{n}", Direction = Direction.ToPhone, Kind = ItemKind.File, Name = name, At = DateTimeOffset.Now,
                        Batch = name, BatchOf = files, State = n < waiting ? ItemState.Waiting : ItemState.Done,
                    },
                });
        }
        int Left(string name) => list.Items.Count(i => i.Batch == name);

        Add("photo", 1);
        Add("some", 2500);
        Add("many", 3500);
        list.Save();
        Assert.Equal((1, 2500, 3500), (Left("photo"), Left("some"), Left("many")));
        Add("running", 3500, waiting: 1);
        Add("last", 1);
        list.Save();
        Assert.Equal((1, 2500, 0, 3500, 1), (Left("photo"), Left("some"), Left("many"), Left("running"), Left("last")));
    }

    [Fact]
    public async Task StartsAndStopsItsOwnAdb()
    {
        const int port = 5099;
        var sdk = Environment.GetEnvironmentVariable("ANDROID_HOME") ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk");
        var exe = Path.Combine(sdk, "platform-tools", "adb.exe");
        if (!File.Exists(exe)) return;
        var adb = new AdbServer(port, null);
        var clock = Stopwatch.StartNew();
        Assert.False(adb.Ready());
        Assert.InRange(clock.ElapsedMilliseconds, 0, 100);
        adb.Start(exe);
        await Until(adb.Ready);
        // Looking around on Wi-Fi would make Windows ask about the firewall.
        var before = IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Count(l => l.Port == 5353);
        adb.Dispose();
        await Until(() => !adb.Ready());
        Assert.Equal(before, IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Count(l => l.Port == 5353));
    }

    [Fact]
    public async Task TakesTheCableWhenThereIsOne()
    {
        FakeAdb? adb = null;
        await using var rig = new Rig(tune: (o, phone) =>
        {
            adb = new FakeAdb(phone.EndPoint.Port);
            return o with { AdbPort = adb.Port, OnlyEndpoints = [] };
        });
        var engine = await rig.Connected();
        Assert.Equal(Lane.Cable, engine.Phone.Lane);
        engine.SendFiles([rig.Make("c.bin", Bytes(500_000))]);
        await Until(() => engine.Items.Any(i => i.State == ItemState.Done));
        adb!.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCableTellsANewPhoneFromTheKnownOne(bool installedAgain)
    {
        TestPhone? again = null;
        FakeAdb? adb = null;
        await using var rig = new Rig(tune: (o, phone) =>
        {
            if (installedAgain) again = new TestPhone(Path.Combine(o.DataFolder, "again"));
            adb = new FakeAdb((again ?? phone).EndPoint.Port);
            return o with { AdbPort = adb.Port, OnlyEndpoints = [] };
        });
        var engine = rig.Start();
        engine.StartFinding();
        await Until(() => engine.Found.Count == 1);
        Assert.Equal(installedAgain, engine.Found[0].Id != "cable");
        adb!.Dispose();
        again?.Dispose();
    }

    [Fact]
    public async Task DisposeIsQuickWithAStuckTransfer()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        engine.SendFiles([rig.Make("big.bin", new byte[50_000_000])]);
        await Until(() => engine.Items.Any(i => i.State == ItemState.Moving));
        var clock = Stopwatch.StartNew();
        await engine.DisposeAsync();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Throughput(bool check)
    {
        await using var rig = new Rig();
        if (check) rig.Phone.Features = ["transfer-sha256"];
        var engine = await rig.Connected();
        const int size = 256 << 20;
        var data = new byte[size];
        new Random(1).NextBytes(data);
        var path = rig.Make("t.bin", data);
        var clock = Stopwatch.StartNew();
        engine.SendFiles([path]);
        await Until(() => engine.Items.Any(i => i.State == ItemState.Done), 60);
        var up = 256 / clock.Elapsed.TotalSeconds;
        clock.Restart();
        rig.Phone.Offer("s-t", "down.bin", data);
        await Until(() => engine.Items.Any(i => i.Direction == Direction.FromPhone && i.State == ItemState.Done), 60);
        var down = 256 / clock.Elapsed.TotalSeconds;
        var line = $"{(check ? "checked, " : "")}to phone {up:0} MB/s, from phone {down:0} MB/s";
        output.WriteLine(line);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, check ? "throughput-checked.txt" : "throughput.txt"), line);
    }
}
