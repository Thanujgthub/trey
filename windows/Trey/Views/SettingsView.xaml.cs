using System.Windows.Threading;
using Microsoft.Win32;

namespace Trey.Views;

public partial class SettingsView : UserControl
{
    readonly IShow bar;
    readonly CheckBox mirror = new(), take = new(), pullOnPaste = new(), screenshots = new(), codes = new(), shots = new(), autostart = new(),
        links = new(), pause = new(), battery = new(), follow = new(), hotkeys = new(), control = new();
    readonly TextBlock folder = Sub(), phone = Ui.Text("", 13, FontWeights.SemiBold), lane = Sub(), takeSub, codesSub, shotsSub, hotkeysSub;
    readonly Button forget, ring;
    readonly FrameworkElement phoneRow;
    readonly DispatcherTimer unsure = new() { Interval = TimeSpan.FromSeconds(3) };
    long asked;
    Action? devicesChanged;

    internal SettingsView(IShow bar)
    {
        InitializeComponent();
        this.bar = bar;
        Title.Text = Words.Settings;
        Ui.Name(Back, Words.Back, true);
        Back.Click += (_, _) => bar.ShowSettings(false);
        var trey = bar.Trey;

        if (trey is TreyHub hub)
        {
            Phones.Visibility = Visibility.Visible;
            var menu = new ContextMenu { PlacementTarget = Phones, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            bar.Menu(Phones, menu, Fill);
            Phones.Click += (_, _) => { Fill(menu); menu.IsOpen = true; };
            devicesChanged = () => { if (menu.IsOpen) Fill(menu); };
            hub.DevicesChanged += devicesChanged;

            void Fill(ContextMenu list)
            {
                list.Items.Clear();
                var devices = hub.Devices;
                foreach (var device in devices)
                {
                    var name = device.Phone.Name ?? "Pair a phone";
                    var item = Ui.Item($"{name} \u2022 {device.Phone.State}", () =>
                    {
                        Calm();
                        hub.SelectPhone(device.Id);
                        bar.ShowSettings(false);
                    });
                    item.IsChecked = device.Id == hub.ActiveDeviceId;
                    list.Items.Add(item);
                }
                var selected = devices.Single(d => d.Id == hub.ActiveDeviceId);
                if (selected.Phone.State == LinkState.Unpaired) return;
                list.Items.Add(new Separator());
                var share = Ui.Item(selected.ShareClipboard ? "Turn off clipboard sharing" : "Turn on clipboard sharing", () =>
                    hub.SetClipboardSharing(selected.Id, !selected.ShareClipboard));
                share.IsChecked = selected.ShareClipboard;
                list.Items.Add(share);
                list.Items.Add(Ui.Item("Pair another phone", () =>
                {
                    Calm();
                    hub.AddPhone();
                    bar.ShowSettings(false);
                }));
            }
        }

        Switch(Left, mirror, Words.Mirror, Words.MirrorSub, on => trey.Update(trey.Settings with { MirrorClipboard = on }));
        takeSub = Switch(Left, take, Words.Take, Words.TakeSub, on => trey.Update(trey.Settings with { TakeClipboard = on }));
        Switch(Left, pullOnPaste, "Fetch phone clipboard with Ctrl+V", "Paste from the selected phone when available", on => trey.Update(trey.Settings with { PullClipboardOnPaste = on }));
        Switch(Left, screenshots, Words.Screenshots, Words.ScreenshotsSub, on => trey.Update(trey.Settings with { TakeScreenshots = on }));
        codesSub = Switch(Left, codes, Words.Codes, Words.CodesSub, on => trey.Update(trey.Settings with { ShowCodes = on }));
        shotsSub = Switch(Left, shots, Words.Shots, Words.ShotsSub, on => trey.Update(trey.Settings with { ShowShots = on }));
        Switch(Left, links, Words.AutoOpen, Words.AutoOpenSub, on => trey.Update(trey.Settings with { AutoOpenLinks = on }));
        Switch(Left, pause, Words.PauseCalls, Words.PauseCallsSub, on => trey.Update(trey.Settings with { PauseOnCalls = on }));
        Switch(Left, battery, Words.Battery, Words.BatterySub, on => trey.Update(trey.Settings with { BatteryAlerts = on }));
        Switch(Right, autostart, Words.Autostart, Words.AutostartSub, on => trey.Update(trey.Settings with { StartWithWindows = on }));
        Switch(Right, follow, Words.Follow, Words.FollowSub, on => trey.Update(trey.Settings with { FollowPointer = on }));
        hotkeysSub = Switch(Right, hotkeys, Words.Shortcuts, Words.ShortcutsSub, on => trey.Update(trey.Settings with { GlobalHotkeys = on }));
        hotkeysSub.ToolTip = Words.ShortcutsTip;
        Switch(Right, control, Words.Control, Words.ControlSub, on => trey.Update(trey.Settings with { AllowPhoneControl = on }));

        var change = Pill(Words.Change);
        change.Click += (_, _) => bar.Modal(() =>
        {
            var dialog = new OpenFolderDialog { Title = Words.Received, InitialDirectory = trey.Settings.ReceivedFolder };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) trey.Update(trey.Settings with { ReceivedFolder = dialog.FolderName });
        });
        Row(Right, Label(Words.Received), folder, change);

        var setUp = Pill(Words.Open);
        Ui.Name(setUp, Words.SetUpPhone);
        setUp.Click += (_, _) => bar.ShowSetup(true);
        var setUpSub = Sub();
        setUpSub.Text = Words.SetUpSub;
        Row(Right, Label(Words.SetUpPhone), setUpSub, setUp);

        forget = Pill(Words.Forget);
        forget.Click += (_, _) =>
        {
            if (unsure.IsEnabled)
            {
                // The second half of a double click is no answer.
                if (Environment.TickCount64 - asked < 600) return;
                Calm();
                bar.ShowSettings(false);
                trey.Forget();
                return;
            }
            forget.Content = Words.Sure;
            Ui.Name(forget, Words.Sure);
            asked = Environment.TickCount64;
            unsure.Start();
        };
        unsure.Tick += (_, _) => Calm();
        ring = Pill(Words.Ring);
        ring.Margin = new Thickness(0, 0, 8, 0);
        ring.Click += (_, _) => trey.Ring(!trey.Phone.Rings);
        var both = new StackPanel { Orientation = Orientation.Horizontal };
        both.Children.Add(ring);
        both.Children.Add(forget);
        phoneRow = Row(Right, phone, lane, both);

        var quit = Pill(Words.Quit);
        quit.Click += (_, _) => Application.Current.Shutdown();
        var version = Ui.Text(Words.App(App.Version), 13, FontWeights.SemiBold);
        Row(Right, version, null, quit);
        Show();
    }

    /// <summary>For the window, which can go before the phones do.</summary>
    internal void Close()
    {
        if (bar.Trey is TreyHub hub) hub.DevicesChanged -= devicesChanged;
    }

    static TextBlock Sub() => Ui.Text("", 11.5, FontWeights.Normal, "Ink2");
    static TextBlock Label(string text) => Ui.Text(text, 13, FontWeights.SemiBold);

    static Button Pill(string text)
    {
        var b = new Button { Style = Ui.Res<Style>("Pill"), Content = text };
        Ui.Name(b, text);
        return b;
    }

    void Calm()
    {
        unsure.Stop();
        forget.Content = Words.Forget;
        Ui.Name(forget, Words.Forget);
    }

    TextBlock Switch(Panel column, CheckBox box, string title, string sub, Action<bool> set)
    {
        box.Style = Ui.Res<Style>("Toggle");
        Ui.Name(box, title);
        box.Click += (_, _) => set(box.IsChecked == true);
        var text = Sub();
        text.Text = sub;
        Row(column, Label(title), text, box);
        return text;
    }

    static FrameworkElement Row(Panel column, TextBlock title, TextBlock? sub, FrameworkElement control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(title);
        if (sub is not null) text.Children.Add(sub);
        control.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Height = 46 };
        DockPanel.SetDock(control, Dock.Right);
        row.Children.Add(control);
        row.Children.Add(text);
        column.Children.Add(row);
        return row;
    }

    internal void Show()
    {
        var s = bar.Trey.Settings;
        var p = bar.Trey.Phone;
        if (bar.Trey is TreyHub hub)
        {
            var selected = hub.Devices.Single(d => d.Id == hub.ActiveDeviceId);
            var label = new DockPanel();
            var arrow = new TextBlock { Text = " \u25BE", VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(arrow, Dock.Right);
            label.Children.Add(arrow);
            label.Children.Add(new TextBlock { Text = $"Phones \u2022 {p.Name ?? "Pairing"}", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            Phones.Content = label;
            Ui.Name(Phones, "Select file destination and clipboard sharing");
            mirror.IsEnabled = take.IsEnabled = selected.ShareClipboard;
            pullOnPaste.IsEnabled = selected.ShareClipboard && s.TakeClipboard && s.GlobalHotkeys;
            Phones.ToolTip = selected.ShareClipboard ? "Select file destination" : "Clipboard off · Open to enable sharing";
        }
        else
        {
            pullOnPaste.IsEnabled = s.TakeClipboard && s.GlobalHotkeys;
        }
        mirror.IsChecked = s.MirrorClipboard;
        shots.IsChecked = s.ShowShots;
        take.IsChecked = s.TakeClipboard;
        pullOnPaste.IsChecked = s.PullClipboardOnPaste;
        screenshots.IsChecked = s.TakeScreenshots;
        codes.IsChecked = s.ShowCodes;
        takeSub.Text = p.Lacks.HasFlag(Lacks.Copy) ? Words.NeedsCable : Words.TakeSub;
        codesSub.Text = p.Lacks.HasFlag(Lacks.Codes) ? Words.NeedsCable : Words.CodesSub;
        ring.Content = p.Rings ? Words.Stop : Words.Ring;
        Ui.Name(ring, p.Rings ? Words.StopRinging : Words.RingPhone);
        ring.Visibility = p.CanRing ? Visibility.Visible : Visibility.Collapsed;
        shotsSub.Text = p.State == LinkState.Connected && s.ShowShots && !p.HasShots ? Words.ShotsOff : Words.ShotsSub;
        autostart.IsChecked = s.StartWithWindows;
        links.IsChecked = s.AutoOpenLinks;
        pause.IsChecked = s.PauseOnCalls;
        battery.IsChecked = s.BatteryAlerts;
        follow.IsChecked = s.FollowPointer;
        hotkeys.IsChecked = s.GlobalHotkeys;
        hotkeysSub.Text = Os.Hotkeys?.Taken is { Length: > 0 } taken ? Words.ShortcutsTaken(taken) : Words.ShortcutsSub;
        control.IsChecked = s.AllowPhoneControl;
        folder.Text = s.ReceivedFolder;
        folder.ToolTip = s.ReceivedFolder;
        bool paired = p.State != LinkState.Unpaired;
        phoneRow.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        phone.Text = p.Name ?? "";
        lane.Text = Words.ConnectedOver(p);
    }
}
