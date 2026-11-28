using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace LinkControl.App.Controls;

/// <summary>Circular gauge: a track ring, a value arc from 12 o'clock, optional inner ring and centred text.</summary>
public sealed class RingGauge : FrameworkElement
{
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface SubFace = new("Segoe UI");

    private static DependencyProperty Reg<T>(string name, T def) =>
        DependencyProperty.Register(name, typeof(T), typeof(RingGauge), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueProperty = Reg(nameof(Value), 0.0);
    public static readonly DependencyProperty MaximumProperty = Reg(nameof(Maximum), 100.0);
    public static readonly DependencyProperty ThicknessProperty = Reg(nameof(Thickness), 8.0);
    public static readonly DependencyProperty FillProperty = Reg<Brush>(nameof(Fill), Theme.Cyan);
    public static readonly DependencyProperty TrackProperty = Reg<Brush>(nameof(Track), Theme.Track);
    public static readonly DependencyProperty TextProperty = Reg<string?>(nameof(Text), null);
    public static readonly DependencyProperty SubTextProperty = Reg<string?>(nameof(SubText), null);
    public static readonly DependencyProperty TextSizeProperty = Reg(nameof(TextSize), 0.0);
    public static readonly DependencyProperty InnerValueProperty = Reg(nameof(InnerValue), double.NaN);
    public static readonly DependencyProperty InnerFillProperty = Reg<Brush>(nameof(InnerFill), Theme.Green);
    public static readonly DependencyProperty DashedProperty = Reg(nameof(Dashed), false);

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string? SubText { get => (string?)GetValue(SubTextProperty); set => SetValue(SubTextProperty, value); }
    /// <summary>0 = automatic (scales with the gauge).</summary>
    public double TextSize { get => (double)GetValue(TextSizeProperty); set => SetValue(TextSizeProperty, value); }
    /// <summary>NaN = no inner ring.</summary>
    public double InnerValue { get => (double)GetValue(InnerValueProperty); set => SetValue(InnerValueProperty, value); }
    public Brush InnerFill { get => (Brush)GetValue(InnerFillProperty); set => SetValue(InnerFillProperty, value); }
    /// <summary>Dashed track, used for "unknown / unavailable".</summary>
    public bool Dashed { get => (bool)GetValue(DashedProperty); set => SetValue(DashedProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        double s = double.IsInfinity(available.Width) ? (double.IsInfinity(available.Height) ? 100 : available.Height) : available.Width;
        if (!double.IsInfinity(available.Height)) s = Math.Min(s, available.Height);
        return new Size(s, s);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double t = Thickness;
        double r = size / 2 - t / 2 - 1;

        var trackPen = new Pen(Track, t);
        if (Dashed) trackPen.DashStyle = new DashStyle([1.2, 0.9], 0);
        dc.DrawEllipse(null, trackPen, c, r, r);
        DrawArc(dc, c, r, t, Fraction(Value), Fill);

        if (!double.IsNaN(InnerValue))
        {
            double it = t * 0.65;
            double ir = r - t / 2 - it / 2 - t * 0.45;
            dc.DrawEllipse(null, new Pen(Track, it), c, ir, ir);
            DrawArc(dc, c, ir, it, Fraction(InnerValue), InnerFill);
        }

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double fs = TextSize > 0 ? TextSize : Math.Max(10, size * 0.2);
        if (!string.IsNullOrEmpty(Text))
        {
            var ft = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, fs, Theme.Text, dpi);
            double y = c.Y - ft.Height / 2 - (string.IsNullOrEmpty(SubText) ? 0 : fs * 0.3);
            dc.DrawText(ft, new Point(c.X - ft.Width / 2, y));
        }
        if (!string.IsNullOrEmpty(SubText))
        {
            var st = new FormattedText(SubText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, SubFace, Math.Max(10, fs * 0.45), Theme.Muted, dpi);
            dc.DrawText(st, new Point(c.X - st.Width / 2, c.Y + fs * 0.42));
        }
    }

    private double Fraction(double v) => Maximum <= 0 || double.IsNaN(v) ? 0 : Math.Clamp(v / Maximum, 0, 1);

    internal static void DrawArc(DrawingContext dc, Point c, double r, double thickness, double fraction, Brush brush)
    {
        if (fraction <= 0.001) return;
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (fraction >= 0.999) { dc.DrawEllipse(null, new Pen(brush, thickness), c, r, r); return; }
        dc.DrawGeometry(null, pen, Arc(c, r, -90, -90 + 360 * fraction));
    }

    internal static Geometry Arc(Point c, double r, double startDeg, double endDeg)
    {
        Point P(double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(startDeg), false, false);
            ctx.ArcTo(P(endDeg), new Size(r, r), 0, endDeg - startDeg > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }
}
