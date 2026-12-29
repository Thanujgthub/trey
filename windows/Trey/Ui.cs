using System.Globalization;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Trey;

/// <summary>A Lucide icon from Assets/Icons.xaml, stroked on its 24 grid, in the inherited text colour.</summary>
public sealed class Icon : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(Icon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BrushProperty = TextElement.ForegroundProperty.AddOwner(typeof(Icon), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

    public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public Brush Brush { get => (Brush)GetValue(BrushProperty); set => SetValue(BrushProperty, value); }
    public double Size { get => Width; set => Width = Height = value; }

    public Icon() { Size = 16; IsHitTestVisible = false; }

    protected override void OnRender(DrawingContext dc)
    {
        if (Data is null) return;
        var pen = new Pen(Brush, 1.75) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.PushTransform(new ScaleTransform(Width / 24, Height / 24));
        dc.DrawGeometry(null, pen, Data);
        dc.Pop();
    }
}

/// <summary>The logo. It is the connection light: the phone's link is live while it is on. Height decides the size.</summary>
public sealed class Mark : FrameworkElement
{
    public static readonly DependencyProperty OnProperty = DependencyProperty.Register(nameof(On), typeof(bool), typeof(Mark), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));
    public bool On { get => (bool)GetValue(OnProperty); set => SetValue(OnProperty, value); }

    // The two outlines sit on a 96 grid; the mark itself covers x 14 to 82, y 16 to 83.
    protected override Size MeasureOverride(Size room) => new(Height * 68 / 67, Height);

    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new ScaleTransform(Height / 67, Height / 67));
        dc.PushTransform(new TranslateTransform(-14, -16));
        dc.DrawGeometry(Ui.Brush("Ink"), null, Ui.Res<Geometry>("Logo.Bar"));
        dc.DrawGeometry(Ui.Brush(On ? "Live" : "Ink3"), null, Ui.Res<Geometry>("Logo.Phone"));
        dc.Pop();
        dc.Pop();
    }
}

static class Ui
{
    /// <summary>Pixels per DIP on the primary screen.</summary>
    public static double Scale = 1.25;

    /// <summary>The same where this is shown: the window can be on another screen than the bar.</summary>
    public static double ScaleAt(Visual where) => VisualTreeHelper.GetDpi(where).DpiScaleX * (Application.Current.Resources["Zoom"] is ScaleTransform zoom ? zoom.ScaleX : 1);

    public static T Res<T>(string key) => (T)Application.Current.FindResource(key);
    public static Brush Brush(string key) => Res<Brush>(key);
    public static Icon Icon(string name, double size = 16) => new() { Data = Res<Geometry>("Icon." + name), Size = size };

    public static TextBlock Text(string text, double size, FontWeight weight, string brush = "Ink") => new()
    {
        Text = text, FontSize = size, FontWeight = weight, Foreground = Brush(brush), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
    };

    /// <summary>A file name too long for a title: its first 16 characters, or as many as fit, and the last 10, where the ending is.</summary>
    public static string Middle(string name, double width)
    {
        var face = new Typeface(Res<FontFamily>("Font"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        // A unit less, because layout rounds to whole pixels.
        bool Fits(string s) => new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 12.5, Brushes.White, Scale).Width < width - 1;
        if (Fits(name)) return name;
        // An emoji or an Indian syllable is several characters: only whole ones are cut off. .NET parts syllables after a virama (4D in each of their blocks).
        var at = StringInfo.ParseCombiningCharacters(name).Where(i => i == 0 || name[i - 1] is < '\u0900' or > '\u0D7F' || (name[i - 1] & 0x7F) != 0x4D).ToArray();
        for (int head = Math.Min(16, at.Length - 11); head > 0; head--)
        {
            var cut = name[..at[head]].TrimEnd() + "…" + name[at[^10]..].TrimStart();
            if (Fits(cut)) return cut;
        }
        return name;
    }

    /// <summary>Decoded at exactly the pixels shown: the short side fills a square of that size. Null when it is no picture.</summary>
    public static BitmapSource? Picture(byte[] bytes, double pixels)
    {
        try
        {
            var frame = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = new MemoryStream(bytes);
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (frame.PixelWidth > frame.PixelHeight) image.DecodePixelHeight = (int)Math.Ceiling(pixels);
            else image.DecodePixelWidth = (int)Math.Ceiling(pixels);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or IOException or ArgumentException or FileFormatException or System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>Screen reader name, and the tooltip when the control has only an icon.</summary>
    public static void Name(FrameworkElement e, string name, bool tip = false)
    {
        AutomationProperties.SetName(e, name);
        if (tip) e.ToolTip = name;
    }

    /// <summary>Read out by a screen reader: what is said for a moment never has the keyboard.</summary>
    public static void Tell(Window? window, string text)
    {
        if (window is null || !AutomationPeer.ListenerExists(AutomationEvents.Notification)) return;
        UIElementAutomationPeer.CreatePeerForElement(window).RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.All, text, "Trey");
    }

    public static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>Left button held and moved 4 px. The button still has the mouse, so the handler can tell if it is still down.</summary>
    public static void Draggable(FrameworkElement e, Action drag)
    {
        Point? from = null;
        e.PreviewMouseLeftButtonDown += (_, a) => from = a.GetPosition(e);
        e.PreviewMouseLeftButtonUp += (_, _) => from = null;
        e.PreviewMouseMove += (_, a) =>
        {
            if (from is not Point p || a.LeftButton != MouseButtonState.Pressed || (a.GetPosition(e) - p).Length < 4) return;
            from = null;
            drag();
        };
    }

    /// <summary>The wheel glides to where it was sent, sideways or upright. A finger scrolls, too.</summary>
    public static void Wheel(ScrollViewer view, bool upright = false)
    {
        view.PanningMode = upright ? PanningMode.VerticalOnly : PanningMode.HorizontalOnly;
        double target = 0;
        bool running = false;
        TimeSpan last = default;
        double was = 0;
        int still = 0;
        double At() => upright ? view.VerticalOffset : view.HorizontalOffset;
        void Stop()
        {
            running = false;
            CompositionTarget.Rendering -= Tick;
        }
        void Tick(object? s, EventArgs a)
        {
            var now = ((RenderingEventArgs)a).RenderingTime;
            double dt = last == default ? 1 / 60.0 : (now - last).TotalSeconds;
            if (dt <= 0) return;
            last = now;
            // What it holds may have become shorter on the way.
            target = Math.Clamp(target, 0, upright ? view.ScrollableHeight : view.ScrollableWidth);
            double at = At();
            // Layout can hold it where it is; then it would run for ever.
            still = at == was ? still + 1 : 0;
            was = at;
            double next = at + (target - at) * (1 - Math.Exp(-dt * 18));
            if (Math.Abs(target - next) < 0.6 || still > 5 || !SystemParameters.ClientAreaAnimation)
            {
                next = target;
                Stop();
            }
            // Upright, the photos stay on whole pixels.
            double pixels = ScaleAt(view);
            if (upright) view.ScrollToVerticalOffset(Math.Round(next * pixels) / pixels);
            else view.ScrollToHorizontalOffset(next);
        }
        // Rendering is for the whole app: a view that is gone must not stay on it.
        view.Unloaded += (_, _) => Stop();
        view.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            if (upright && IslandWindow.GoingSideways) return;
            target = Math.Clamp((running ? target : At()) - e.Delta * 1.1, 0, upright ? view.ScrollableHeight : view.ScrollableWidth);
            if (running) return;
            running = true;
            last = default;
            still = 0;
            CompositionTarget.Rendering += Tick;
        };
    }
}
