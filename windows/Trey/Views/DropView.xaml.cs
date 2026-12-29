namespace Trey.Views;

public partial class DropView : UserControl
{
    public DropView()
    {
        InitializeComponent();
        Title.Text = Words.Drop;
        PinTitle.Text = Words.PinHere;
        Ui.Name(this, Words.Drop);
    }

    internal void Show(string info) => Info.Text = info;

    /// <summary>Whether what is let go at this place also stays on the bar.</summary>
    internal bool Aim(Point at)
    {
        bool pin = at.X >= 284;
        SendZone.Background = Ui.Brush(pin ? "Fill1" : "Fill2");
        PinZone.Background = Ui.Brush(pin ? "Fill2" : "Fill1");
        return pin;
    }
}
