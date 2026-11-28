using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LinkControl.Core.Profiles;

namespace LinkControl.App;

/// <summary>
/// Temperature (x) -> duty % (y) curve. Drag points to move, double-click empty space to add,
/// right-click a point to remove (minimum two points).
/// </summary>
public sealed class CurveEditor : FrameworkElement
{
    private const double PadL = 40, PadR = 14, PadT = 12, PadB = 28, HitRadius = 9;
    private static readonly Brush GridBrush = new SolidColorBrush(Color.FromRgb(0x22, 0x30, 0x3C));
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(0x7D, 0x8B, 0x99));
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0x2E, 0xC5, 0xFF));
    private static readonly Brush Live = new SolidColorBrush(Color.FromRgb(0xFF, 0xB1, 0x3B));
    private static readonly Brush Fill = new SolidColorBrush(Color.FromArgb(0x28, 0x2E, 0xC5, 0xFF));
    private static readonly Typeface Face = new("Segoe UI");

    private CurvePoint? _drag;
    private CoolingSettings? _settings;

    public double MinTemp { get; set; } = 20;
    public double MaxTemp { get; set; } = 70;
    public int MinDuty { get; set; }
    public double? CurrentTemp { get; private set; }

    public event Action? Changed;

    public CoolingSettings? Settings
    {
        get => _settings;
        set { _settings = value; InvalidateVisual(); }
    }

    public void SetLive(double? temp)
    {
        CurrentTemp = temp;
        InvalidateVisual();
    }

    public CurveEditor()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Cross;
    }

    private Rect Plot => new(PadL, PadT, Math.Max(1, ActualWidth - PadL - PadR), Math.Max(1, ActualHeight - PadT - PadB));
    private Point ToScreen(double t, double d) =>
        new(Plot.Left + (t - MinTemp) / (MaxTemp - MinTemp) * Plot.Width, Plot.Bottom - d / 100.0 * Plot.Height);
    private (double T, int D) FromScreen(Point p) =>
        (Math.Round(MinTemp + (p.X - Plot.Left) / Plot.Width * (MaxTemp - MinTemp)),
         (int)Math.Round(Math.Clamp((Plot.Bottom - p.Y) / Plot.Height * 100, MinDuty, 100)));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        var plot = Plot;
        var gridPen = new Pen(GridBrush, 1);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        for (int d = 0; d <= 100; d += 20)
        {
            var y = ToScreen(MinTemp, d).Y;
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            Label(dc, $"{d}%", new Point(4, y - 8), dpi);
        }
        for (double t = Math.Ceiling(MinTemp / 10) * 10; t <= MaxTemp; t += 10)
        {
            var x = ToScreen(t, 0).X;
            dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            Label(dc, $"{t:0}°", new Point(x - 8, plot.Bottom + 6), dpi);
        }

        if (_settings is null || _settings.Points.Count == 0) return;
        var pts = _settings.Points.OrderBy(p => p.Temp).ToList();

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(ToScreen(MinTemp, 0), true, true);
            g.LineTo(ToScreen(MinTemp, pts[0].Duty), false, false);
            foreach (var p in pts) g.LineTo(ToScreen(p.Temp, p.Duty), false, false);
            g.LineTo(ToScreen(MaxTemp, pts[^1].Duty), false, false);
            g.LineTo(ToScreen(MaxTemp, 0), false, false);
        }
        dc.DrawGeometry(Fill, null, geo);

        var linePen = new Pen(Accent, 2);
        var prev = ToScreen(MinTemp, pts[0].Duty);
        foreach (var p in pts)
        {
            var s = ToScreen(p.Temp, p.Duty);
            dc.DrawLine(linePen, prev, s);
            prev = s;
        }
        dc.DrawLine(linePen, prev, ToScreen(MaxTemp, pts[^1].Duty));

        foreach (var p in pts)
        {
            var s = ToScreen(p.Temp, p.Duty);
            dc.DrawEllipse(p == _drag ? Live : Accent, new Pen(Brushes.White, 1.5), s, 6, 6);
            if (p == _drag) Label(dc, $"{p.Temp:0}°C → {p.Duty}%", new Point(s.X + 10, s.Y - 20), dpi, Brushes.White);
        }

        if (CurrentTemp is { } ct && ct >= MinTemp && ct <= MaxTemp)
        {
            int duty = _settings.Evaluate(ct);
            var s = ToScreen(ct, duty);
            dc.DrawLine(new Pen(Live, 1) { DashStyle = DashStyles.Dash }, new Point(s.X, plot.Top), new Point(s.X, plot.Bottom));
            dc.DrawEllipse(Live, null, s, 4, 4);
            Label(dc, $"now {ct:0.0}°C · {duty}%", new Point(Math.Min(s.X + 6, plot.Right - 110), plot.Top + 2), dpi, Live);
        }
    }

    private static void Label(DrawingContext dc, string text, Point at, double dpi, Brush? brush = null) =>
        dc.DrawText(new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 11, brush ?? TextBrush, dpi), at);

    private CurvePoint? Hit(Point pos) =>
        _settings?.Points.FirstOrDefault(p => (ToScreen(p.Temp, p.Duty) - pos).Length <= HitRadius);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_settings is null) return;
        Focus();
        var pos = e.GetPosition(this);
        _drag = Hit(pos);
        if (_drag is null && e.ClickCount == 2 && Plot.Contains(pos))
        {
            var (t, d) = FromScreen(pos);
            _drag = new CurvePoint(t, d);
            _settings.Points.Add(_drag);
            _settings.Points.Sort((a, b) => a.Temp.CompareTo(b.Temp));
            Changed?.Invoke();
        }
        if (_drag is not null) CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag is null || _settings is null) return;
        var (t, d) = FromScreen(e.GetPosition(this));
        var sorted = _settings.Points.OrderBy(p => p.Temp).ToList();
        int i = sorted.IndexOf(_drag);
        double lo = i > 0 ? sorted[i - 1].Temp + 1 : MinTemp;
        double hi = i < sorted.Count - 1 ? sorted[i + 1].Temp - 1 : MaxTemp;
        _drag.Temp = Math.Clamp(t, lo, hi);
        _drag.Duty = d;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;
        ReleaseMouseCapture();
        InvalidateVisual();
        Changed?.Invoke();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (_settings is null || _settings.Points.Count <= 2) return;
        var hit = Hit(e.GetPosition(this));
        if (hit is null) return;
        _settings.Points.Remove(hit);
        InvalidateVisual();
        Changed?.Invoke();
    }
}
