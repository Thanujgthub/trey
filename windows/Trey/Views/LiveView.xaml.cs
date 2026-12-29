using System.Windows.Media.Imaging;

namespace Trey.Views;

public partial class LiveView : UserControl
{
    readonly Island bar;
    IReadOnlyList<BarItem> set = [];
    BarItem? item;
    string? pictured;
    (string, double) titled;
    Action? act;
    /// <summary>The file behind the picture of a note.</summary>
    string? picture;

    bool isCode, hidden;

    /// <summary>It holds a code or something copied on the phone: nothing for a shared screen.</summary>
    internal bool Hidden => isCode || hidden;

    /// <summary>Windows does not keep the bar out of a shared screen, so what is hidden must not be readable. Set before showing.</summary>
    internal bool Masked;

    internal LiveView(Island bar)
    {
        InitializeComponent();
        this.bar = bar;
        Ui.Name(CopyIt, Words.Copy, true);
        Ui.Name(OpenIt, Words.Open, true);
        Ui.Name(ShowIt, Words.Show, true);
        OpenIt.Click += (_, _) =>
        {
            if (item?.Path is string file) Os.Open(file);
            else if (item?.Text is string link) Os.OpenWebUrl(link);
        };
        ShowIt.Click += (_, _) => { if (item?.Path is string p) Os.ShowInFolder(p); };
        CopyIt.Click += (_, _) => bar.CopyCode();
        Act.Click += (_, _) => act?.Invoke();
        Background = Brushes.Transparent;
        Ui.Draggable(this, () =>
        {
            if (item is { State: ItemState.Done, Kind: ItemKind.Text or ItemKind.Link, Text: string text })
            {
                bar.DragText(this, text, item.Kind == ItemKind.Link, Masked);
                return;
            }
            var paths = picture is string file && File.Exists(file) ? [file] : ItemChip.Named(set.Where(i => i.State == ItemState.Done));
            if (paths.Count > 0) bar.DragOut(this, paths, (Well.Background as ImageBrush)?.ImageSource as BitmapSource);
        });
    }

    /// <summary>things is what is crossing or just crossed, newest first. A note goes before it, and so does a phone that rings.</summary>
    internal void Show(IReadOnlyList<BarItem> things, bool running, Note? note, bool rings)
    {
        set = note is null && !rings ? things : [];
        item = null;
        picture = note?.Path;
        hidden = note?.Hidden == true;
        bool actions = false, again = false, many = false, whole = true;
        string name, sub = "", right = "";
        (string Text, Action Act)? button = null;
        if (note is not null)
        {
            (name, sub) = (note.Title, note.Sub ?? "");
            bool masked = Masked && hidden && !note.Fail;
            if (masked && note.Thumb is null && sub.Length > 0) sub = Words.Private;
            if (!masked && note.Thumb is { Length: > 0 } thumb) Picture(thumb, note.Path);
            else Icon(note.Fail ? "TriangleAlert" : note.Icon ?? (note.Thumb is null ? "Clipboard" : "Image"), note.Fail ? "Fail" : "Ink");
            if (note.Act is { } press) button = (note.Label, press);
        }
        else if (rings)
        {
            name = Words.Ringing;
            Icon("BellRing", "Ink");
            button = (Words.Stop, () => bar.Trey.Ring(false));
        }
        else
        {
            item = set.FirstOrDefault(i => i.State == ItemState.Moving) ?? set.FirstOrDefault(i => i.State == ItemState.Failed) ?? set[0];
            int total = Words.Total(set);
            many = total > 1;
            whole = many || item.Kind is ItemKind.Text or ItemKind.Link;
            // The first one stays the picture of its batch while the others follow.
            var face = many ? set[^1] : item;
            name = Words.Title(set);
            if (running)
            {
                // Those the phone has not told yet count as big as the others.
                long done = set.Sum(i => i.State == ItemState.Done ? i.Size : i.Done), size = (long)(set.Sum(i => i.Size) * ((double)total / set.Count));
                int percent = Words.Percent(done, size);
                if (many) name = Words.Count(set.Count(i => i.State == ItemState.Done), total);
                right = many ? Words.Moving(done, size, set) : $"{percent}%";
                Progress.Width = many ? 170 : 230;
                Done.Width = Progress.Width * percent / 100;
            }
            else
            {
                sub = Words.Ended(set, bar.Trey.Phone.State);
                again = item.State == ItemState.Failed && !set.Any(Words.Unfinished);
                if (again) button = (Words.TryAgain, () => { foreach (var i in set.Where(i => i.State == ItemState.Failed)) bar.Trey.Retry(i.Id); });
                actions = item is { State: ItemState.Done, Direction: Direction.FromPhone } && (item.Path is not null || item.Kind == ItemKind.Link);
            }
            var key = $"{face.Id} {face.Path} {face.Thumb?.Length} {Ui.Scale}";
            if (key != pictured)
            {
                pictured = key;
                ItemChip.Picture(Well, face);
            }
        }
        Code(false);
        Sub.Text = sub;
        Sub.Foreground = Ui.Brush(again || note?.Fail == true ? "Fail" : "Ink2");
        Sub.Visibility = If(sub.Length > 0);
        Right.Text = right;
        Progress.Visibility = Right.Visibility = If(right.Length > 0);
        Actions.Visibility = If(actions);
        ShowIt.Visibility = If(item?.Path is not null);
        OpenIt.Visibility = If(!many);
        CopyIt.Visibility = Visibility.Collapsed;
        act = button?.Act;
        Act.Content = button?.Text;
        Ui.Name(Act, button?.Text ?? "");
        Act.Visibility = If(button is not null);
        Words1.Width = actions || again ? 185 : button is not null ? 200 : right.Length > 0 ? 230 : 265;
        // A note without a second line stands in the middle.
        Canvas.SetTop(Words1, sub.Length + right.Length > 0 ? 14 : 23);
        if (titled != (name, Words1.Width))
        {
            titled = (name, Words1.Width);
            Title.Text = whole ? name : Ui.Middle(name, Words1.Width);
        }
        Ui.Name(this, $"{name} {sub}{right}");
    }

    /// <summary>A one-time code and who sent it. A click anywhere copies it, the button is there to be seen.</summary>
    internal void ShowCode(PhoneCode code, bool failed)
    {
        set = [];
        item = null;
        picture = null;
        titled = default;
        Code(true);
        Icon("KeyRound", "Ink");
        var digits = Words.Code(code.Code);
        var from = string.Join(", ", new[] { code.From, code.App }.Where(s => s.Length > 0));
        Title.Text = Masked ? Words.Dots(code.Code) : digits;
        Sub.Text = failed ? $"{Words.CouldNotCopy}. {Words.ClipboardBusy}" : from;
        Sub.Foreground = Ui.Brush(failed ? "Fail" : "Ink2");
        Sub.Visibility = Visibility.Visible;
        Progress.Visibility = Right.Visibility = Act.Visibility = OpenIt.Visibility = ShowIt.Visibility = Visibility.Collapsed;
        Actions.Visibility = CopyIt.Visibility = Visibility.Visible;
        Words1.Width = 228;
        Canvas.SetTop(Words1, 9);
        Ui.Name(this, $"{digits}, {from}");
    }

    /// <summary>The title is large and in the face for codes while it is one.</summary>
    void Code(bool on)
    {
        if (on == isCode) return;
        isCode = on;
        if (on)
        {
            Title.FontSize = 22;
            Title.FontWeight = FontWeights.SemiBold;
            Title.FontFamily = Ui.Res<FontFamily>("Display");
            Title.Margin = new Thickness(0, 0, 0, -1);
            return;
        }
        Title.FontSize = 12.5;
        Title.FontWeight = FontWeights.Medium;
        Title.ClearValue(TextBlock.FontFamilyProperty);
        Title.ClearValue(MarginProperty);
        titled = default;
    }

    static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    void Picture(byte[] thumb, string? path)
    {
        var key = $"{path} {thumb.Length} {Ui.Scale}";
        if (pictured == key) return;
        if (Ui.Picture(thumb, Well.Width * Ui.Scale) is not { } image)
        {
            Icon("Image", "Ink");
            return;
        }
        pictured = key;
        Well.Tag = null;
        Well.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        Well.Child = null;
    }

    void Icon(string icon, string brush)
    {
        if (pictured == icon) return;
        pictured = icon;
        Well.Tag = null;
        Well.Background = Ui.Brush("Fill1");
        var drawn = Ui.Icon(icon);
        drawn.Brush = Ui.Brush(brush);
        Well.Child = drawn;
    }

    internal double Lift { set => Arrive.Y = value; }
}
