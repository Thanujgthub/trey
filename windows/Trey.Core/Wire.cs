using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Trey.Core;

/// <summary>Length prefixed json frames (section 4).</summary>
internal static class Wire
{
    public const int MaxFrame = 4 << 20;
    // The usual encoder writes six bytes for every '+': a picture as base64 would not fit a frame.
    static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Encode(JsonObject message)
    {
        var json = message.ToJsonString(Plain);
        var frame = new byte[4 + Encoding.UTF8.GetByteCount(json)];
        if (frame.Length - 4 > MaxFrame) throw new InvalidDataException("frame too large");
        BinaryPrimitives.WriteInt32BigEndian(frame, frame.Length - 4);
        Encoding.UTF8.GetBytes(json, frame.AsSpan(4));
        return frame;
    }

    public static Task WriteAsync(Stream stream, JsonObject message, CancellationToken cancel) => WriteAsync(stream, Encode(message), cancel);

    public static async Task WriteAsync(Stream stream, byte[] frame, CancellationToken cancel)
    {
        await stream.WriteAsync(frame, cancel);
        await stream.FlushAsync(cancel);
    }

    /// <param name="arrived">Called for every part: a big frame on a slow way takes its time.</param>
    public static async Task<JsonObject> ReadAsync(Stream stream, CancellationToken cancel, Action? arrived = null)
    {
        var head = new byte[4];
        await stream.ReadExactlyAsync(head, cancel);
        var length = BinaryPrimitives.ReadUInt32BigEndian(head);
        if (length > MaxFrame) throw new InvalidDataException("frame too large");
        var body = new byte[length];
        for (var at = 0; at < body.Length;)
        {
            var read = await stream.ReadAsync(body.AsMemory(at), cancel);
            if (read == 0) throw new EndOfStreamException();
            at += read;
            arrived?.Invoke();
        }
        try { return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException("not an object"); }
        catch (JsonException e) { throw new InvalidDataException("not json", e); }
    }

    public static string Str(this JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : "";
    public static long Num(this JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out long n) ? n : 0;
    public static bool Bool(this JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out bool b) && b;

    /// <summary>What another device calls itself. Anybody on the network can send one.</summary>
    public static string Name(this JsonObject o) => o.Text("name", 64);

    /// <summary>A word from outside that will be shown: short, without control characters.</summary>
    public static string Text(this JsonObject o, string key, int most) => new string([.. o.Str(key).Where(c => !char.IsControl(c)).Take(most)]).Trim();

    public static byte[] Base64(this JsonObject o, string key)
    {
        try { return Convert.FromBase64String(o.Str(key)); }
        catch (FormatException) { return []; }
    }

    /// <summary>For a task that may be left behind: its failure must not surface as unobserved.</summary>
    public static Task Observe(this Task task) => task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);

    public static bool IsId(string id) => id.Length is >= 1 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
