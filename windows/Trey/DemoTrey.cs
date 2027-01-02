using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Trey.Shell;
using Trey.Views;

namespace Trey;

/// <summary>Sample data and scenes for looking at the bar without a phone.</summary>
sealed class DemoTrey : ITrey, IPhoneSetup
{
    static readonly string Photos = Environment.GetEnvironmentVariable("TREY_DEMO_PHOTOS") ?? Path.Combine(AppContext.BaseDirectory, "photos");
    readonly string scene;
    readonly string[] files;
    readonly List<byte[]> thumbs = [];
    readonly List<BarItem> items = [];
    readonly List<Shot> shots = [];
    readonly List<ClipItem> clips = [];
    DispatcherTimer? ticking;

    public DemoTrey(string scene)
    {
        this.scene = scene;
        files = Directory.Exists(Photos) ? Directory.GetFiles(Photos, "*.jpg") : [];
        foreach (var file in files) thumbs.Add(Small(file));
        bool unpaired = scene is "find" or "found" or "compare";
        bool away = scene is "away" or "waiting" or "dropaway" or "forgot" or "again", shotless = scene is "empty" or "nophotos" or "nophotoaccess";
        Phone = unpaired ? new PhoneInfo(LinkState.Unpaired, null, null, false, Lane.None, false)
            : away ? new PhoneInfo(LinkState.Searching, "realme GT 6T", null, false, Lane.None, false) { Trouble = scene == "forgot" ? "unpaired" : null }
            : new PhoneInfo(LinkState.Connected, scene.StartsWith("long", StringComparison.Ordinal) ? "Demo Phone with an extraordinarily long name" : "realme GT 6T", 82, false, Lane.Wifi, scene != "nophotoaccess")
            {
                App = App.Version, Lacks = scene == "lacks" ? Lacks.Bar | Lacks.Copy | Lacks.Codes : Lacks.Nothing, Rings = scene == "ring",
                Features = new HashSet<string>(["link-open", "text-inbox", "capture-clipboard", "phone-quiet", "call-state", "media-lock", "transfer-sha256"], StringComparer.Ordinal),
                Charging = scene == "charging", QuietForMs = scene == "quiet" ? 900_000 : 0,
            };
        if (scene == "low") Phone = Phone with { Battery = 12 };
        clips.Add(new ClipItem("2", "Room 214, block C", false, Direction.FromPhone, DateTimeOffset.Now.AddMinutes(-4)));
        clips.Add(new ClipItem("3", "Can you send me the poster before the meeting starts?\nThanks", false, Direction.ToPhone, DateTimeOffset.Now.AddMinutes(-31)));
        // The button for a link shows only when it was copied last.
        clips.Insert(scene == "link" ? 0 : 1, new ClipItem("1", "https://example.com/design", true, Direction.ToPhone, DateTimeOffset.Now.AddMinutes(scene == "link" ? 0 : -12)));
        if (scene is "found" or "again") Found = [new FoundPhone("1", "realme GT 6T", "192.168.1.23", 28740)];
        if (scene == "compare") Pairing = new PairingState(PairStep.Compare, "realme GT 6T", "482913");

        if (!shotless && !unpaired && thumbs.Count > 0)
            for (int i = 0; i < 240; i++)
                shots.Add(new Shot($"m-{i}", $"IMG_{i:0000}.jpg", i % 40 == 2 ? "video/mp4" : "image/jpeg", 3_400_000, DateTimeOffset.Now.AddMinutes(-i), 4000, 2500,
                    i % 40 == 2 ? TimeSpan.FromSeconds(14) : TimeSpan.Zero, thumbs[i % thumbs.Count]));

        if (scene == "away")
        {
            items.Add(Item("Resume final.pdf", ItemKind.File, Direction.ToPhone, 0, ItemState.Waiting));
            items.Add(Item("poster-v3.png", ItemKind.Photo, Direction.ToPhone, 1, ItemState.Waiting, thumb: 9));
        }
        else if (scene.StartsWith("long", StringComparison.Ordinal))
        {
            items.Add(Item("Final final really final report of the whole year, version 27 (1).pdf", ItemKind.File, Direction.FromPhone, 0));
            items.Add(Item("🎉 party 🎂 plan.txt", ItemKind.Text, Direction.FromPhone, 2000, text: "party"));
            items.Add(Item("हिन्दी दस्तावेज़.docx", ItemKind.File, Direction.ToPhone, 70));
            items.Add(Item("తెలుగు ఫోటోలు.zip", ItemKind.File, Direction.FromPhone, 4));
            items.Add(Item("holiday footage.mov", ItemKind.Video, Direction.ToPhone, 1, ItemState.Moving, size: 4L << 30, done: 1L << 30, speed: 41L << 20));
            items.Add(Item("big-backup.iso", ItemKind.File, Direction.FromPhone, 9000, ItemState.Failed, size: 4L << 30, why: "full"));
        }
        else if (scene is not ("empty" or "moving" or "arrived" or "sent" or "failed" or "batch" or "batchfailed" or "waiting") && !unpaired)
        {
            items.Add(Item("IMG_20261228_0114.jpg", ItemKind.Photo, Direction.FromPhone, 0, thumb: 7));
            items.Add(Item("Resume final.pdf", ItemKind.File, Direction.ToPhone, 2));
            items.Add(Item("example.com/design", ItemKind.Link, Direction.FromPhone, 5, text: "https://example.com/design"));
            items.Add(Item("Room 214, block C", ItemKind.Text, Direction.ToPhone, 60, text: "Room 214, block C"));
            if (scene == "pinned") items[^1] = items[^1] with { Pinned = true };
            if (scene == "eta") items.Insert(0, Item("clip.mp4", ItemKind.Video, Direction.ToPhone, 0, ItemState.Moving, 3, 5400L << 20, 2290L << 20, 18L << 20));
        }
    }

    static byte[] Small(string file)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri(file);
        image.DecodePixelWidth = 320;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        var jpeg = new JpegBitmapEncoder { QualityLevel = 85 };
        jpeg.Frames.Add(BitmapFrame.Create(image));
        using var bytes = new MemoryStream();
        jpeg.Save(bytes);
        return bytes.ToArray();
    }

    BarItem Item(string name, ItemKind kind, Direction direction, int minutes, ItemState state = ItemState.Done, int thumb = -1,
        long size = 2_400_000, long done = 0, long speed = 0, string? why = null, string? text = null) => new()
    {
        Id = Guid.NewGuid().ToString("N"), Name = name, Kind = kind, Direction = direction, State = state, Size = size, Done = done, BytesPerSecond = speed,
        Why = why, Text = text, At = DateTimeOffset.Now.AddMinutes(-minutes).AddSeconds(-5),
        Path = state == ItemState.Done && text is null && files.Length > 0 ? files[0] : null,
        Thumb = thumb >= 0 && thumbs.Count > 0 ? thumbs[thumb % thumbs.Count] : null,
    };

    void Put(BarItem item)
    {
        int i = items.FindIndex(x => x.Id == item.Id);
        if (i < 0) items.Insert(0, item); else items[i] = item;
        ItemChanged?.Invoke(item);
    }

    /// <summary>Takes the bar from rest into the scene.</summary>
    public void Play(Island island)
    {
        switch (scene)
        {
            case "tucked": island.SetFront(Front.Maximized); break;
            case "open" or "away" or "empty" or "nophotos" or "nophotoaccess" or "long" or "find" or "found" or "forgot" or "again" or "link" or "pinned" or "eta": island.SetOpen(true); break;
            case "settings" or "lacks" or "longsettings": island.ShowSettings(true); break;
            case "clips" or "note":
                island.SetOpen(true);
                Pictures.Wait(0.2);
                First<OpenView>(island)?.ShowRow(scene == "note" ? OpenView.Row.Note : OpenView.Row.Clips);
                break;
            case "ring" or "charging" or "low" or "quiet": break;
            case "codecopied":
                Code("482913", "Demo Bank", "Messages");
                Pictures.Wait(0.1);
                island.CopyCode();
                break;
            case "screenshotasks":
                Os.OwnerCopied = Environment.TickCount64;
                Picture(true);
                break;
            case "pictureasks":
                // Copied here while the picture was on its way.
                Os.OwnerCopied = Environment.TickCount64 + 1000;
                Picture(false);
                break;
            case "drop" or "dropaway": island.ShowDrop(new DropPeek(true, 3, 24L << 20, false)); break;
            case "fetching":
                island.SetOpen(true);
                Pictures.Wait(0.2);
                First<PhotoTile>(island)?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                break;
            default: Cross(); break;
        }
    }

    public void Play(WindowView view)
    {
        switch (scene)
        {
            case "settings" or "longsettings": view.ShowSettings(true); break;
            case var _ when scene.StartsWith("setup", StringComparison.Ordinal):
                view.ShowSetup(true);
                // Long enough for the hint under the first part.
                if (scene == "setup-slow") Pictures.Wait(4.2);
                break;
            case "drop" or "dropaway": view.ShowDrop(new DropPeek(true, 3, 24L << 20, false)); break;
            default: Cross(); break;
        }
    }

    /// <summary>The scenes in which something crosses.</summary>
    void Cross()
    {
        const string photo = "IMG_20261228_0114.jpg";
        const long size = 29L << 20;
        switch (scene)
        {
            case "waiting": Put(Item("Resume final.pdf", ItemKind.File, Direction.ToPhone, 0, ItemState.Waiting)); break;
            case "private": ClipboardArrived?.Invoke("482913", true); break;
            case "code": Code("482913", "Demo Bank", "Messages"); break;
            case "code4": Code("0042", "City Eats", "Messages"); break;
            case "code5": Code("48291", "Uber", "Messages"); break;
            case "code8": Code("12345678", "Demo Bank", "Messages by Google"); break;
            case "longcode": Code("48291375", "Demo Bank with an extraordinarily long name", "Messages"); break;
            case "copiedpicture": Picture(false); break;
            case "linkcame": LinkArrived?.Invoke(new PhoneLink("https://www.example.com/design")); break;
            case "photo": Picture(false, true); break;
            case "scan": PictureArrived?.Invoke(new PhonePicture("Scan.pdf", [], false, Environment.TickCount64, Capture: true, IsPdf: true)); break;
            case "call":
                Phone = Phone with { Call = new PhoneCall("Asha Rao", "Phone", DateTimeOffset.Now) };
                PhoneChanged?.Invoke();
                break;
            case "goeslow":
                Phone = Phone with { Battery = 16 };
                PhoneChanged?.Invoke();
                Phone = Phone with { Battery = 15 };
                PhoneChanged?.Invoke();
                break;
            case "screenshot": Picture(true); break;
            case "moving": Put(Item(photo, ItemKind.Photo, Direction.FromPhone, 0, ItemState.Moving, 7, size, size * 62 / 100, 18L << 20)); break;
            case "arrived": Put(Item(photo, ItemKind.Photo, Direction.FromPhone, 0, thumb: 7)); break;
            case "sent": Put(Item("Resume final.pdf", ItemKind.File, Direction.ToPhone, 0)); break;
            case "failed": Put(Item(photo, ItemKind.Photo, Direction.ToPhone, 0, ItemState.Failed, 7, why: "full")); break;
            case "batch":
                var batch = Enumerable.Range(0, 12).Select(i => Item($"IMG_{i:0000}.jpg", ItemKind.Photo, Direction.FromPhone, 0, ItemState.Moving, i, size,
                    i < 3 ? size : i == 3 ? size / 2 : 0, i == 3 ? 18L << 20 : 0) with { Batch = "b", BatchOf = 24 }).ToList();
                foreach (var item in batch) Put(item);
                foreach (var item in batch.Take(3)) Put(item with { State = ItemState.Done });
                break;
            case "batchfailed":
                foreach (int i in Enumerable.Range(0, 24))
                    Put(Item($"IMG_{i:0000}.jpg", ItemKind.Photo, Direction.ToPhone, 0, i is > 2 and < 6 ? ItemState.Failed : ItemState.Done, i, why: i == 3 ? "gone" : "full") with { Batch = "b", BatchOf = 24 });
                break;
            case "rested":
                Put(Item(photo, ItemKind.Photo, Direction.FromPhone, 0, ItemState.Failed, 7, why: "gone"));
                Pictures.Wait(5.5);
                break;
        }
    }

    void Code(string code, string from, string app) => CodeArrived?.Invoke(new PhoneCode(code, from, app, DateTimeOffset.Now));

    void Picture(bool screenshot, bool capture = false) =>
        PictureArrived?.Invoke(new PhonePicture(files.Length > 0 ? files[0] : "", thumbs.Count > 0 ? thumbs[0] : [], screenshot, Environment.TickCount64, capture));

    // ---- the set-up by cable, one scene per step and failure: "setup", "setup-allow", "setup-signer" ----

    SetupState IPhoneSetup.State
    {
        get
        {
            var how = scene.Length > 6 ? scene[6..] : "";
            SetupState Parts(SetupStep step, Func<int, PartState> state) => new(step, "realme GT 6T",
                [.. Enum.GetValues<SetupPart>().Select((part, i) => new SetupItem(part, state(i), state(i) == PartState.Failed ? how : null))]);
            return how switch
            {
                "" => new(SetupStep.NoPhone, null, []),
                "allow" => new(SetupStep.NotAllowed, null, []),
                "ready" => new(SetupStep.Ready, "realme GT 6T", []),
                "working" => Parts(SetupStep.Working, i => i < 2 ? PartState.Done : i == 2 ? PartState.Working : PartState.Waiting),
                "slow" => Parts(SetupStep.Working, i => i == 0 ? PartState.Working : PartState.Waiting),
                "done" => Parts(SetupStep.Done, _ => PartState.Done),
                "guard" or "restart" => Parts(SetupStep.Failed, i => i == 0 ? PartState.Done : PartState.Failed),
                "gone" => Parts(SetupStep.Failed, i => i < 2 ? PartState.Done : PartState.Failed),
                _ => Parts(SetupStep.Failed, i => i == 0 ? PartState.Failed : PartState.Waiting),
            };
        }
    }

    event Action? IPhoneSetup.Changed { add { } remove { } }
    void IPhoneSetup.Watch(bool on) { }
    void IPhoneSetup.Run() { }

    static T? First<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if ((VisualTreeHelper.GetChild(root, i) is var child && child is T here ? here : First<T>(child)) is { } found) return found;
        return null;
    }

    /// <summary>Moving things move in the real window.</summary>
    public void Animate()
    {
        ticking = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        ticking.Tick += (_, _) =>
        {
            foreach (var i in items.Where(i => i.State == ItemState.Moving && i.BytesPerSecond > 0).ToList())
            {
                long done = Math.Min(i.Size, i.Done + i.BytesPerSecond / 10);
                Put(i with { Done = done, State = done == i.Size ? ItemState.Done : ItemState.Moving, Path = done == i.Size && files.Length > 0 ? files[0] : null });
            }
        };
        ticking.Start();
    }

    public PhoneInfo Phone { get; private set; }
    public event Action? PhoneChanged;
    public IReadOnlyList<BarItem> Items => items;
    public event Action<BarItem>? ItemChanged;
    public event Action<string>? ItemRemoved;
    public IReadOnlyList<Shot> Shots => shots;
    public event Action? ShotsChanged { add { } remove { } }
    public IReadOnlyList<FoundPhone> Found { get; private set; } = [];
    public event Action? FoundChanged { add { } remove { } }
    public PairingState Pairing { get; private set; } = new(PairStep.Idle);
    public event Action? PairingChanged;
    public event Action<string, bool>? ClipboardArrived;
    public event Action<PhonePicture>? PictureArrived;
    public event Action<PhoneCode>? CodeArrived;
    public TreySettings Settings { get; private set; } = new()
    {
        ReceivedFolder = Path.Combine(AppContext.BaseDirectory, "Received"),
    };
    public event Action? SettingsChanged;
    public string TempFolder => Path.GetTempPath();

    public void Start() { }
    public void Nudge() { }
    public void SendFiles(IReadOnlyList<string> paths) { }
    public bool SendText(string text) => true;
    public bool SendSecret(string text) => Phone.State == LinkState.Connected;
    public void MirrorClipboard(string text) { }
    public void MirrorPicture(byte[] image) { }
    public int PictureRoom => 0;
    public void Locked(bool locked) { }
    public void Ring(bool on)
    {
        Phone = Phone with { Rings = on };
        PhoneChanged?.Invoke();
    }
    public IPhoneSetup Setup => this;
    public void Cancel(string itemId) => Remove(itemId);
    public void Retry(string itemId) => Put(items.First(i => i.Id == itemId) with { State = ItemState.Moving, Why = null, Done = 0, BytesPerSecond = 1 << 20 });
    public void Remove(string itemId)
    {
        items.RemoveAll(i => i.Id == itemId);
        ItemRemoved?.Invoke(itemId);
    }
    public IReadOnlyList<ClipItem> RecentClips => [.. clips];
    public event Action? ClipsChanged;
    public void RecordLocalClip(string text)
    {
        clips.RemoveAll(c => c.Text == text);
        clips.Insert(0, new ClipItem(Guid.NewGuid().ToString("N"), text, text.StartsWith("http", StringComparison.Ordinal), Direction.ToPhone, DateTimeOffset.Now));
        ClipsChanged?.Invoke();
    }
    public void SendNote(string text) => Put(Item(text, ItemKind.Text, Direction.ToPhone, 0, text: text));
    public bool OpenLinkOnPhone(string url) => Phone.State == LinkState.Connected;
    public event Action<PhoneLink>? LinkArrived;
    public void Pin(string itemOrThingId, bool pinned)
    {
        foreach (var item in items.Where(i => i.Id == itemOrThingId || i.Thing == itemOrThingId).ToList()) Put(item with { Pinned = pinned });
    }
    public void SetPhoneQuiet(long durationMs)
    {
        Phone = Phone with { QuietForMs = durationMs };
        PhoneChanged?.Invoke();
    }
    public bool RequestPhoneCapture(bool scan) => Phone.State == LinkState.Connected;
    public void ReportLaptopState(int? battery, bool charging, bool mediaActive, bool playing, string? mediaTitle, bool muted) { }
    public event Action<string>? PhoneCommandArrived { add { } remove { } }
    public void LoadMoreShots() { }
    public Task<string> FetchAsync(Shot shot, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (scene != "fetching") return Task.FromResult(files.FirstOrDefault() ?? "");
        progress?.Report(0.42);
        return new TaskCompletionSource<string>().Task;
    }
    public Task<string> KeepAsync(Shot shot, CancellationToken cancel = default, string? batch = null, int batchOf = 1) => FetchAsync(shot, null, cancel);
    public void StartFinding() { }
    public void StopFinding() { }

    public void Pair(FoundPhone phone)
    {
        Pairing = new PairingState(PairStep.Compare, phone.Name, "482913");
        PairingChanged?.Invoke();
    }

    public void PairAddress(string address) => Pair(new FoundPhone("a", address, address, 28740));

    public async void AnswerPairing(bool yes)
    {
        Pairing = yes ? Pairing with { SaidYes = true } : new PairingState(PairStep.Failed, Why: "no");
        PairingChanged?.Invoke();
        if (!yes) return;
        await Task.Delay(1000);
        Pairing = new PairingState(PairStep.Done);
        Phone = new PhoneInfo(LinkState.Connected, "realme GT 6T", 82, false, Lane.Wifi, true);
        PhoneChanged?.Invoke();
        PairingChanged?.Invoke();
    }

    public void Forget()
    {
        Phone = new PhoneInfo(LinkState.Unpaired, null, null, false, Lane.None, false);
        PhoneChanged?.Invoke();
    }

    public void Update(TreySettings settings)
    {
        Settings = settings;
        SettingsChanged?.Invoke();
    }

    public ValueTask DisposeAsync()
    {
        ticking?.Stop();
        return ValueTask.CompletedTask;
    }
}
