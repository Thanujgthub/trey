using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Trey.Core;

/// <param name="Asked">Where on the phone the question arrived.</param>
internal sealed record ProbeReply(string Id, string Name, IPAddress From, int Port, bool Open, IPEndPoint Asked);

/// <summary>Whom to ask besides the broadcast.</summary>
internal enum Ask { Nobody, Gateways, Everybody }

/// <summary>Asks "who is there" over UDP and reads the answers to that question (section 9).</summary>
internal static class Finder
{
    // A whole /22 in about three seconds: routers and access points take that without dropping anything.
    const int Burst = 32;
    static readonly TimeSpan BurstGap = TimeSpan.FromMilliseconds(100);

    /// <param name="known">Phones that answered before. They are asked directly, too: the broadcast may never have reached them.</param>
    public static async Task ProbeAsync(TreyEngine engine, TimeSpan listen, Action<ProbeReply> heard, CancellationToken cancel,
        Ask ask = Ask.Nobody, IReadOnlyList<IPEndPoint>? known = null)
    {
        var options = engine.Options;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var question = Encoding.UTF8.GetBytes(new JsonObject { ["trey"] = 1, ["who"] = engine.Identity.Id }.ToJsonString());
        var gate = new Lock();
        void Publish(ProbeReply reply) { lock (gate) heard(reply); }

        List<(IPAddress Local, IReadOnlyList<IPEndPoint> Targets)> sockets = [];
        if (options.ProbeTargets is { Count: > 0 } targets)
            sockets.Add((IPAddress.Any, [.. targets, .. known ?? [], .. ask == Ask.Everybody ? options.SweepTargets ?? [] : []]));
        else if (options.OnlyEndpoints is null && options.ProbeTargets is null)
            sockets.AddRange(Net.Nics().DistinctBy(n => n.Address).Select(n => (n.Address, Targets(n, ask, known ?? []))).Where(s => s.Item2.Count > 0));
        // The last one asked gets as long to answer as the first.
        limit.CancelAfter(listen + BurstGap * (sockets.Select(s => s.Targets.Count).DefaultIfEmpty().Max() / Burst));
        await Task.WhenAll(sockets.Select(s => ListenAsync(s.Local, s.Targets, question, Publish, limit.Token)));
        // With no usable interface, still let the listening interval elapse.
        try { await Task.Delay(Timeout.Infinite, limit.Token); } catch (OperationCanceledException) { }
    }

    static async Task ListenAsync(IPAddress local, IReadOnlyList<IPEndPoint> targets, byte[] question, Action<ProbeReply> heard, CancellationToken cancel)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0)) { EnableBroadcast = true };
            udp.Client.IOControl(-1744830452, [0, 0, 0, 0], null);
            // Answers come in while the rest is still being asked.
            _ = SendAsync(udp, targets, question, cancel).Observe();
            while (!cancel.IsCancellationRequested)
            {
                UdpReceiveResult got;
                try { got = await udp.ReceiveAsync(cancel); }
                catch (SocketException) { continue; }
                try
                {
                    if (JsonNode.Parse(got.Buffer) is JsonObject o && o.Num("trey") == 1 && o.Num("port") is > 0 and < 65536)
                        heard(new ProbeReply(o.Str("id"), o.Name(), got.RemoteEndPoint.Address, (int)o.Num("port"), o.Bool("open"), got.RemoteEndPoint));
                }
                // An argument is wrong when a key is there twice.
                catch (Exception e) when (e is System.Text.Json.JsonException or ArgumentException) { }
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { } // The address may have disappeared since enumeration.
    }

    static async Task SendAsync(UdpClient udp, IReadOnlyList<IPEndPoint> targets, byte[] question, CancellationToken cancel)
    {
        for (var n = 0; n < targets.Count; n++)
        {
            if (n > 0 && n % Burst == 0) await Task.Delay(BurstGap, cancel);
            try { await udp.SendAsync(question, targets[n], cancel); }
            catch (SocketException) { }
        }
    }

    /// <summary>What goes out on one interface, the likely ones first.</summary>
    internal static IReadOnlyList<IPEndPoint> Targets(Nic nic, Ask ask, IReadOnlyList<IPEndPoint> known)
    {
        static IEnumerable<IPEndPoint> Ports(IPAddress a) => Enumerable.Range(Net.FirstPort, Net.LastPort - Net.FirstPort + 1).Select(p => new IPEndPoint(a, p));
        var list = new List<IPEndPoint>();
        if (nic.Physical && !nic.Mask.Equals(IPAddress.Broadcast)) list.AddRange([.. Ports(nic.Broadcast), .. Ports(IPAddress.Broadcast)]);
        list.AddRange(known.Where(k => nic.Holds(k.Address) || nic.Gateways.Contains(k.Address)));
        if (ask >= Ask.Gateways) list.AddRange(nic.Gateways.SelectMany(Ports));
        // Only the first port: nine times a whole subnet is too much for a phone that had to move to another one.
        if (ask == Ask.Everybody && nic.Searchable) list.AddRange(nic.Neighbors().Except(nic.Gateways).Select(a => new IPEndPoint(a, Net.FirstPort)));
        return list;
    }
}
