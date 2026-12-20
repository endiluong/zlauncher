using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZWidgets;

/// <summary>
/// One or two nested progress rings (percent, clockwise from 12 o'clock) on the same faint track as the bars.
/// A new value glides in instead of jumping. Nothing is redrawn between changes, so a steady value costs nothing.
/// </summary>
public sealed class Rings : FrameworkElement
{
    static readonly Duration Glide = TimeSpan.FromMilliseconds(400);
    static readonly Color TrackColor = Color.FromArgb(0x1F, 255, 255, 255);

    public Rings() { IsHitTestVisible = false; }

    public double Thickness { get; set; } = 9;
    public double Gap { get; set; } = 4;
    public Color OuterStroke { get; set; } = Colors.White;
    /// <summary>Leave transparent for a single ring.</summary>
    public Color InnerStroke { get; set; } = Colors.Transparent;

    /// <summary>With a centre text: the upper value is the outer ring's percentage, and counts along with the ring.</summary>
    public bool ShowPercent { get; set; }
    /// <summary>Colour of the upper / lower value, e.g. its ring's colour.</summary>
    public Color TopColor { get; set; } = Color.FromArgb(0xF5, 255, 255, 255);
    public Color BottomColor { get; set; } = Color.FromArgb(0xF5, 255, 255, 255);

    (string Value, string Unit)? _top, _bottom;

    /// <summary>Two values in the middle with a thin line between them. The upper one is ignored with <see cref="ShowPercent"/>.</summary>
    public void SetCentre((string Value, string Unit) top, (string Value, string Unit) bottom)
    {
        if (_top == top && _bottom == bottom) return;
        (_top, _bottom) = (top, bottom);
        InvalidateVisual();
    }

    static readonly DependencyProperty OuterProperty = DependencyProperty.Register("Outer", typeof(double), typeof(Rings),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty InnerProperty = DependencyProperty.Register("Inner", typeof(double), typeof(Rings),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    double _outer, _inner;
    bool _known;
    Pen? _track, _outerPen, _innerPen;

    /// <summary>Percent, 0-100. Null draws the track only.</summary>
    public void SetValues(double? outer, double? inner = null)
    {
        if (_known != outer.HasValue) { _known = outer.HasValue; InvalidateVisual(); } // "--" <-> number
        Move(OuterProperty, ref _outer, outer);
        Move(InnerProperty, ref _inner, inner);
    }

    void Move(DependencyProperty property, ref double target, double? value)
    {
        double to = Math.Round(Math.Clamp(value ?? 0, 0, 100)); // less than 1% isn't visible: don't redraw for it
        if (to == target) return;
        target = to;
        if (!IsVisible || !SystemParameters.ClientAreaAnimation) // "Animation effects" off in Windows
        {
            BeginAnimation(property, null);
            SetValue(property, to);
            return;
        }
        // Starts from wherever the ring is now, also halfway through an earlier glide.
        var glide = new DoubleAnimation(to, Glide) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Timeline.SetDesiredFrameRate(glide, 30);
        glide.Freeze();
        BeginAnimation(property, glide);
    }

    protected override void OnRender(DrawingContext dc)
    {
        _track ??= MakePen(TrackColor);
        _outerPen ??= MakePen(OuterStroke);
        _innerPen ??= MakePen(InnerStroke);
        double r = (Math.Min(ActualWidth, ActualHeight) - Thickness) / 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        DrawRing(dc, center, r, (double)GetValue(OuterProperty), _outerPen);
        if (InnerStroke.A > 0) DrawRing(dc, center, r - Thickness - Gap, (double)GetValue(InnerProperty), _innerPen);
        if (_bottom is not { } bottom || _top is not { } top) return;

        if (ShowPercent) top = (_known ? ((double)GetValue(OuterProperty)).ToString("0") : "--", "%");
        DrawText(dc, top, TopColor, center.X, center.Y - 11);
        DrawText(dc, bottom, BottomColor, center.X, center.Y + 11);
        double y = Math.Round(center.Y) + 0.5;
        dc.DrawLine(LinePen, new Point(center.X - 20, y), new Point(center.X + 20, y));
    }

    void DrawText(DrawingContext dc, (string Value, string Unit) part, Color color, double x, double y)
    {
        var face = new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var text = new FormattedText(part.Value + part.Unit, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 14, Frozen(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (part.Unit.Length > 0)
        {
            text.SetFontSize(9, part.Value.Length, part.Unit.Length);
            text.SetForegroundBrush(UnitBrush, part.Value.Length, part.Unit.Length);
        }
        dc.DrawText(text, new Point(x - text.Width / 2, y - text.Height / 2));
    }

    static readonly Brush UnitBrush = Frozen(Color.FromArgb(0x8C, 255, 255, 255));
    static readonly Pen LinePen = FrozenPen();
    static Pen FrozenPen() { var pen = new Pen(Frozen(Color.FromArgb(0x33, 255, 255, 255)), 1); pen.Freeze(); return pen; }
    static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    void DrawRing(DrawingContext dc, Point c, double r, double percent, Pen pen)
    {
        if (r <= 0) return;
        dc.DrawEllipse(null, _track, c, r, r);
        double part = Math.Clamp(percent / 100, 0, 1);
        if (part < 0.002) return;
        if (part >= 0.999) { dc.DrawEllipse(null, pen, c, r, r); return; } // an arc can't close on itself

        double angle = part * 2 * Math.PI;
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(new Point(c.X, c.Y - r), false, false);
            g.ArcTo(new Point(c.X + r * Math.Sin(angle), c.Y - r * Math.Cos(angle)), new Size(r, r), 0, part > 0.5, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        dc.DrawGeometry(null, pen, arc);
    }

    Pen MakePen(Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }
}
