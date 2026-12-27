using System.Windows.Input;
using System.Windows.Interop;

namespace Trey.Views;

public partial class PairView : UserControl
{
    readonly Island bar;

    internal PairView(Island bar)
    {
        InitializeComponent();
        this.bar = bar;
        FindTitle.Text = Words.FindTitle;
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
            else if (e.Key == Key.Escape) Typing(false);
        };
        Go.Click += (_, _) => Dial();
        // Answers is centred by hand: a horizontal StackPanel does not centre its child.
        Answers.SizeChanged += (_, e) => Answers.Margin = new Thickness((420 - e.NewSize.Width) / 2, 0, 0, 0);
    }

    void Dial()
    {
        if (Address.Text.Trim() is { Length: > 0 } text) bar.Trey.PairAddress(text);
    }

    internal void Typing(bool on)
    {
        Entry.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Type.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (!on) return;
        // The one time the bar takes the keyboard.
        if (Window.GetWindow(this) is { } w && PresentationSource.FromVisual(w) is HwndSource) w.Activate();
        Address.Focus();
    }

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
        var found = bar.Trey.Found.Take(4).ToList();
        bool busy = pairing.Step == PairStep.Connecting;
        Go.IsEnabled = !busy;
        FindSub.Text = pairing.Step == PairStep.Failed ? Words.PairFailed(pairing.Why) : Words.FindSub;
        FindSub.Foreground = Ui.Brush(pairing.Step == PairStep.Failed ? "Fail" : "Ink2");
        Phones.Children.Clear();
        foreach (var phone in found) Phones.Children.Add(Row(phone, busy));
        Height = found.Count == 0 ? 138 : 126 + 56 * found.Count;
        Canvas.SetTop(Manual, found.Count == 0 ? 89 : 77 + 56 * found.Count);
    }

    Border Row(FoundPhone phone, bool busy)
    {
        var icon = Ui.Icon("Smartphone", 18);
        var name = Ui.Text(phone.Name, 12.5, FontWeights.Medium);
        name.Margin = new Thickness(12, 0, 12, 1);
        name.VerticalAlignment = VerticalAlignment.Center;
        var connect = new Button { Style = Ui.Res<Style>("Primary"), Content = Words.Connect, IsEnabled = !busy };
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
