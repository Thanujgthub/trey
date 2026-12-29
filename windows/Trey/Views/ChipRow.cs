namespace Trey.Views;

/// <summary>The row of things that crossed: the pinned ones, then newest first.</summary>
sealed class ChipRow : Grid
{
    const int MaxChips = 60;
    readonly IShow show;
    readonly TextBlock empty = new() { Text = Words.EmptyRow, FontSize = 12, Foreground = Ui.Brush("Ink2"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly ScrollViewer view = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    readonly StackPanel panel;
    readonly Dictionary<string, ItemChip> chips = [];
    string? newest;

    public ChipRow(IShow show, double left, double right)
    {
        this.show = show;
        Height = 48;
        panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(left, 0, right, 0) };
        view.Content = panel;
        Children.Add(empty);
        Children.Add(view);
        Ui.Wheel(view);
    }

    /// <summary>One chip for each thing; more than three files sent together are one thing. Also refreshes the relative times.</summary>
    public void ShowItems()
    {
        var things = show.Trey.Items.GroupBy(i => i.Thing).Select(g => (g.Key, Set: g.ToArray())).OrderByDescending(t => t.Set.Any(i => i.Pinned)).Take(MaxChips).ToList();
        empty.Visibility = things.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var keep = things.Select(t => t.Key).ToHashSet();
        foreach (var key in chips.Keys.Where(key => !keep.Contains(key)).ToList()) chips.Remove(key);
        var wanted = things.Select(t =>
        {
            if (!chips.TryGetValue(t.Key, out var chip)) chips[t.Key] = chip = new ItemChip(show);
            chip.Show(t.Set);
            return chip;
        }).ToList();
        var first = show.Trey.Items.FirstOrDefault()?.Thing;
        bool newFirst = first is not null && first != newest;
        newest = first;
        if (wanted.SequenceEqual(panel.Children.Cast<ItemChip>())) return;
        panel.Children.Clear();
        foreach (var chip in wanted) panel.Children.Add(chip);
        if (newFirst) Rewind();
    }

    public void Rewind() => view.ScrollToHorizontalOffset(0);
}
