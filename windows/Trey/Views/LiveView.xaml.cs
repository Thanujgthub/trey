using System.Windows.Media.Imaging;

namespace Trey.Views;

public partial class LiveView : UserControl
{
    readonly Island bar;
    IReadOnlyList<BarItem> set = [];
    BarItem? item;
    string? pictured;
    (string, double) titled;

    internal LiveView(Island bar)
    {
        InitializeComponent();
        this.bar = bar;
        Again.Content = Words.TryAgain;
        Ui.Name(Again, Words.TryAgain);
        Ui.Name(OpenIt, Words.Open, true);
        Ui.Name(ShowIt, Words.Show, true);
        OpenIt.Click += (_, _) => { if ((item?.Path ?? item?.Text) is string it) Os.Open(it); };
        ShowIt.Click += (_, _) => { if (item?.Path is string p) Os.ShowInFolder(p); };
        Again.Click += (_, _) => { foreach (var i in set.Where(i => i.State == ItemState.Failed)) bar.Trey.Retry(i.Id); };
        Background = Brushes.Transparent;
        Ui.Draggable(this, () =>
        {
            var paths = ItemChip.Paths(set.Where(i => i.State == ItemState.Done));
            if (paths.Count > 0) bar.DragOut(this, paths, (Well.Background as ImageBrush)?.ImageSource as BitmapSource);
        });
    }

    /// <summary>things is what is crossing or just crossed, newest first. A note goes before it.</summary>
    internal void Show(IReadOnlyList<BarItem> things, bool running, Note? note)
    {
        set = note is null ? things : [];
        item = null;
        bool actions = false, again = false, many = false, whole = true;
        string name, sub = "", right = "";
        if (note is not null)
        {
            (name, sub) = (note.Title, note.Sub ?? "");
            Icon(note.Fail ? "TriangleAlert" : "Clipboard", note.Fail ? "Fail" : "Ink");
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
                actions = item is { State: ItemState.Done, Direction: Direction.FromPhone } && (item.Path is not null || item.Kind == ItemKind.Link);
            }
            var key = $"{face.Id} {face.Path} {face.Thumb?.Length} {Ui.Scale}";
            if (key != pictured)
            {
                pictured = key;
                ItemChip.Picture(Well, face);
            }
        }
        static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        Sub.Text = sub;
        Sub.Foreground = Ui.Brush(again || note?.Fail == true ? "Fail" : "Ink2");
        Sub.Visibility = If(sub.Length > 0);
        Right.Text = right;
        Progress.Visibility = Right.Visibility = If(right.Length > 0);
        Actions.Visibility = If(actions);
        ShowIt.Visibility = If(item?.Path is not null);
        Again.Visibility = If(again);
        OpenIt.Visibility = If(!many);
        Words1.Width = actions || again ? 185 : right.Length > 0 ? 230 : 265;
        // A note without a second line stands in the middle.
        Canvas.SetTop(Words1, sub.Length + right.Length > 0 ? 14 : 23);
        if (titled != (name, Words1.Width))
        {
            titled = (name, Words1.Width);
            Title.Text = whole ? name : Ui.Middle(name, Words1.Width);
        }
        Ui.Name(this, $"{name} {sub}{right}");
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
