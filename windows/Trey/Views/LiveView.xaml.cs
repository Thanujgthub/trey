using System.Windows.Media.Imaging;

namespace Trey.Views;

public partial class LiveView : UserControl
{
    readonly Island bar;
    IReadOnlyList<BarItem> set = [];
    BarItem? item;
    string? pictured;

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
        Again.Click += (_, _) => { if (item is not null) bar.Trey.Retry(item.Id); };
        Background = Brushes.Transparent;
        Ui.Draggable(this, () =>
        {
            var paths = ItemChip.Paths(set.Where(i => i.State == ItemState.Done));
            if (paths.Count > 0) bar.DragOut(this, paths, (Well.Background as ImageBrush)?.ImageSource as BitmapSource);
        });
    }

    /// <summary>set is what is crossing or just crossed, newest first; clip is text that just landed on the clipboard.</summary>
    internal void Show(IReadOnlyList<BarItem> things, string? clip)
    {
        double right = 0, sub = 0;
        set = things;
        item = null;
        Sub.Foreground = Ui.Brush("Ink2");
        bool progress = false, actions = false, again = false, many = false;
        string? name;
        if (clip is not null)
        {
            name = Words.CopiedFromPhone;
            Sub.Text = clip.TrimStart().Split('\n')[0].TrimEnd();
            sub = 1;
            Icon("clip", "Clipboard");
        }
        else
        {
            var moving = set.Where(i => i.State == ItemState.Moving).ToList();
            var failed = set.FirstOrDefault(i => i.State == ItemState.Failed);
            item = moving.FirstOrDefault() ?? failed ?? set.FirstOrDefault(i => i.State == ItemState.Done) ?? set.FirstOrDefault();
            if (item is null) return;
            int total = Words.Total(set);
            many = total > 1;
            name = Words.Title([item]);
            if (moving.Count > 0)
            {
                // Those the phone has not told yet count as big as the others.
                long done = set.Sum(i => i.State == ItemState.Done ? i.Size : i.Done), size = (long)(set.Sum(i => i.Size) * ((double)total / set.Count));
                progress = true;
                if (many)
                {
                    name = Words.Count(set.Count(i => i.State == ItemState.Done), total);
                    Right.Text = Words.Moving(done, size, moving);
                    right = 1;
                }
                else
                {
                    Right.Text = $"{Words.Percent(done, size)}%";
                    right = 1;
                }
                Done.Width = (many ? 190 : 230) * Words.Percent(done, size) / 100.0;
                Progress.Width = many ? 190 : 230;
            }
            else if (failed is not null)
            {
                Sub.Text = Words.Why(failed);
                Sub.Foreground = Ui.Brush("Fail");
                sub = 1;
                again = true;
            }
            else
            {
                if (many) name = Words.Title(set);
                bool came = item.Direction == Direction.FromPhone;
                Sub.Text = !came ? Words.OnYourPhone : item.Path is null ? Words.CopiedFromPhone : Words.Saved;
                sub = 1;
                actions = came && (item.Path is not null || item.Kind == ItemKind.Link);
            }
            var key = $"{item.Id} {item.State == ItemState.Failed} {item.Path} {item.Thumb?.Length}";
            if (key != pictured)
            {
                pictured = key;
                ItemChip.Picture(Well, item);
            }
        }
        Title.Text = name;
        Sub.Visibility = sub > 0 ? Visibility.Visible : Visibility.Collapsed;
        Right.Visibility = right > 0 ? Visibility.Visible : Visibility.Collapsed;
        Progress.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        Actions.Visibility = actions ? Visibility.Visible : Visibility.Collapsed;
        ShowIt.Visibility = item?.Path is null ? Visibility.Collapsed : Visibility.Visible;
        Again.Visibility = again ? Visibility.Visible : Visibility.Collapsed;
        OpenIt.Visibility = many ? Visibility.Collapsed : Visibility.Visible;
        Words1.Width = actions || again ? 185 : progress ? 230 : 265;
        Ui.Name(this, $"{Title.Text} {(sub > 0 ? Sub.Text : Right.Text)}");
    }

    void Icon(string key, string icon)
    {
        if (pictured == key) return;
        pictured = key;
        Well.Background = Ui.Brush("Fill1");
        Well.Child = Ui.Icon(icon);
    }

    internal double Lift { set => Arrive.Y = value; }
}
