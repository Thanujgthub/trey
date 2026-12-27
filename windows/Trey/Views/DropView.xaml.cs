namespace Trey.Views;

public partial class DropView : UserControl
{
    public DropView()
    {
        InitializeComponent();
        Title.Text = Words.Drop;
        Ui.Name(this, Words.Drop);
    }

    internal void Show(string info) => Info.Text = info;
}
