namespace Trey.Views;

/// <summary>What was copied last on either device, newest first. A click copies it again.</summary>
sealed class ClipRow : Grid
{
    readonly Island bar;
    readonly StackPanel panel = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 10, 0) };
    readonly TextBlock empty = Ui.Text(Words.NoClips, 12, FontWeights.Normal, "Ink2");

    /// <summary>Windows does not keep the bar out of a shared screen, so nothing copied may be read here.</summary>
    public bool Masked;

    public ClipRow(Island bar)
    {
        this.bar = bar;
        Height = 48;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        var view = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Content = panel };
        Ui.Wheel(view);
        Children.Add(empty);
        Children.Add(view);
    }

    public void Show()
    {
        panel.Children.Clear();
        foreach (var clip in bar.Trey.RecentClips) panel.Children.Add(Chip(clip));
        empty.Visibility = panel.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>What was copied does not stay in memory once the row is gone.</summary>
    public void Clear() => panel.Children.Clear();

    Button Chip(ClipItem clip)
    {
        var line = Masked ? Words.Private : Words.Line(clip.Text);
        var name = Ui.Text(line, 12.5, FontWeights.Medium);
        name.MaxWidth = 170;
        name.HorizontalAlignment = HorizontalAlignment.Left;
        var from = Ui.Text(Words.ClipFrom(clip), 11.5, FontWeights.Normal, "Ink2");
        var text = new StackPanel { Margin = new Thickness(9, 0, 12, 1), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(name);
        text.Children.Add(from);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 0, 0, 0) };
        row.Children.Add(new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(9), Background = Ui.Brush("Fill1"), Child = Ui.Icon(clip.IsLink ? "Link" : "Type") });
        row.Children.Add(text);
        var chip = new Button { Style = Ui.Res<Style>("Chip"), Height = 48, Margin = new Thickness(0, 0, 8, 0), Content = row };
        Ui.Name(chip, $"{Words.Copy}: {line}");
        chip.Click += (_, _) => Copy(clip);
        Ui.Draggable(chip, () =>
        {
            chip.ReleaseMouseCapture();
            bar.DragText(chip, clip.Text, clip.IsLink, Masked);
        });
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item(Words.Copy, () => Copy(clip)));
        if (clip.IsLink) menu.Items.Add(Ui.Item(Words.Open, () => Os.OpenWebUrl(clip.Text)));
        if (bar.Trey.Phone is { State: LinkState.Connected } phone && phone.Supports("text-inbox"))
            menu.Items.Add(Ui.Item(Words.SendAsNote, () => bar.Trey.SendNote(clip.Text)));
        bar.Menu(chip, menu);
        return chip;
    }

    void Copy(ClipItem clip)
    {
        if (!Os.SetText(clip.Text))
        {
            bar.Say(Words.CouldNotCopy, Words.ClipboardBusy, true);
            return;
        }
        bar.Trey.RecordLocalClip(clip.Text);
        bar.Say(Words.Copied, Words.PasteIt, seconds: 2);
    }
}
