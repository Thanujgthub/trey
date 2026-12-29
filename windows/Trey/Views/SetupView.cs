using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Trey.Views;

/// <summary>The set-up by cable: what the owner does on the left, what is going on now on the right.</summary>
sealed class SetupView : Grid
{
    const double Column = 292;
    readonly IShow show;
    readonly StackPanel left = new() { Width = Column }, now = new() { Width = Column };
    // The phone may be waiting for its owner when the first part takes long.
    readonly DispatcherTimer slow = new() { Interval = TimeSpan.FromSeconds(4) };
    bool late;

    public SetupView(IShow show)
    {
        this.show = show;
        Width = 652;
        // As high as with a phone that is ready, so the bar does not jump between the first steps.
        MinHeight = 304;

        var back = new Button { Style = Ui.Res<Style>("IconButton"), Content = Ui.Icon("ArrowLeft"), Margin = new Thickness(13, 11, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Ui.Name(back, Words.Back, true);
        back.Click += (_, _) => show.ShowSetup(false);
        var title = Ui.Text(Words.SetUpPhone, 13, FontWeights.SemiBold);
        title.Margin = new Thickness(58, 18, 0, 0);
        title.HorizontalAlignment = HorizontalAlignment.Left;
        title.VerticalAlignment = VerticalAlignment.Top;

        for (int i = 0; i < Words.Steps.Length; i++)
        {
            var (head, more) = Words.Steps[i];
            var number = Ui.Text($"{i + 1}", 13, FontWeights.SemiBold, "Ink3");
            var words = new StackPanel();
            words.Children.Add(Wrapped(head, 13, "Ink", FontWeights.SemiBold));
            words.Children.Add(Wrapped(more, 13, "Ink2"));
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            number.Width = 22;
            number.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(number, Dock.Left);
            row.Children.Add(number);
            row.Children.Add(words);
            left.Children.Add(row);
        }
        var columns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 56, 18, 18), VerticalAlignment = VerticalAlignment.Top };
        now.Margin = new Thickness(32, 0, 0, 0);
        columns.Children.Add(left);
        columns.Children.Add(now);
        Children.Add(back);
        Children.Add(title);
        Children.Add(columns);

        slow.Tick += (_, _) =>
        {
            slow.Stop();
            late = true;
            Show();
            // The bar around it may have to grow.
            InvalidateMeasure();
            (show as WindowView)?.Update();
        };
    }

    /// <summary>Trey.apk for a phone without a cable.</summary>
    public void Apk(string path)
    {
        var link = new Button { Style = Ui.Res<Style>("Link"), Content = Words.ShowApk, Margin = new Thickness(14, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        Ui.Name(link, Words.ShowApk);
        link.Click += (_, _) => Os.ShowInFolder(path);
        left.Children.Add(link);
    }

    public void Close()
    {
        slow.Stop();
        late = false;
        now.Children.Clear();
    }

    public void Show()
    {
        var state = show.Trey.Setup.State;
        bool first = state.Step == SetupStep.Working && state.Items.FirstOrDefault()?.State == PartState.Working;
        if (!first)
        {
            slow.Stop();
            late = false;
        }
        else if (!late && !slow.IsEnabled) slow.Start();

        now.Children.Clear();
        if (state.Step is SetupStep.NoPhone or SetupStep.NotAllowed or SetupStep.Ready)
        {
            var (head, more) = state.Step switch
            {
                SetupStep.NoPhone => (Words.Waits1, Words.Waits1Sub),
                SetupStep.NotAllowed => (Words.Look, Words.LookSub),
                _ => (state.PhoneName ?? "", Words.ReadySub),
            };
            Head(head, more);
            if (state.Step == SetupStep.Ready) Go(Words.SetUp);
            return;
        }

        string? said = null;
        foreach (var item in state.Items)
        {
            var words = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
            words.Children.Add(Wrapped(Words.Name(item.Part), 13, item.State == PartState.Waiting ? "Ink3" : "Ink", FontWeights.SemiBold));
            // One reason for several parts is said once.
            if (item.State == PartState.Failed && item.Why != said)
            {
                words.Children.Add(Wrapped(Words.SetupFailed(said = item.Why), 12, "Fail"));
                if (item.Why == "adb")
                {
                    var link = new Button { Style = Ui.Res<Style>("Link"), Content = Words.PlatformTools, Margin = new Thickness(-8, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
                    Ui.Name(link, Words.PlatformTools);
                    link.Click += (_, _) => Os.OpenWebUrl("https://developer.android.com/tools/releases/platform-tools");
                    words.Children.Add(link);
                }
            }
            else if (late && item == state.Items[0]) words.Children.Add(Wrapped(Words.MayAsk, 12, "Ink2"));
            var mark = Mark(item.State);
            mark.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(mark, Dock.Left);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            row.Children.Add(mark);
            row.Children.Add(words);
            System.Windows.Automation.AutomationProperties.SetName(row, $"{Words.Name(item.Part)}, {item.State}");
            now.Children.Add(row);
        }
        if (state.Step == SetupStep.Done)
        {
            var end = Wrapped(Words.OneTap, 13, "Ink", FontWeights.SemiBold);
            end.Margin = new Thickness(0, 6, 0, 0);
            now.Children.Add(end);
            now.Children.Add(Wrapped(Words.OneTapSub, 13, "Ink2"));
            var off = Wrapped(Words.DebuggingOff, 12, "Ink2");
            off.Margin = new Thickness(0, 6, 0, 0);
            now.Children.Add(off);
        }
        if (state.Step == SetupStep.Failed) Go(Words.TryAgain);
    }

    void Head(string head, string more)
    {
        var big = Wrapped(head, 17, "Ink", FontWeights.SemiBold);
        big.FontFamily = Ui.Res<FontFamily>("Display");
        now.Children.Add(big);
        var small = Wrapped(more, 13, "Ink2");
        small.Margin = new Thickness(0, 4, 0, 0);
        now.Children.Add(small);
    }

    void Go(string text)
    {
        var go = new Button { Style = Ui.Res<Style>("Primary"), Content = text, Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        Ui.Name(go, text);
        go.Click += (_, _) => show.Trey.Setup.Run();
        now.Children.Add(go);
    }

    static TextBlock Wrapped(string text, double size, string brush, FontWeight? weight = null) =>
        new() { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, Foreground = Ui.Brush(brush), TextWrapping = TextWrapping.Wrap };

    /// <summary>A tick, a ring that turns, a triangle, or an empty ring for what has not begun.</summary>
    static FrameworkElement Mark(PartState state)
    {
        if (state is PartState.Done or PartState.Failed)
        {
            var icon = Ui.Icon(state == PartState.Done ? "Check" : "TriangleAlert");
            icon.Brush = Ui.Brush(state == PartState.Done ? "Ink" : "Fail");
            icon.Margin = new Thickness(0, 1, 0, 0);
            return icon;
        }
        // Three quarters of the ring while it works: a dash as long as that, in units of the stroke.
        var ring = new Ellipse { Width = 14, Height = 14, Margin = new Thickness(1, 2, 1, 0), StrokeThickness = 1.75, Stroke = Ui.Brush(state == PartState.Working ? "Ink" : "Fill3") };
        if (state != PartState.Working) return ring;
        ring.StrokeDashArray = [Math.PI * 12.25 * 0.75 / 1.75, 100];
        ring.StrokeDashCap = PenLineCap.Round;
        var turn = new RotateTransform();
        ring.RenderTransform = turn;
        ring.RenderTransformOrigin = new Point(0.5, 0.5);
        if (SystemParameters.ClientAreaAnimation) turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
        return ring;
    }
}
