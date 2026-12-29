using System.Windows.Input;

namespace Trey.Views;

/// <summary>One line to write or dictate into. It goes to the phone without touching a clipboard.</summary>
sealed class NoteRow : Grid
{
    // A note is at most 16 KiB, and a character at most three bytes of it.
    readonly TextBox box = new() { Style = Ui.Res<Style>("Field"), FontSize = 12.5, Height = 40, AcceptsReturn = true, MaxLength = (16 << 10) / 3 };

    public NoteRow(ITrey trey, Action close)
    {
        Height = 48;
        var hint = Ui.Text(Words.NoteHint, 12.5, FontWeights.Normal, "Ink3");
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Margin = new Thickness(30, 0, 0, 1);
        box.Margin = new Thickness(18, 0, 18, 0);
        Ui.Name(box, Words.WriteNote);
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape && (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))) return;
            e.Handled = true;
            if (e.Key == Key.Enter)
            {
                if (box.Text.Trim() is not { Length: > 0 } text) return;
                trey.SendNote(text);
            }
            box.Clear();
            close();
        };
        Children.Add(box);
        Children.Add(hint);
    }

    public void Write()
    {
        UpdateLayout();
        box.Focus();
        box.CaretIndex = box.Text.Length;
    }
}
