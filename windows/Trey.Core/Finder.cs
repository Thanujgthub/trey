using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Trey.Core;

internal sealed record ProbeReply(string Id, string Name, IPAddress From, int Port, bool Open);

/// <summary>Asks "who is there" over UDP and reads the answers to that question (section 9).</summary>
internal static class Finder
{
    public static async Task ProbeAsync(TreyEngine engine, TimeSpan listen, Action<ProbeReply> heard, CancellationToken cancel)
    {
        var options = engine.Options;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(listen);
        var question = Encoding.UTF8.GetBytes(new JsonObject { ["trey"] = 1, ["who"] = engine.Identity.Id }.ToJsonString());
        var gate = new Lock();
        void Publish(ProbeReply reply) { lock (gate) heard(reply); }

        if (options.ProbeTargets is { Count: > 0 } targets)
            await ListenAsync(IPAddress.Any, targets, question, Publish, limit.Token);
        else if (options.OnlyEndpoints is null && options.ProbeTargets is null)
            await Task.WhenAll(Net.Nics().Where(n => n.Physical && !n.Mask.Equals(IPAddress.Broadcast)).DistinctBy(n => n.Address)
                .Select(n => ListenAsync(n.Address, Broadcasts(n), question, Publish, limit.Token)));
        // With no usable interface, still let the listening interval elapse.
        try { await Task.Delay(Timeout.Infinite, limit.Token); } catch (OperationCanceledException) { }
    }

    static async Task ListenAsync(IPAddress local, IReadOnlyList<IPEndPoint> targets, byte[] question, Action<ProbeReply> heard, CancellationToken cancel)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0)) { EnableBroadcast = true };
            udp.Client.IOControl(-1744830452, [0, 0, 0, 0], null);
            foreach (var target in targets)
            {
                try { await udp.SendAsync(question, target, cancel); }
                catch (SocketException) { }
            }
            while (!cancel.IsCancellationRequested)
            {
                UdpReceiveResult got;
                try { got = await udp.ReceiveAsync(cancel); }
                catch (SocketException) { continue; }
                try
                {
                    if (JsonNode.Parse(got.Buffer) is JsonObject o && o.Num("trey") == 1 && o.Num("port") is > 0 and < 65536)
                        heard(new ProbeReply(o.Str("id"), o.Name(), got.RemoteEndPoint.Address, (int)o.Num("port"), o.Bool("open")));
                }
                // An argument is wrong when a key is there twice.
                catch (Exception e) when (e is System.Text.Json.JsonException or ArgumentException) { }
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { } // The address may have disappeared since enumeration.
    }

    static IReadOnlyList<IPEndPoint> Broadcasts(Nic nic)
    {
        IPAddress[] addresses = [nic.Broadcast, IPAddress.Broadcast];
        return [.. addresses.SelectMany(a => Enumerable.Range(Net.FirstPort, Net.LastPort - Net.FirstPort + 1).Select(p => new IPEndPoint(a, p)))];
    }
}
