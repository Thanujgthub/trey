using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Trey.Core;

// The real engine without the bar: commands on stdin, one JSON event per line on stdout.
// FakeLaptop --data DIR --out DIR [--name TEXT] [--only IP:PORT] [--yes] [--apk FILE] [--emulators]
// What it prints includes copied texts and codes: it is a test tool.
string? After(string flag) => Array.IndexOf(args, flag) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
var data = After("--data") ?? throw new ArgumentException("--data DIR is missing");
var received = Path.GetFullPath(After("--out") ?? Path.Combine(data, "received"));
var sayYes = args.Contains("--yes");
Console.OutputEncoding = Console.InputEncoding = new UTF8Encoding(false);

await using var trey = new TreyEngine(new TreyOptions(data, After("--name") ?? "FAKE-LAPTOP", "1.5.1", received)
{
    OnlyEndpoints = After("--only") is { } only ? [IPEndPoint.Parse(only)] : null,
    PhoneApk = After("--apk"),
    Emulators = args.Contains("--emulators"),
});
var clock = Stopwatch.StartNew();
var percent = new Dictionary<string, long>();
var gate = new Lock();

void Say(string what, object fields)
{
    var json = JsonSerializer.SerializeToNode(fields)!.AsObject();
    json.Insert(0, "event", what);
    json.Insert(1, "ms", clock.ElapsedMilliseconds);
    lock (gate) Console.WriteLine(json.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
}

static string Hash(string path)
{
    using var file = File.OpenRead(path);
    return Convert.ToHexStringLower(SHA256.HashData(file));
}

void Item(BarItem i)
{
    if (i.State == ItemState.Moving)
    {
        var tenth = i.Size == 0 ? 10 : i.Done * 10 / i.Size;
        if (percent.TryGetValue(i.Id, out var last) && last == tenth) return;
        percent[i.Id] = tenth;
    }
    Say("item", new
    {
        i.Id, Direction = i.Direction.ToString(), Kind = i.Kind.ToString(), State = i.State.ToString(), i.Name, i.Size, i.Done, i.BytesPerSecond, i.Why, i.Path, i.Text,
        Thumb = i.Thumb?.Length ?? 0, i.Batch, i.Pinned,
        Sha256 = i is { State: ItemState.Done, Direction: Direction.FromPhone, Path: { } p } && File.Exists(p) ? Hash(p) : null,
    });
}

object PhoneNow() => new { State = trey.Phone.State.ToString(), trey.Phone.Name, trey.Phone.Battery, trey.Phone.Charging, Lane = trey.Phone.Lane.ToString(), trey.Phone.HasShots, trey.Phone.Trouble, trey.Phone.App, Lacks = trey.Phone.Lacks.ToString(), trey.Phone.Rings, trey.Phone.Features, trey.Phone.QuietForMs, Calling = trey.Phone.Call is not null };

trey.PhoneChanged += () => Say("phone", PhoneNow());
trey.LinkArrived += url => Say("link", new { url });
trey.PhoneCommandArrived += command => Say("command", new { command });
trey.ItemChanged += Item;
trey.ItemRemoved += id => Say("removed", new { id });
trey.ClipboardArrived += (text, secret) => Say("clipboard", new { text, secret });
trey.ShotsChanged += () => Say("shots", new { count = trey.Shots.Count, newest = trey.Shots.Count > 0 ? trey.Shots[0].Name : null });
trey.FoundChanged += () => Say("found", new { phones = trey.Found.Select(f => $"{f.Name} {f.Address}:{f.Port}") });
trey.PairingChanged += () =>
{
    var p = trey.Pairing;
    Say("pairing", new { Step = p.Step.ToString(), p.PhoneName, p.Code, p.SaidYes, p.Why });
    if (sayYes && p is { Step: PairStep.Compare, SaidYes: false }) trey.AnswerPairing(true);
};
var runSetup = false;
void RunSetup()
{
    lock (gate)
    {
        if (!runSetup || trey.Setup.State.Step is not (SetupStep.Ready or SetupStep.Done or SetupStep.Failed)) return;
        runSetup = false;
    }
    trey.Setup.Run();
}
trey.PictureArrived += p => Say("picture", new { path = p.Path, bytes = new FileInfo(p.Path).Length, screenshot = p.Screenshot, capture = p.Capture, pdf = p.IsPdf });
trey.CodeArrived += c => Say("code", new { code = c.Code, from = c.From, app = c.App });
trey.Setup.Changed += () =>
{
    var s = trey.Setup.State;
    Say("setup", new { step = s.Step.ToString(), name = s.PhoneName, parts = s.Items.Select(i => new { part = i.Part.ToString(), state = i.State.ToString(), why = i.Why }) });
    RunSetup();
};
trey.Start();
Say("started", new { data, received, phone = PhoneNow() });

Shot? Pick(string which) => int.TryParse(which, out var n) ? trey.Shots.ElementAtOrDefault(n) : trey.Shots.FirstOrDefault(s => s.Id == which);

async Task Get(string which, bool keep)
{
    if (Pick(which) is not { } shot) { Say("error", new { what = "no such shot" }); return; }
    var watch = Stopwatch.StartNew();
    try
    {
        var path = keep ? await trey.KeepAsync(shot) : await trey.FetchAsync(shot);
        Say(keep ? "kept" : "fetched", new { shot.Id, path, took = watch.ElapsedMilliseconds, size = new FileInfo(path).Length, sha256 = Hash(path) });
    }
    catch (Exception e) { Say("error", new { what = e.GetType().Name, e.Message }); }
}

while (await Console.In.ReadLineAsync() is { } line)
{
    var cut = line.Trim().Split(' ', 2);
    var rest = cut.Length > 1 ? cut[1] : "";
    switch (cut[0])
    {
        case "find": trey.StartFinding(); break;
        case "pair" when rest.Length > 0: trey.PairAddress(rest); break;
        case "pair":
            trey.StartFinding();
            for (var n = 0; n < 40 && trey.Found.Count == 0; n++) await Task.Delay(250);
            if (trey.Found.Count > 0) trey.Pair(trey.Found[0]); else Say("error", new { what = "no phone found" });
            trey.StopFinding();
            break;
        case "yes": trey.AnswerPairing(true); break;
        case "no": trey.AnswerPairing(false); break;
        case "send": trey.SendFiles(rest.Split('|', StringSplitOptions.TrimEntries)); break;
        case "text": trey.SendText(rest); break;
        case "note": trey.SendNote(rest); break;
        case "open": trey.OpenLinkOnPhone(rest); break;
        case "quiet" when long.TryParse(rest, out var duration): trey.SetPhoneQuiet(duration); break;
        case "capture": trey.RequestPhoneCapture(rest == "scan"); break;
        case "pin": trey.Pin(rest, true); break;
        case "unpin": trey.Pin(rest, false); break;
        case "control": trey.Update(trey.Settings with { AllowPhoneControl = rest == "on" }); break;
        case "copy": trey.MirrorClipboard(rest); break;
        case "secret": trey.SendSecret(rest); break;
        case "shots": foreach (var s in trey.Shots) Say("shot", new { s.Id, s.Name, s.Mime, s.Size, taken = s.Taken, s.Width, s.Height, video = s.Length.TotalMilliseconds, thumb = s.Thumb.Length }); break;
        case "more": trey.LoadMoreShots(); break;
        case "fetch": _ = Get(rest, false); break;
        case "keep": _ = Get(rest, true); break;
        case "items": foreach (var i in trey.Items) Item(i); break;
        case "cancel": trey.Cancel(rest); break;
        case "retry": trey.Retry(rest); break;
        case "remove": trey.Remove(rest); break;
        case "phone": Say("phone", PhoneNow()); break;
        case "photos": trey.Update(trey.Settings with { ShowShots = rest != "off" }); break;
        case "nudge": trey.Nudge(); break;
        case "forget": trey.Forget(); break;
        case "picture" when File.Exists(rest): trey.MirrorPicture(File.ReadAllBytes(rest)); break;
        case "codes": trey.Update(trey.Settings with { ShowCodes = rest != "off" }); break;
        case "take": trey.Update(trey.Settings with { TakeClipboard = rest != "off" }); break;
        case "screens": trey.Update(trey.Settings with { TakeScreenshots = rest != "off" }); break;
        case "locked": trey.Locked(rest != "off"); break;
        case "ring": trey.Ring(rest != "off"); break;
        case "setup":
            runSetup = true;
            trey.Setup.Watch(true);
            RunSetup();
            break;
        case "wait": await Task.Delay(int.Parse(rest)); break;
        case "quit": return;
        case "": break;
        default: Say("error", new { what = "unknown command" }); break;
    }
}
