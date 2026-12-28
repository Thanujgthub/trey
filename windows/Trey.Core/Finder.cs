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
        var targets = options.ProbeTargets ?? (options.OnlyEndpoints is not null ? [] : Broadcasts());
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(listen);
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        var question = Encoding.UTF8.GetBytes(new JsonObject { ["trey"] = 1, ["who"] = engine.Identity.Id }.ToJsonString());
        try
        {
            foreach (var target in targets)
            {
                try { await udp.SendAsync(question, target, limit.Token); }
                catch (SocketException) { }
            }
            while (targets.Count > 0)
            {
                UdpReceiveResult got;
                try { got = await udp.ReceiveAsync(limit.Token); }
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
        // Nothing to ask: still take the listening time so callers can loop.
        if (targets.Count == 0) await Task.Delay(listen, cancel);
    }

    static IReadOnlyList<IPEndPoint> Broadcasts()
    {
        var addresses = Net.Nics().Select(n => n.Broadcast).Prepend(IPAddress.Broadcast).Distinct();
        return [.. addresses.SelectMany(a => Enumerable.Range(Net.FirstPort, Net.LastPort - Net.FirstPort + 1).Select(p => new IPEndPoint(a, p)))];
    }
}
