using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using static Trey.Core.Tests.Rig;

namespace Trey.Core.Tests;

/// <summary>Networks that make it hard: no broadcast, no gateway, a tunnel. And keeping many photos in one move.</summary>
public class FindingTests
{
    static Nic Nic(string address, string mask, bool wired = false, string? gateway = null, bool physical = true) =>
        new(IPAddress.Parse(address), IPAddress.Parse(mask), wired, gateway is null ? [] : [IPAddress.Parse(gateway)], physical);

    [Fact]
    public async Task APhoneThatNoBroadcastReachesIsAskedDirectly()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await using var rig = new Rig(paired: false, (o, phone) => o with
        {
            ProbeTargets = [(IPEndPoint)silent.Client.LocalEndPoint!], SweepTargets = [phone.UdpEndPoint], FoundTtl = TimeSpan.FromMilliseconds(500),
        });
        rig.Phone.PairingOpen = true;
        var engine = rig.Start();
        engine.StartFinding();
        await Until(() => engine.Found.Count == 1);
        var rounds = 0;
        for (; silent.Available > 0; rounds++) await silent.ReceiveAsync();
        // Two rounds of nothing come first.
        Assert.InRange(rounds, 3, 5);

        // It stays there, without asking the whole network again and again.
        for (var n = 0; n < 15; n++)
        {
            await Task.Delay(100);
            Assert.Single(engine.Found);
        }
        engine.Pair(engine.Found[0]);
        await Until(() => engine.Pairing.Step == PairStep.Compare);
        engine.AnswerPairing(true);
        await Until(() => engine.Phone.State == LinkState.Connected);
    }

    [Fact]
    public async Task ABroadcastThatWorksIsEnough()
    {
        using var other = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        await using var rig = new Rig(paired: false, (o, phone) => o with
        {
            ProbeTargets = [phone.UdpEndPoint], SweepTargets = [(IPEndPoint)other.Client.LocalEndPoint!], SweepEvery = TimeSpan.Zero,
        });
        rig.Phone.PairingOpen = true;
        var engine = rig.Start();
        engine.StartFinding();
        await Until(() => engine.Found.Count == 1 && rig.Phone.Questions > 8);
        Assert.Equal(0, other.Available);
    }

    [Fact]
    public async Task ASecondPhoneIsFoundWhileTheFirstAnswers()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        TestPhone? second = null;
        await using var rig = new Rig(paired: false, (o, phone) =>
        {
            second = new TestPhone(Path.Combine(Path.GetDirectoryName(phone.Folder)!, "second"));
            return o with
            {
                ProbeTargets = [(IPEndPoint)silent.Client.LocalEndPoint!], SweepTargets = [phone.UdpEndPoint, second.UdpEndPoint], SweepEvery = TimeSpan.FromMilliseconds(600),
            };
        });
        using var other = second!;
        rig.Phone.PairingOpen = true;
        var engine = rig.Start();
        engine.StartFinding();
        await Until(() => engine.Found.Count == 1);
        // It answers every round, but only because it is asked directly: that says nothing about broadcasts.
        var before = rig.Phone.Questions;
        await Until(() => rig.Phone.Questions > before + 4);
        other.PairingOpen = true;
        await Until(() => engine.Found.Count == 2);
        Assert.Contains(engine.Found, f => f.Id == other.Identity.Id);
    }

    [Fact]
    public void WhoIsAskedDependsOnTheNetwork()
    {
        const int ports = Net.LastPort - Net.FirstPort + 1;
        var home = Nic("192.0.2.20", "255.255.255.0", gateway: "192.0.2.1");
        Assert.Equal(2 * ports, Finder.Targets(home, Ask.Nobody, []).Count);
        Assert.Equal(3 * ports, Finder.Targets(home, Ask.Gateways, []).Count);
        var all = Finder.Targets(home, Ask.Everybody, []);
        // Not itself, and the gateway only once on each port.
        Assert.Equal(3 * ports + 252, all.Count);
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.DoesNotContain(all, t => t.Address.Equals(home.Address));

        // At most a /22 of a big network.
        var office = Nic("198.18.5.20", "255.255.0.0", gateway: "198.18.0.1");
        Assert.Equal(3 * ports + 1021, Finder.Targets(office, Ask.Everybody, []).Count);

        // Phones that answered are asked where they are.
        IPEndPoint here = new(IPAddress.Parse("192.0.2.99"), Net.FirstPort), elsewhere = new(IPAddress.Parse("203.0.113.9"), Net.FirstPort);
        Assert.Equal([here], Finder.Targets(home, Ask.Nobody, [here, elsewhere]).Skip(2 * ports));

        // A virtual machine's network has a gateway, too, but no broadcast goes there.
        Assert.Empty(Finder.Targets(home with { Physical = false, Gateways = [] }, Ask.Everybody, []));
    }

    [Fact]
    public void TheHotspotOfThisLaptopIsSearchedWithoutAGateway()
    {
        const NetworkInterfaceType wifi = NetworkInterfaceType.Wireless80211, cable = NetworkInterfaceType.Ethernet;
        Assert.True(Net.IsPhysical(wifi, "Microsoft Wi-Fi Direct Virtual Adapter #2"));
        Assert.True(Net.IsPhysical(cable, "Some GbE Family Controller"));
        Assert.False(Net.IsPhysical(cable, "Hyper-V Virtual Ethernet Adapter"));
        Assert.False(Net.IsPhysical(NetworkInterfaceType.Tunnel, "Tailscale Tunnel"));
        Assert.False(Net.IsPhysical((NetworkInterfaceType)53, "Tailscale Tunnel"));

        var hotspot = Nic("192.0.2.1", "255.255.255.0");
        Assert.True(hotspot.Searchable);
        Assert.Equal(253, Finder.Targets(hotspot, Ask.Everybody, []).Count(t => hotspot.Neighbors().Contains(t.Address)));
        Assert.Equal(Lane.Wifi, Net.LaneOf(Target.Of(IPEndPoint.Parse("192.0.2.77:28739")), [hotspot]));

        Assert.False(Nic("192.0.2.1", "255.255.255.0", wired: true).Searchable);
        Assert.False(Nic("192.0.2.1", "255.255.255.0", physical: false).Searchable);
        // Wi-Fi that got no address from anybody.
        Assert.False(Nic("169.254.7.7", "255.255.0.0").Searchable);
    }

    [Fact]
    public void ATunnelKeepsItsLinkAndIsNeverLocal()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            foreach (var u in nic.GetIPProperties().UnicastAddresses)
                Assert.True(Net.IsMine(u.Address), nic.NetworkInterfaceType.ToString());
        Assert.False(Net.IsMine(IPAddress.Parse("192.0.2.1")));

        var phone = Target.Of(IPEndPoint.Parse("198.18.0.9:28739"));
        foreach (var mask in (string[])["0.0.0.0", "255.255.255.255"])
            Assert.Equal(Lane.Remote, Net.LaneOf(phone, [Nic("198.18.0.8", mask, physical: false)]));
    }

    [Fact]
    public async Task ManyPhotosKeptInOneMoveAreOneThing()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        for (var n = 0; n < 58; n++) engine.SendText("note " + n);
        await Until(() => engine.Items.Count == 58 && engine.Items.All(i => i.State == ItemState.Done));

        var shots = Enumerable.Range(0, 80).Select(n =>
        {
            rig.Phone.Files["m-" + n] = [(byte)n, 1];
            return new Shot("m-" + n, "same.jpg", "image/jpeg", 2, DateTimeOffset.Now, 1, 1, default, []);
        }).ToArray();
        var paths = await Task.WhenAll(shots.Select(s => engine.KeepAsync(s, batch: "b-1", batchOf: shots.Length)));
        Assert.Equal(80, paths.Distinct().Count());
        for (var n = 0; n < 80; n++) Assert.Equal([(byte)n, 1], File.ReadAllBytes(paths[n]));
        engine.ItemList.Save();
        Assert.Equal(58 + 80, engine.Items.Count);
        Assert.Equal(59, engine.Items.Select(i => i.Thing).Distinct().Count());

        // Kept already: the same files, and nothing twice.
        Assert.Equal(paths, await Task.WhenAll(shots.Select(s => engine.KeepAsync(s, batch: "b-2", batchOf: shots.Length))));
        Assert.Equal(58 + 80, engine.Items.Count);

        // One alone is one thing, whatever number comes with it.
        rig.Phone.Files["m-one"] = [7];
        await engine.KeepAsync(shots[0] with { Id = "m-one", Size = 1 }, batchOf: 9);
        Assert.Equal((null, 1), (engine.Items[0].Batch, engine.Items[0].BatchOf));

        engine.Remove("b-1");
        Assert.DoesNotContain(engine.Items, i => i.Batch == "b-1");
        Assert.All(paths, p => Assert.True(File.Exists(p)));
    }
}
