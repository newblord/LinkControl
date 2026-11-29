using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LinkControl.Core.Power;

namespace LinkControl.App.Controls;

/// <summary>
/// PSU power over time: output (filled, amber) and from the wall (line). Hover to read a point.
/// </summary>
public sealed class PowerChart : FrameworkElement
{
    private const double PadL = 48, PadR = 12, PadT = 10, PadB = 24;
    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Brush GridBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0x30, 0x3C)));
    private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x7D, 0x8B, 0x99)));
    private static readonly Brush OutBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xB1, 0x3B)));
    private static readonly Brush OutFill = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xB1, 0x3B)));
    private static readonly Brush WallBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE6, 0xED, 0xF3)));
    private static readonly Brush TipBg = Freeze(new SolidColorBrush(Color.FromArgb(0xE8, 0x0D, 0x11, 0x15)));
    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    private IReadOnlyList<PowerSample> _samples = [];
    private TimeSpan _window = TimeSpan.FromMinutes(10);
    private DateTime _now = DateTime.Now;
    private Point? _hover;

    public PowerChart() { ClipToBounds = true; }

    public void SetData(IReadOnlyList<PowerSample> samples, TimeSpan window, DateTime now)
    {
        _samples = samples;
        _window = window;
        _now = now;
        InvalidateVisual();
    }

    private Rect Plot => new(PadL, PadT, Math.Max(1, ActualWidth - PadL - PadR), Math.Max(1, ActualHeight - PadT - PadB));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var plot = Plot;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var gridPen = new Pen(GridBrush, 1);

        double peak = _samples.Count == 0 ? 100 : _samples.Max(s => Math.Max(s.OutputWatts, s.WallWatts ?? 0));
        double step = NiceStep(peak / 4);
        double top = Math.Max(step, Math.Ceiling(peak * 1.1 / step) * step);

        for (double w = 0; w <= top + 0.1; w += step)
        {
            double y = plot.Bottom - w / top * plot.Height;
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            Label(dc, $"{w:0} W", new Point(4, y - 8), dpi, TextBrush);
        }
        int minutes = (int)_window.TotalMinutes;
        int tick = minutes <= 10 ? 2 : minutes <= 30 ? 5 : 10;
        for (int m = 0; m <= minutes; m += tick)
        {
            double x = plot.Right - m / _window.TotalMinutes * plot.Width;
            dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var text = m == 0 ? "now" : $"-{m} min";
            Label(dc, text, new Point(Math.Max(plot.Left, x - (m == 0 ? 22 : 18)), plot.Bottom + 5), dpi, TextBrush);
        }

        if (_samples.Count < 2)
        {
            Label(dc, "Collecting readings…", new Point(plot.Left + 10, plot.Top + 10), dpi, TextBrush);
            return;
        }

        Point At(DateTime t, double w) => new(plot.Right - (_now - t).TotalSeconds / _window.TotalSeconds * plot.Width, plot.Bottom - w / top * plot.Height);

        // Output: filled area plus line.
        var area = new StreamGeometry();
        using (var g = area.Open())
        {
            g.BeginFigure(new Point(At(_samples[0].Time, 0).X, plot.Bottom), true, true);
            foreach (var s in _samples) g.LineTo(At(s.Time, s.OutputWatts), true, false);
            g.LineTo(new Point(At(_samples[^1].Time, 0).X, plot.Bottom), true, false);
        }
        area.Freeze();
        dc.DrawGeometry(OutFill, null, area);
        Polyline(dc, _samples.Select(s => At(s.Time, s.OutputWatts)), new Pen(OutBrush, 1.6));

        // From the wall (only some PSUs report it; HXi estimates it from efficiency).
        var wall = _samples.Where(s => s.WallWatts is not null).Select(s => At(s.Time, s.WallWatts!.Value)).ToList();
        if (wall.Count > 1) Polyline(dc, wall, new Pen(WallBrush, 1.2) { DashStyle = new DashStyle([3, 2], 0) });

        if (_hover is { } h && plot.Contains(h))
        {
            var when = _now - TimeSpan.FromSeconds((plot.Right - h.X) / plot.Width * _window.TotalSeconds);
            var near = _samples.MinBy(s => Math.Abs((s.Time - when).TotalSeconds));
            var p = At(near.Time, near.OutputWatts);
            dc.DrawLine(new Pen(TextBrush, 1) { DashStyle = DashStyles.Dash }, new Point(p.X, plot.Top), new Point(p.X, plot.Bottom));
            dc.DrawEllipse(OutBrush, null, p, 4, 4);
            var ago = _now - near.Time;
            string text = $"{near.OutputWatts:0} W out" + (near.WallWatts is { } ww ? $" · {ww:0} W from wall" : "")
                          + (ago.TotalSeconds < 5 ? " · now" : $" · {(ago.TotalMinutes >= 1 ? $"{(int)ago.TotalMinutes} min " : "")}{ago.Seconds} s ago");
            var ft = Text(text, dpi, WallBrush);
            double lx = p.X + 10 + ft.Width > plot.Right ? p.X - 10 - ft.Width : p.X + 10;
            dc.DrawRoundedRectangle(TipBg, null, new Rect(lx - 5, plot.Top + 4, ft.Width + 10, ft.Height + 6), 4, 4);
            dc.DrawText(ft, new Point(lx, plot.Top + 7));
        }
    }

    private static void Polyline(DrawingContext dc, IEnumerable<Point> points, Pen pen)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            bool first = true;
            foreach (var p in points)
            {
                if (first) { g.BeginFigure(p, false, false); first = false; }
                else g.LineTo(p, true, true);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private static double NiceStep(double raw)
    {
        if (raw <= 0) return 25;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double n = raw / mag;
        return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 2.5 ? 2.5 : n <= 5 ? 5 : 10) * mag;
    }

    private static FormattedText Text(string text, double dpi, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 11, brush, dpi);

    private static void Label(DrawingContext dc, string text, Point at, double dpi, Brush brush) => dc.DrawText(Text(text, dpi, brush), at);

    protected override void OnMouseMove(MouseEventArgs e) { _hover = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { _hover = null; InvalidateVisual(); }
}
