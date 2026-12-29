using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Trey.Core;

public sealed partial class TreyEngine
{
    const int NoteMax = 16 << 10;
    static readonly string[] Features = ["link-open", "text-inbox", "capture-clipboard", "phone-quiet", "call-state", "media-lock", "transfer-sha256"];
    readonly Dictionary<string, long> _opened = [];
    readonly byte[] _clipSalt = RandomNumberGenerator.GetBytes(32);
    byte[]? _mirrored, _received, _private;
    long _receivedVersion;
    int _mirrorRevision;
    long _quietUntil;
    readonly Timer _quietTimer;
    LaptopState? _reported;

    public IReadOnlyList<ClipItem> RecentClips { get; private set; } = [];
    public event Action? ClipsChanged;
    public event Action<string>? LinkArrived;
    public event Action<string>? PhoneCommandArrived;

    static IReadOnlySet<string> ReadFeatures(JsonObject m) =>
        (m["features"] as JsonArray ?? []).OfType<JsonValue>()
            .Select(v => v.TryGetValue(out string? s) ? s : null).OfType<string>()
            .ToFrozenSet(StringComparer.Ordinal);

    void QuietElapsed()
    {
        lock (_gate)
        {
            if (_disposed || _quietUntil == 0) return;
            var left = Math.Max(0, _quietUntil - Environment.TickCount64);
            if (left != 0) { _quietTimer.Change(left, Timeout.Infinite); return; }
            _quietUntil = 0;
            SetPhone(p => p with { QuietForMs = 0 });
        }
    }

    public void Pin(string itemOrThingId, bool pinned) => ItemList.Pin(itemOrThingId, pinned);

    byte[] ClipHash(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        try { return HMACSHA256.HashData(_clipSalt, bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void RecordLocalClip(string text)
    {
        if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > ClipboardMax) return;
        lock (_gate)
        {
            var hash = ClipHash(text);
            if (hash.AsSpan().SequenceEqual(_private) || hash.AsSpan().SequenceEqual(_received)) return;
            RecordClip(text, Direction.ToPhone);
        }
    }

    void RecordClip(string text, Direction from)
    {
        if (_disposed || _locked || string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > ClipboardMax) return;
        if (RecentClips.FirstOrDefault() is { } first && first.Text == text && first.From == from) return;
        var clip = new ClipItem(NewId("clip"), text, TextKind(text.Trim()) == ItemKind.Link, from, DateTimeOffset.Now);
        RecentClips = [clip, .. RecentClips.Where(c => c.Text != text).Take(4)];
        Events.Post(() => ClipsChanged?.Invoke());
    }

    void RememberSecret(string text, byte[] hash)
    {
        _private = hash;
        if (!RecentClips.Any(c => c.Text == text)) return;
        RecentClips = [.. RecentClips.Where(c => c.Text != text)];
        Events.Post(() => ClipsChanged?.Invoke());
    }

    void ClearClips()
    {
        _mirrorRevision++;
        _mirrored = _received = null;
        if (RecentClips.Count == 0) return;
        RecentClips = [];
        Events.Post(() => ClipsChanged?.Invoke());
    }

    // The lifetime identifies the specific session, including reconnects to the same phone.
    void QueueCopy(CancellationToken session, Func<JsonObject?> prepare, bool deliberate = false)
    {
        var revision = _mirrorRevision;
        var mirror = Settings.MirrorClipboard;
        InOrder(() =>
        {
            lock (_gate)
            {
                if (_disposed || revision != _mirrorRevision || !Link.Connected || Link.Lifetime != session ||
                    Settings.MirrorClipboard != mirror || !deliberate && !Settings.MirrorClipboard) return Task.CompletedTask;
                return prepare() is { } frame ? Link.SendAsync(frame, session) : Task.CompletedTask;
            }
        });
    }

    public void MirrorClipboard(string text)
    {
        if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > ClipboardMax) return;
        lock (_gate)
        {
            if (!Settings.MirrorClipboard || !Link.Connected) return;
            var session = Link.Lifetime;
            var hash = ClipHash(text);
            if (hash.AsSpan().SequenceEqual(_mirrored) || hash.AsSpan().SequenceEqual(_received) || hash.AsSpan().SequenceEqual(_private)) return;
            _mirrored = hash;
            var recvVer = _receivedVersion;
            RecordClip(text, Direction.ToPhone);
            Link.Poke();
            Interlocked.Increment(ref _copies);
            QueueCopy(session, () =>
            {
                if (_receivedVersion == recvVer) _received = null;
                return TextMessage(NewId("c"), text, "copy");
            });
        }
    }

    public bool SendSecret(string text)
    {
        if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > ClipboardMax) return false;
        lock (_gate)
        {
            if (!Link.Connected) return false;
            var session = Link.Lifetime;
            _mirrored = null;
            _received = null;
            _receivedVersion++;
            RememberSecret(text, ClipHash(text));
            Link.Poke();
            Interlocked.Increment(ref _copies);
            QueueCopy(session, () =>
            {
                var message = TextMessage(NewId("c"), text, "copy");
                message["secret"] = true;
                return message;
            }, deliberate: true);
            return true;
        }
    }

    bool SendFeature(string feature, JsonObject frame)
    {
        lock (_gate)
        {
            if (_disposed || !Link.Connected || !Phone.Supports(feature)) return false;
            var session = Link.Lifetime;
            InOrder(() => Phone.Supports(feature) ? Link.SendAsync(frame, session) : Task.CompletedTask);
            return true;
        }
    }

    static bool ValidUrl(string url)
    {
        if (string.IsNullOrEmpty(url) || Encoding.UTF8.GetByteCount(url) > 4096 ||
            url.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\') ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0) return false;
        // Uri.UserInfo is empty for an empty credential before '@' too.
        var authority = url.AsSpan(uri.Scheme.Length + 3);
        var end = authority.IndexOfAny('/', '?', '#');
        return !(end < 0 ? authority : authority[..end]).Contains('@');
    }

    public bool OpenLinkOnPhone(string url) => ValidUrl(url) &&
        SendFeature("link-open", new JsonObject { ["t"] = "link.open", ["id"] = NewId("link"), ["url"] = url });

    void OnOpenLink(string id, string url)
    {
        if (!ValidUrl(url)) { Reply("failed", id, "bad"); return; }
        var now = Environment.TickCount64;
        foreach (var key in _opened.Where(p => now - p.Value >= 300_000).Select(p => p.Key).ToArray()) _opened.Remove(key);
        if (_opened.TryAdd(id, now))
        {
            var lifetime = Link.Lifetime;
            Events.Post(() => { if (!lifetime.IsCancellationRequested) LinkArrived?.Invoke(url); });
        }
        Reply("got", id);
    }

    public void SetPhoneQuiet(long durationMs)
    {
        if (durationMs is 0 or 900_000 or 3_600_000)
            SendFeature("phone-quiet", new JsonObject { ["t"] = "quiet.set", ["id"] = NewId("quiet"), ["ms"] = durationMs });
    }

    public bool RequestPhoneCapture(bool scan) => SendFeature("capture-clipboard",
        new JsonObject { ["t"] = "capture.ask", ["id"] = NewId("capture"), ["scan"] = scan });

    internal void CaptureReady(Entry entry, string path)
    {
        if (entry.CaptureAt is not { } at) return;
        entry.CaptureAt = null;
        Events.Post(() =>
        {
            if (!_locked && !entry.CaptureLink.IsCancellationRequested && Environment.TickCount64 - at <= 120_000)
                PictureArrived?.Invoke(new PhonePicture(path, entry.Item.Thumb ?? [], false, at, Capture: true, IsPdf: entry.Mime == "application/pdf"));
        });
    }

    sealed record LaptopState(int? Battery, bool Charging, bool Media, bool Playing, string Title, bool Muted, bool CanControl);

    public void ReportLaptopState(int? battery, bool charging, bool mediaActive, bool playing, string? mediaTitle, bool muted)
    {
        lock (_gate)
        {
            var state = new LaptopState(battery, charging, mediaActive, playing, mediaTitle ?? "", muted, Settings.AllowPhoneControl);
            if (_reported == state) return;
            var frame = new JsonObject
            {
                ["t"] = "laptop.status", ["charging"] = charging, ["media"] = mediaActive, ["playing"] = playing,
                ["title"] = state.Title, ["muted"] = muted, ["canControl"] = state.CanControl,
            };
            if (battery is { } value) frame["battery"] = Math.Clamp(value, 0, 100);
            if (SendFeature("media-lock", frame)) _reported = state;
        }
    }

    void OnCommand(string command)
    {
        if (!Settings.AllowPhoneControl || command is not ("play-pause" or "next" or "mute" or "lock" or "sleep")) return;
        var lifetime = Link.Lifetime;
        Events.Post(() =>
        {
            if (Settings.AllowPhoneControl && !lifetime.IsCancellationRequested) PhoneCommandArrived?.Invoke(command);
        });
    }
}
