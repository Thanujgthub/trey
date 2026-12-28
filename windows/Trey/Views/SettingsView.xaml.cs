using System.Windows.Threading;
using Microsoft.Win32;

namespace Trey.Views;

public partial class SettingsView : UserControl
{
    readonly Island bar;
    readonly CheckBox mirror = new(), shots = new(), autostart = new();
    readonly TextBlock folder = Sub(), phone = Ui.Text("", 13, FontWeights.SemiBold), lane = Sub(), shotsSub;
    readonly Button forget;
    readonly FrameworkElement phoneRow;
    readonly DispatcherTimer unsure = new() { Interval = TimeSpan.FromSeconds(3) };
    long asked;

    internal SettingsView(Island bar)
    {
        InitializeComponent();
        this.bar = bar;
        Title.Text = Words.Settings;
        Ui.Name(Back, Words.Back, true);
        Back.Click += (_, _) => bar.ShowSettings(false);
        var trey = bar.Trey;

        Switch(mirror, Words.Mirror, Words.MirrorSub, on => trey.Update(trey.Settings with { MirrorClipboard = on }));
        shotsSub = Switch(shots, Words.Shots, Words.ShotsSub, on => trey.Update(trey.Settings with { ShowShots = on }));
        Switch(autostart, Words.Autostart, Words.AutostartSub, on => trey.Update(trey.Settings with { StartWithWindows = on }));

        var change = Pill(Words.Change);
        change.Click += (_, _) => bar.Modal(() =>
        {
            var dialog = new OpenFolderDialog { Title = Words.Received, InitialDirectory = trey.Settings.ReceivedFolder };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) trey.Update(trey.Settings with { ReceivedFolder = dialog.FolderName });
        });
        Row(Label(Words.Received), folder, change);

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
        phoneRow = Row(phone, lane, forget);

        var quit = Pill(Words.Quit);
        quit.Click += (_, _) => Application.Current.Shutdown();
        var version = Ui.Text(Words.App(App.Version), 13, FontWeights.SemiBold);
        Row(version, null, quit, 40);
        Show();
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

    TextBlock Switch(CheckBox box, string title, string sub, Action<bool> set)
    {
        box.Style = Ui.Res<Style>("Toggle");
        Ui.Name(box, title);
        box.Click += (_, _) => set(box.IsChecked == true);
        var text = Sub();
        text.Text = sub;
        Row(Label(title), text, box);
        return text;
    }

    FrameworkElement Row(TextBlock title, TextBlock? sub, FrameworkElement control, double height = 46)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        text.Children.Add(title);
        if (sub is not null) text.Children.Add(sub);
        control.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Height = height };
        DockPanel.SetDock(control, Dock.Right);
        row.Children.Add(control);
        row.Children.Add(text);
        Rows.Children.Add(row);
        return row;
    }

    internal void Show()
    {
        var s = bar.Trey.Settings;
        var p = bar.Trey.Phone;
        mirror.IsChecked = s.MirrorClipboard;
        shots.IsChecked = s.ShowShots;
        shotsSub.Text = p.State == LinkState.Connected && s.ShowShots && !p.HasShots ? Words.ShotsOff : Words.ShotsSub;
        autostart.IsChecked = s.StartWithWindows;
        folder.Text = s.ReceivedFolder;
        folder.ToolTip = s.ReceivedFolder;
        bool paired = p.State != LinkState.Unpaired;
        phoneRow.Visibility = paired ? Visibility.Visible : Visibility.Collapsed;
        Height = paired ? 344 : 298;
        phone.Text = p.Name ?? "";
        lane.Text = Words.ConnectedOver(p);
    }
}
