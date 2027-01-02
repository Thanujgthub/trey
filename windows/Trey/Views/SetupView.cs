using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Trey.Views;

/// <summary>The set-up by USB or wireless ADB: what the owner does on the left, what is going on now on the right.</summary>
sealed class SetupView : Grid
{
    const double Column = 292;
    readonly IShow show;
    readonly StackPanel left = new() { Width = Column }, right = new() { Width = Column }, now = new() { Width = Column };
    readonly StackPanel wirelessWrap = new() { Width = Column, Margin = new Thickness(0, 12, 0, 0) };
    readonly Button wirelessToggle;
    readonly StackPanel wirelessForm = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
    readonly TextBox pairEndpoint = new() { Style = Ui.Res<Style>("Field"), Height = 28, MaxLength = 80 };
    readonly PasswordBox pairCode = new()
    {
        Height = 26,
        MaxLength = 12,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        Foreground = Ui.Brush("Ink"),
        CaretBrush = Ui.Brush("Ink"),
        FontSize = 12,
        VerticalContentAlignment = VerticalAlignment.Center,
    };
    readonly Button pairButton = new() { Style = Ui.Res<Style>("Pill"), Content = Words.WirelessPair, Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(6, 0, 0, 0) };
    readonly TextBox connectEndpoint = new() { Style = Ui.Res<Style>("Field"), Height = 28, MaxLength = 80 };
    readonly Button connectButton = new() { Style = Ui.Res<Style>("Pill"), Content = Words.WirelessConnect, Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(6, 0, 0, 0) };
    readonly TextBlock wirelessFeedback = Wrapped("", 11.5, "Ink2");
    // The phone may be waiting for its owner when the first part takes long.
    readonly DispatcherTimer slow = new() { Interval = TimeSpan.FromSeconds(4) };
    bool late, wirelessOpen;
    /// <summary>The last step, "Plug in the cable".</summary>
    readonly DockPanel cable = new();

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
            var row = i == Words.Steps.Length - 1 ? cable : new DockPanel();
            row.Margin = new Thickness(0, 0, 0, 14);
            number.Width = 22;
            number.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(number, Dock.Left);
            row.Children.Add(number);
            row.Children.Add(words);
            left.Children.Add(row);
        }

        wirelessToggle = new Button { Style = Ui.Res<Style>("Link"), Content = Words.WirelessToggle, Margin = new Thickness(-8, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        Ui.Name(wirelessToggle, Words.WirelessToggle);
        wirelessToggle.Click += (_, _) =>
        {
            wirelessOpen = !wirelessOpen;
            wirelessForm.Visibility = wirelessOpen ? Visibility.Visible : Visibility.Collapsed;
            wirelessToggle.Content = wirelessOpen ? Words.WirelessHide : Words.WirelessToggle;
            Ui.Name(wirelessToggle, wirelessOpen ? Words.WirelessHide : Words.WirelessToggle);
            ResizeWindow();
        };

        BuildWirelessForm();
        wirelessWrap.Children.Add(wirelessToggle);
        wirelessWrap.Children.Add(wirelessForm);

        right.Margin = new Thickness(32, 0, 0, 0);
        right.Children.Add(now);
        right.Children.Add(wirelessWrap);

        var columns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        columns.Children.Add(left);
        columns.Children.Add(right);
        var scroll = new ScrollViewer
        {
            Margin = new Thickness(18, 56, 18, 18),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = columns,
        };
        Children.Add(back);
        Children.Add(title);
        Children.Add(scroll);

        slow.Tick += (_, _) =>
        {
            slow.Stop();
            late = true;
            Show();
            ResizeWindow();
        };
    }

    void BuildWirelessForm()
    {
        var pairLabel = Wrapped(Words.WirelessPairTitle, 11.5, "Ink3", FontWeights.SemiBold);
        pairLabel.Margin = new Thickness(0, 0, 0, 4);
        wirelessForm.Children.Add(pairLabel);

        var pairRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(pairButton, Dock.Right);
        Ui.Name(pairButton, Words.WirelessPair);
        Ui.Name(pairEndpoint, Words.WirelessPairTitle);
        pairRow.Children.Add(pairButton);
        pairRow.Children.Add(Hinted(pairEndpoint, Words.WirelessPairHint));
        wirelessForm.Children.Add(pairRow);

        var codeRow = new Grid { Margin = new Thickness(0, 0, 0, 10), Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
        var codeBorder = new Border
        {
            Background = Ui.Brush("GlassCard"),
            BorderBrush = Ui.Brush("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 0, 8, 0),
            Height = 28,
            Child = pairCode,
        };
        pairCode.GotKeyboardFocus += (_, _) => codeBorder.BorderBrush = Ui.Brush("Ink");
        pairCode.LostKeyboardFocus += (_, _) => codeBorder.BorderBrush = Ui.Brush("Line");
        var codeHint = Ui.Text(Words.WirelessCodeHint, 12, FontWeights.Normal, "Ink3");
        codeHint.Margin = new Thickness(9, 0, 0, 1);
        codeHint.VerticalAlignment = VerticalAlignment.Center;
        codeHint.IsHitTestVisible = false;
        pairCode.PasswordChanged += (_, _) => codeHint.Visibility = pairCode.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Ui.Name(pairCode, Words.WirelessCodeHint);
        codeRow.Children.Add(codeBorder);
        codeRow.Children.Add(codeHint);
        wirelessForm.Children.Add(codeRow);

        var connectLabel = Wrapped(Words.WirelessConnectTitle, 11.5, "Ink3", FontWeights.SemiBold);
        connectLabel.Margin = new Thickness(0, 0, 0, 4);
        wirelessForm.Children.Add(connectLabel);

        var connectRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(connectButton, Dock.Right);
        Ui.Name(connectButton, Words.WirelessConnect);
        Ui.Name(connectEndpoint, Words.WirelessConnectTitle);
        connectRow.Children.Add(connectButton);
        connectRow.Children.Add(Hinted(connectEndpoint, Words.WirelessConnectHint));
        wirelessForm.Children.Add(connectRow);

        wirelessFeedback.Margin = new Thickness(0, 2, 0, 0);
        wirelessFeedback.Visibility = Visibility.Collapsed;
        wirelessForm.Children.Add(wirelessFeedback);

        pairButton.Click += async (_, _) => await RunPairAsync();
        connectButton.Click += async (_, _) => await RunConnectAsync();
        pairCode.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await RunPairAsync(); } };
        connectEndpoint.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await RunConnectAsync(); } };
    }

    async Task RunPairAsync()
    {
        if (show.Trey.Setup is not IWirelessPhoneSetup wireless || !pairButton.IsEnabled || wireless.WirelessStatus.Working) return;
        var endpoint = pairEndpoint.Text;
        var code = pairCode.Password;
        // Never keep the pairing code around in the UI box after submitting.
        pairCode.Clear();
        pairButton.IsEnabled = false;
        connectButton.IsEnabled = false;
        WirelessActionResult? result = null;
        try
        {
            result = await wireless.PairAsync(endpoint, code);
            code = "";
            if (result.Ok && connectEndpoint.Text.Trim().Length == 0)
            {
                var host = endpoint.Trim();
                var colon = host.LastIndexOf(':');
                if (colon > 0) connectEndpoint.Text = host[..(colon + 1)];
                connectEndpoint.CaretIndex = connectEndpoint.Text.Length;
                connectEndpoint.Focus();
            }
        }
        finally
        {
            Show();
            if (result is not null) UpdateWirelessFeedback(result.Message, result.Ok);
            ResizeWindow();
        }
    }

    async Task RunConnectAsync()
    {
        if (show.Trey.Setup is not IWirelessPhoneSetup wireless || !connectButton.IsEnabled || wireless.WirelessStatus.Working) return;
        pairButton.IsEnabled = false;
        connectButton.IsEnabled = false;
        WirelessActionResult? result = null;
        try
        {
            result = await wireless.ConnectAsync(connectEndpoint.Text);
        }
        finally
        {
            Show();
            if (result is not null) UpdateWirelessFeedback(result.Message, result.Ok);
            ResizeWindow();
        }
    }

    void UpdateWirelessFeedback(string? message, bool ok)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            wirelessFeedback.Text = "";
            wirelessFeedback.Visibility = Visibility.Collapsed;
            return;
        }
        wirelessFeedback.Text = message;
        wirelessFeedback.Foreground = Ui.Brush(ok ? "Ink2" : "Fail");
        wirelessFeedback.Visibility = Visibility.Visible;
    }

    void ResizeWindow()
    {
        InvalidateMeasure();
        (show as WindowView)?.Update();
    }

    static Grid Hinted(TextBox box, string hint)
    {
        var label = Ui.Text(hint, 12, FontWeights.Normal, "Ink3");
        label.Margin = new Thickness(9, 0, 0, 1);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.IsHitTestVisible = false;
        box.TextChanged += (_, _) => label.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var grid = new Grid();
        grid.Children.Add(box);
        grid.Children.Add(label);
        return grid;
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
        pairCode.Clear();
        UpdateWirelessFeedback(null, false);
        now.Children.Clear();
    }

    public void Show()
    {
        var state = show.Trey.Setup.State;
        var status = (show.Trey.Setup as IWirelessPhoneSetup)?.WirelessStatus;
        wirelessWrap.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
        // The last one, so the numbers of the others stay right.
        cable.Visibility = status?.IsWireless == true ? Visibility.Collapsed : Visibility.Visible;
        if (status is not null)
        {
            var canAct = !status.Working;
            pairButton.IsEnabled = canAct;
            connectButton.IsEnabled = canAct;
            if (status.Working || !string.IsNullOrEmpty(status.LastMessage))
                UpdateWirelessFeedback(status.LastMessage, status.Working || status.LastSucceeded);
        }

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
            var (head, more) = (state.Step, status?.Issue) switch
            {
                (SetupStep.NoPhone, SetupIssue.Offline) => (Words.SetupOffline, Words.SetupOfflineSub),
                (SetupStep.NoPhone, SetupIssue.Unavailable) => (Words.SetupUnavailable, Words.SetupUnavailableSub),
                (SetupStep.NoPhone, SetupIssue.Error) => (Words.SetupError, Words.SetupErrorSub),
                (SetupStep.NoPhone, _) => (Words.Waits1, Words.Waits1Sub),
                (SetupStep.NotAllowed, SetupIssue.Authorizing) => (Words.SetupAuthorizing, Words.SetupAuthorizingSub),
                (SetupStep.NotAllowed, _) => (Words.Look, Words.LookSub),
                _ => (state.PhoneName ?? "", Words.ReadySub),
            };
            Head(head, more);
            if (status is { Serial.Length: > 0 } && (state.Step == SetupStep.Ready || status.Issue is SetupIssue.Offline or SetupIssue.Unauthorized or SetupIssue.Authorizing or SetupIssue.Unavailable))
            {
                var transport = status.IsWireless ? $"{Words.SetupViaWifi} · {status.Serial}" : Words.SetupViaUsb;
                var label = Wrapped(transport, 11.5, "Ink3");
                label.Margin = new Thickness(0, 6, 0, 0);
                now.Children.Add(label);
            }
            if (state.Step == SetupStep.Ready)
            {
                if (status is { IsWireless: true, OldSecurityPatch: true }) OldPatch();
                Go(Words.SetUp);
            }
            return;
        }

        if (status is { Serial.Length: > 0 })
        {
            var transport = Wrapped(status.IsWireless ? Words.SetupViaWifi : Words.SetupViaUsb, 11.5, "Ink3");
            transport.Margin = new Thickness(0, 0, 0, 8);
            now.Children.Add(transport);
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
            var off = Wrapped(status?.IsWireless == true ? Words.WirelessOff : Words.DebuggingOff, 12, "Ink2");
            off.Margin = new Thickness(0, 6, 0, 0);
            now.Children.Add(off);
            if (status is { IsWireless: true, OldSecurityPatch: true }) OldPatch();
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

    void OldPatch()
    {
        var warning = Wrapped(Words.OldPatch, 12, "Fail");
        warning.Margin = new Thickness(0, 8, 0, 0);
        now.Children.Add(warning);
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
