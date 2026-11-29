using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LinkControl.Core.Engine;

namespace LinkControl.App.Controls;

/// <summary>
/// Temperature (line, left axis in °C) and load (filled, right axis 0–100%) over time. Hover to read a point.
/// </summary>
public sealed class TempLoadChart : FrameworkElement
{
    private const double PadL = 38, PadR = 38, PadT = 8, PadB = 20;
    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Brush GridBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0x30, 0x3C)));
    private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x7D, 0x8B, 0x99)));
    private static readonly Brush TempBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x2E, 0xC5, 0xFF)));
    private static readonly Brush LoadBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x7C, 0xE3, 0x8B)));
    private static readonly Brush LoadFill = Freeze(new SolidColorBrush(Color.FromArgb(0x2C, 0x7C, 0xE3, 0x8B)));
    private static readonly Brush TipText = Freeze(new SolidColorBrush(Color.FromRgb(0xE6, 0xED, 0xF3)));
    private static readonly Brush TipBg = Freeze(new SolidColorBrush(Color.FromArgb(0xE8, 0x0D, 0x11, 0x15)));
    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    private IReadOnlyList<TempLoadPoint> _points = [];
    private TimeSpan _window = TimeSpan.FromMinutes(10);
    private DateTime _now = DateTime.Now;
    private Point? _hover;

    public TempLoadChart() { ClipToBounds = true; }

    public void SetData(IReadOnlyList<TempLoadPoint> points, TimeSpan window, DateTime now)
    {
        _points = points;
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

        // Temperature axis: 20 °C up to the next 10 above the hottest reading (at least 60).
        var temps = _points.Select(p => p.Temp).OfType<double>().ToList();
        double tMax = Math.Max(60, Math.Ceiling(((temps.Count > 0 ? temps.Max() : 0) + 5) / 10) * 10);
        const double tMin = 20;
        for (int i = 0; i <= 4; i++)
        {
            double y = plot.Bottom - i / 4.0 * plot.Height;
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            Label(dc, $"{tMin + (tMax - tMin) * i / 4:0}°", new Point(4, y - 8), dpi, TempBrush);
            Label(dc, $"{i * 25}%", new Point(plot.Right + 4, y - 8), dpi, LoadBrush);
        }
        int minutes = (int)_window.TotalMinutes;
        int tick = minutes <= 10 ? 2 : minutes <= 30 ? 5 : 10;
        for (int m = 0; m <= minutes; m += tick)
        {
            double x = plot.Right - m / _window.TotalMinutes * plot.Width;
            dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            Label(dc, m == 0 ? "now" : $"-{m} min", new Point(Math.Max(plot.Left, x - (m == 0 ? 22 : 18)), plot.Bottom + 3), dpi, TextBrush);
        }
        if (_points.Count < 2)
        {
            Label(dc, "Collecting readings…", new Point(plot.Left + 10, plot.Top + 8), dpi, TextBrush);
            return;
        }

        double X(DateTime t) => plot.Right - (_now - t).TotalSeconds / _window.TotalSeconds * plot.Width;
        double YLoad(double l) => plot.Bottom - Math.Clamp(l, 0, 100) / 100 * plot.Height;
        double YTemp(double t) => plot.Bottom - Math.Clamp((t - tMin) / (tMax - tMin), 0, 1) * plot.Height;

        var loads = _points.Where(p => p.Load is not null).ToList();
        if (loads.Count > 1)
        {
            var area = new StreamGeometry();
            using (var g = area.Open())
            {
                g.BeginFigure(new Point(X(loads[0].Time), plot.Bottom), true, true);
                foreach (var p in loads) g.LineTo(new Point(X(p.Time), YLoad(p.Load!.Value)), true, false);
                g.LineTo(new Point(X(loads[^1].Time), plot.Bottom), true, false);
            }
            area.Freeze();
            dc.DrawGeometry(LoadFill, null, area);
            Polyline(dc, loads.Select(p => new Point(X(p.Time), YLoad(p.Load!.Value))), new Pen(LoadBrush, 1.2));
        }
        var withTemp = _points.Where(p => p.Temp is not null).ToList();
        if (withTemp.Count > 1) Polyline(dc, withTemp.Select(p => new Point(X(p.Time), YTemp(p.Temp!.Value))), new Pen(TempBrush, 1.8));

        if (_hover is { } h && plot.Contains(h))
        {
            var when = _now - TimeSpan.FromSeconds((plot.Right - h.X) / plot.Width * _window.TotalSeconds);
            var near = _points.MinBy(p => Math.Abs((p.Time - when).TotalSeconds));
            double x = X(near.Time);
            dc.DrawLine(new Pen(TextBrush, 1) { DashStyle = DashStyles.Dash }, new Point(x, plot.Top), new Point(x, plot.Bottom));
            if (near.Temp is { } t) dc.DrawEllipse(TempBrush, null, new Point(x, YTemp(t)), 3.5, 3.5);
            if (near.Load is { } l) dc.DrawEllipse(LoadBrush, null, new Point(x, YLoad(l)), 3.5, 3.5);
            var ago = _now - near.Time;
            string text = string.Join(" · ", new[]
            {
                near.Temp is { } t2 ? $"{t2:0.0} °C" : null,
                near.Load is { } l2 ? $"{l2:0}% load" : null,
                ago.TotalSeconds < 5 ? "now" : $"{(ago.TotalMinutes >= 1 ? $"{(int)ago.TotalMinutes} min " : "")}{ago.Seconds} s ago",
            }.Where(x2 => x2 is not null));
            var ft = Text(text, dpi, TipText);
            double lx = x + 10 + ft.Width > plot.Right ? x - 10 - ft.Width : x + 10;
            dc.DrawRoundedRectangle(TipBg, null, new Rect(lx - 5, plot.Top + 2, ft.Width + 10, ft.Height + 6), 4, 4);
            dc.DrawText(ft, new Point(lx, plot.Top + 5));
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

    private static FormattedText Text(string text, double dpi, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 11, brush, dpi);

    private static void Label(DrawingContext dc, string text, Point at, double dpi, Brush brush) => dc.DrawText(Text(text, dpi, brush), at);

    protected override void OnMouseMove(MouseEventArgs e) { _hover = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { _hover = null; InvalidateVisual(); }
}
