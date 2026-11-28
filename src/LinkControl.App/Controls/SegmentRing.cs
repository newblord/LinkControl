using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace LinkControl.App.Controls;

public sealed record RingSegment(Brush Fill, string? Label = null, object? Tag = null);

/// <summary>
/// A ring split into clickable segments. Used as the colour wheel (every segment coloured)
/// and the profile selector (unselected segments use the track colour, labels drawn outside).
/// </summary>
public sealed class SegmentRing : FrameworkElement
{
    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private IReadOnlyList<RingSegment> _segments = [];
    private int _selected = -1;
    private int _hover = -1;

    public double Thickness { get; set; } = 22;
    public double GapDegrees { get; set; } = 3;
    /// <summary>When true, unselected segments draw in the track colour (selector look).</summary>
    public bool TrackUnselected { get; set; }
    public bool ShowLabels { get; set; }
    public Brush? CenterFill { get; set; }
    public string? CenterText { get; set; }
    public string? CenterSubText { get; set; }

    public event Action<int>? SegmentClicked;

    public SegmentRing() { Cursor = Cursors.Hand; }

    public IReadOnlyList<RingSegment> Segments
    {
        get => _segments;
        set { _segments = value; InvalidateVisual(); }
    }

    public int SelectedIndex
    {
        get => _selected;
        set { _selected = value; InvalidateVisual(); }
    }

    public void Refresh() => InvalidateVisual();

    private double LabelPad => ShowLabels ? 34 : 0;
    private (Point C, double R) Geometry()
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        return (new Point(ActualWidth / 2, ActualHeight / 2), size / 2 - Thickness / 2 - 4 - LabelPad);
    }

    protected override Size MeasureOverride(Size available)
    {
        double s = double.IsInfinity(available.Width) ? 220 : available.Width;
        if (!double.IsInfinity(available.Height)) s = Math.Min(s, available.Height);
        return new Size(s, s);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        int n = _segments.Count;
        if (n == 0) return;
        var (c, r) = Geometry();
        if (r <= 0) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double span = 360.0 / n;

        for (int i = 0; i < n; i++)
        {
            double a0 = -90 + i * span + GapDegrees / 2;
            double a1 = -90 + (i + 1) * span - GapDegrees / 2;
            bool sel = i == _selected;
            Brush b = TrackUnselected && !sel ? (i == _hover ? Theme.TrackHover : Theme.Track) : _segments[i].Fill;
            double t = sel && !TrackUnselected ? Thickness + 6 : Thickness;
            if (!TrackUnselected && i == _hover && !sel) t = Thickness + 3;
            var pen = new Pen(b, t);
            dc.DrawGeometry(null, pen, n == 1 ? new EllipseGeometry(c, r, r) : RingGauge.Arc(c, r, a0, a1));

            if (sel && !TrackUnselected)
            {
                double mid = (a0 + a1) / 2 * Math.PI / 180;
                var p = new Point(c.X + r * Math.Cos(mid), c.Y + r * Math.Sin(mid));
                dc.DrawEllipse(null, new Pen(Brushes.White, 2.5), p, 7, 7);
            }

            if (ShowLabels && _segments[i].Label is { } label)
            {
                double mid = (a0 + a1) / 2 * Math.PI / 180;
                double lr = r + Thickness / 2 + 16;
                var ft = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    sel ? Bold : Face, 12, sel ? Theme.Text : Theme.Muted, dpi);
                dc.DrawText(ft, new Point(c.X + lr * Math.Cos(mid) - ft.Width / 2, c.Y + lr * Math.Sin(mid) - ft.Height / 2));
            }
        }

        double inner = r - Thickness / 2 - 10;
        if (CenterFill is not null && inner > 4) dc.DrawEllipse(CenterFill, null, c, inner, inner);
        if (!string.IsNullOrEmpty(CenterText))
        {
            var ft = new FormattedText(CenterText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Bold,
                Math.Max(12, r * 0.2), CenterFill is null ? Theme.Text : ContrastText(CenterFill), dpi);
            ft.MaxTextWidth = Math.Max(10, inner * 1.8);
            ft.TextAlignment = TextAlignment.Center;
            dc.DrawText(ft, new Point(c.X - ft.MaxTextWidth / 2, c.Y - ft.Height / 2 - (CenterSubText is null ? 0 : 7)));
        }
        if (!string.IsNullOrEmpty(CenterSubText))
        {
            var st = new FormattedText(CenterSubText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 11, Theme.Muted, dpi);
            dc.DrawText(st, new Point(c.X - st.Width / 2, c.Y + Math.Max(12, r * 0.2) * 0.45));
        }
    }

    private static Brush ContrastText(Brush b) =>
        b is SolidColorBrush s && (0.299 * s.Color.R + 0.587 * s.Color.G + 0.114 * s.Color.B) > 150 ? Theme.Bg : Brushes.White;

    private int HitTest(Point p)
    {
        var (c, r) = Geometry();
        double dx = p.X - c.X, dy = p.Y - c.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (Math.Abs(dist - r) > Thickness / 2 + 6 || _segments.Count == 0) return -1;
        double deg = (Math.Atan2(dy, dx) * 180 / Math.PI + 90 + 360) % 360;
        return (int)(deg / (360.0 / _segments.Count)) % _segments.Count;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTest(e.GetPosition(this));
        if (h != _hover) { _hover = h; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e) { _hover = -1; InvalidateVisual(); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        int i = HitTest(e.GetPosition(this));
        if (i >= 0) SegmentClicked?.Invoke(i);
    }
}
