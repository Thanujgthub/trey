using System.Globalization;
using System.Windows.Automation;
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

static class Ui
{
    /// <summary>Pixels per DIP on the primary screen.</summary>
    public static double Scale = 1.25;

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

    /// <summary>The wheel scrolls sideways and glides to where it was sent. A finger does, too.</summary>
    public static void WheelSideways(ScrollViewer view)
    {
        view.PanningMode = PanningMode.HorizontalOnly;
        double target = 0;
        bool running = false;
        TimeSpan last = default;
        void Tick(object? s, EventArgs a)
        {
            var now = ((RenderingEventArgs)a).RenderingTime;
            double dt = last == default ? 1 / 60.0 : (now - last).TotalSeconds;
            if (dt <= 0) return;
            last = now;
            double at = view.HorizontalOffset, next = at + (target - at) * (1 - Math.Exp(-dt * 18));
            if (Math.Abs(target - next) < 0.6 || !SystemParameters.ClientAreaAnimation)
            {
                next = target;
                running = false;
                CompositionTarget.Rendering -= Tick;
            }
            view.ScrollToHorizontalOffset(next);
        }
        view.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            target = Math.Clamp((running ? target : view.HorizontalOffset) - e.Delta * 1.1, 0, view.ScrollableWidth);
            if (running) return;
            running = true;
            last = default;
            CompositionTarget.Rendering += Tick;
        };
    }
}
