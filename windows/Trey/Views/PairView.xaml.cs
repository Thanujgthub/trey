using System.Windows.Input;
using System.Windows.Threading;

namespace Trey.Views;

public partial class PairView : UserControl
{
    readonly IShow bar;
    Button? aside;
    PairingState? old;
    readonly DispatcherTimer empty = new() { Interval = TimeSpan.FromSeconds(1) };
    int waited;
    bool apart;
    IReadOnlyList<FoundPhone> listed = [];

    internal PairView(IShow bar)
    {
        InitializeComponent();
        this.bar = bar;
        Find.IsVisibleChanged += (_, _) => WatchSearch();
        empty.Tick += (_, _) =>
        {
            // Nobody is looked for while the window is minimized.
            if (Window.GetWindow(this)?.WindowState == WindowState.Minimized || ++waited < 10) return;
            empty.Stop();
            waited = 0;
            apart = true;
            Show(false);
        };
        Type.Content = Words.TypeAddress;
        Hint.Text = Words.AddressHint;
        CompareTitle.Text = Words.CompareTitle;
        No.Content = Words.No;
        Go.Content = Words.Connect;
        Ui.Name(Type, Words.TypeAddress);
        Ui.Name(Address, Words.Address);
        Ui.Name(No, Words.No);
        Ui.Name(Go, Words.Connect);
        Yes.Click += (_, _) => bar.Trey.AnswerPairing(true);
        No.Click += (_, _) => bar.Trey.AnswerPairing(false);
        Type.Click += (_, _) => Typing(true);
        Address.TextChanged += (_, _) => Hint.Visibility = Address.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Address.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Dial();
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Typing(false);
            Type.Focus();
        };
        Go.Click += (_, _) => Dial();
        // Answers is centred by hand: a horizontal StackPanel does not centre its child.
        Answers.SizeChanged += (_, e) => Answers.Margin = new Thickness((420 - e.NewSize.Width) / 2, 0, 0, 0);
    }

    void WatchSearch()
    {
        if (Find.IsVisible && bar.Trey.Phone.State == LinkState.Unpaired && bar.Trey.Found.Count == 0
            && bar.Trey.Pairing.Step != PairStep.Connecting)
        {
            if (!apart && !empty.IsEnabled) empty.Start();
            return;
        }
        empty.Stop();
        waited = 0;
        apart = false;
    }

    void Dial()
    {
        if (Address.Text.Trim() is { Length: > 0 } text) bar.Trey.PairAddress(text);
    }

    /// <summary>A second quiet button beside "Type its address instead".</summary>
    internal void Aside(string text, Action act)
    {
        aside = new Button { Style = Ui.Res<Style>("Quiet"), Content = text, VerticalAlignment = VerticalAlignment.Center };
        Ui.Name(aside, text);
        aside.Click += (_, _) => act();
        Line.Children.Insert(0, aside);
    }

    internal void Typing(bool on)
    {
        aside?.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        Entry.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Type.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (!on) return;
        bar.TakeKeys();
        Address.Focus();
    }

    /// <summary>What failed before the bar was opened is over.</summary>
    internal void Opened() => old = bar.Trey.Pairing;

    internal void Show(bool compare)
    {
        Find.Visibility = compare ? Visibility.Collapsed : Visibility.Visible;
        Compare.Visibility = compare ? Visibility.Visible : Visibility.Collapsed;
        var pairing = bar.Trey.Pairing;
        if (compare)
        {
            Height = 186;
            Code.Text = Words.Code(pairing.Code ?? "");
            Yes.Content = pairing.SaidYes ? Words.WaitingPhone : Words.Yes;
            Yes.IsEnabled = !pairing.SaidYes;
            Ui.Name(Yes, (string)Yes.Content);
            return;
        }
        var (title, sub) = Words.Find(bar.Trey.Phone);
        bool busy = pairing.Step == PairStep.Connecting, failed = pairing.Step == PairStep.Failed && !ReferenceEquals(pairing, old);
        WatchSearch();
        FindTitle.Text = title;
        if (apart) sub = Words.FindApart;
        FindSub.Text = bar.Note?.Line ?? (failed ? Words.PairFailed(pairing.Why) : busy ? Words.Connecting : sub);
        bool hint = FindSub.Text == Words.FindApart;
        FindSub.TextWrapping = hint ? TextWrapping.Wrap : TextWrapping.NoWrap;
        FindSub.Width = hint ? 230 : 420;
        Canvas.SetLeft(FindSub, (420 - FindSub.Width) / 2);
        FindSub.Foreground = Ui.Brush((bar.Note?.Fail ?? failed) ? "Fail" : "Ink2");
        Go.IsEnabled = Phones.IsEnabled = !busy;
        IReadOnlyList<FoundPhone> found = [.. bar.Trey.Found.Take(4)];
        // The phone the panel asks about stays in it, also while it is not heard for a moment.
        if (found.Count == 0 && title == Words.AgainTitle) found = listed;
        // Only when it changed: the keyboard may be on one of the buttons.
        if (!found.SequenceEqual(listed))
        {
            listed = found;
            Phones.Children.Clear();
            foreach (var phone in found) Phones.Children.Add(Row(phone));
        }
        Height = found.Count == 0 ? 138 : 126 + 56 * found.Count;
        Canvas.SetTop(Manual, found.Count == 0 ? 89 : 77 + 56 * found.Count);
    }

    Border Row(FoundPhone phone)
    {
        var icon = Ui.Icon("Smartphone", 18);
        var name = Ui.Text(phone.Name, 12.5, FontWeights.Medium);
        name.Margin = new Thickness(12, 0, 12, 1);
        name.VerticalAlignment = VerticalAlignment.Center;
        var connect = new Button { Style = Ui.Res<Style>("Primary"), Content = Words.Connect };
        Ui.Name(connect, $"{Words.Connect} {phone.Name}");
        connect.Click += (_, _) => bar.Trey.Pair(phone);
        var row = new DockPanel { Margin = new Thickness(16, 0, 10, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(connect, Dock.Right);
        row.Children.Add(icon);
        row.Children.Add(connect);
        row.Children.Add(name);
        return new Border { Height = 48, Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(14), Background = Ui.Brush("Fill1"), Child = row };
    }
}
