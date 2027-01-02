using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Trey.Core;

public sealed partial class TreyEngine
{
    const int NoteMax = 16 << 10;
    static readonly string[] Features = ["clipboard-pull", "link-open", "text-inbox", "capture-clipboard", "phone-quiet", "call-state", "media-lock", "transfer-sha256"];
    readonly Dictionary<string, long> _opened = [];
    readonly byte[] _clipSalt = RandomNumberGenerator.GetBytes(32);
    byte[]? _mirrored, _received, _private;
    const int SeenMax = 16;
    readonly List<byte[]> _seen = []; // what this laptop and the phone exchanged, oldest first
    long _receivedVersion;
    int _mirrorRevision;
    long _quietUntil;
    readonly Timer _quietTimer;
    LaptopState? _reported;

    public IReadOnlyList<ClipItem> RecentClips { get; private set; } = [];
    public event Action? ClipsChanged;
    public event Action<string>? LinkArrived;
    Action<PhoneLink>? _linkArrived;
    event Action<PhoneLink>? ITrey.LinkArrived { add => _linkArrived += value; remove => _linkArrived -= value; }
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
        try { return ClipHash(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    byte[] ClipHash(byte[] bytes) => HMACSHA256.HashData(_clipSalt, bytes);

    /// <summary>True when it was known already. It counts as the newest either way.</summary>
    bool Seen(byte[] hash)
    {
        lock (_gate)
        {
            var known = _seen.RemoveAll(h => h.AsSpan().SequenceEqual(hash)) > 0;
            if (_seen.Count == SeenMax) _seen.RemoveAt(0);
            _seen.Add(hash);
            return known;
        }
    }

    /// <summary>A pulled clip is on this laptop's clipboard. Not before: one that was dropped on the way may be pulled again.</summary>
    internal void Pulled(PulledClip clip)
    {
        if (clip.Text is { } text) Seen(ClipHash(text));
        else if (clip.Image is { } image) Seen(ClipHash(image));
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

    internal void ProtectClip(string text)
    {
        lock (_gate) RememberSecret(text, ClipHash(text));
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
    void QueueCopy(CancellationToken session, Func<JsonObject?> prepare, bool deliberate = false, bool checkMirror = true)
    {
        var revision = _mirrorRevision;
        var mirror = Settings.MirrorClipboard;
        InOrder(() =>
        {
            lock (_gate)
            {
                if (_disposed || revision != _mirrorRevision || !Link.Connected || Link.Lifetime != session ||
                    (checkMirror && Settings.MirrorClipboard != mirror) ||
                    (!deliberate && ((checkMirror && !Settings.MirrorClipboard) || ClipboardAllowed?.Invoke() == false))) return Task.CompletedTask;
                return prepare() is { } frame ? Link.SendAsync(frame, session) : Task.CompletedTask;
            }
        });
    }

    public void MirrorClipboard(string text) => SendClipboard(text, relay: false);
    internal void RelayClipboard(string text) => SendClipboard(text, relay: true);

    void SendClipboard(string text, bool relay)
    {
        if (string.IsNullOrEmpty(text) || Encoding.UTF8.GetByteCount(text) > ClipboardMax) return;
        lock (_gate)
        {
            if ((!relay && !Settings.MirrorClipboard) || !Link.Connected) return;
            var session = Link.Lifetime;
            var hash = ClipHash(text);
            if (hash.AsSpan().SequenceEqual(_mirrored) || hash.AsSpan().SequenceEqual(_received) || hash.AsSpan().SequenceEqual(_private)) return;
            _mirrored = hash;
            Seen(hash);
            var recvVer = _receivedVersion;
            RecordClip(text, Direction.ToPhone);
            Link.Poke();
            Interlocked.Increment(ref _copies);
            QueueCopy(session, () =>
            {
                if (_receivedVersion == recvVer) _received = null;
                return TextMessage(NewId("c"), text, "copy");
            }, checkMirror: !relay);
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
            var hash = ClipHash(text);
            Seen(hash);
            RememberSecret(text, hash);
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

    /// <summary>Before another phone is paired here: nothing of the last one stays on the bar. What waits for any phone does.</summary>
    internal void Vacate()
    {
        lock (_gate)
        {
            if (Peer is not null) return;
            ItemList.Vacate();
            ClearClips();
            _seen.Clear();
            _private = null;
        }
        Pairer.Reset();
    }

    string? pullId;
    TaskCompletionSource<PulledClip?>? pendingPull;

    internal async Task<PulledClip?> PullAsync()
    {
        var completion = new TaskCompletionSource<PulledClip?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken session;
        string id;
        lock (_gate)
        {
            session = Link.Lifetime;
            if (pendingPull != null || _disposed || !Link.Connected || !Phone.Supports("clipboard-pull")) return null;
            id = NewId("pull");
            pullId = id;
            pendingPull = completion;
        }
        try
        {
            // Send directly so clipboard.get never queues behind large queued clipboard images/texts.
            _ = Link.SendAsync(new JsonObject { ["t"] = "clipboard.get", ["id"] = id }, session).ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully || !t.Result) completion.TrySetResult(null);
            }, TaskScheduler.Default);
            var clip = await completion.Task.WaitAsync(Options.PullTimeout, session);
            return session == Link.Lifetime && !session.IsCancellationRequested ? clip : null;
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException) { return null; }
        finally { lock (_gate) { pullId = null; pendingPull = null; } }
    }

    void PullResult(JsonObject message, string id)
    {
        TaskCompletionSource<PulledClip?>? target;
        lock (_gate)
        {
            if (pendingPull == null || pullId != id) return;
            target = pendingPull;
        }
        var text = message.Str("text");
        var secret = message.Bool("secret");
        PulledClip? clip = null;
        if (text.Length > 0 && !text.Contains('\0') && Encoding.UTF8.GetByteCount(text) <= ClipboardMax)
            clip = new(text, secret, null);
        else if (!secret && message.Base64("data") is { Length: > 0 and <= PictureMax } image && IsPngOrJpeg(image))
            clip = new(null, false, image);
        if (clip is not null)
        {
            var hash = clip.Text is { } words ? ClipHash(words) : ClipHash(clip.Image!);
            lock (_gate)
            {
                // The phone holds something else by now, so what it got last may be sent once more.
                if (!hash.AsSpan().SequenceEqual(_mirrored) && !hash.AsSpan().SequenceEqual(_received)) _mirrored = _received = null;
                // It came from here or was here already: whatever this laptop holds now is newer.
                // shortcut: an old clip copied on the phone again is not pulled, until the protocol says when it was copied.
                if (_seen.Exists(h => h.AsSpan().SequenceEqual(hash)))
                {
                    Seen(hash);
                    clip = null;
                }
            }
        }
        target.TrySetResult(clip);
    }

    static bool IsPngOrJpeg(byte[] bytes) =>
        bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A
        || bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;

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
            Events.Post(() =>
            {
                if (lifetime.IsCancellationRequested) return;
                LinkArrived?.Invoke(url);
                _linkArrived?.Invoke(new PhoneLink(url));
            });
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
