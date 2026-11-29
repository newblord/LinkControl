using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LinkControl.App.Controls;
using LinkControl.Core.Devices.Lcd;
using LinkControl.Core.Diagnostics;
using LinkControl.Core.Engine;
using LinkControl.Core.Profiles;

namespace LinkControl.App;

/// <summary>
/// Drives iCUE LINK LCD screens: renders a 480x480 gauge once a second from the latest readings and sends it as JPEG.
/// Runs on its own STA thread (WPF rendering). The last frame is kept for the preview in Settings, so the look can
/// be checked without a screen.
/// </summary>
public sealed class LcdService : IDisposable
{
    private readonly App _app;
    private readonly Dictionary<string, LinkLcd> _screens = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;
    private (LcdMode Mode, int Brightness, int Rotation)? _applied;

    public LcdService(App app)
    {
        _app = app;
        _thread = new Thread(Loop) { IsBackground = true, Name = "LCD" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    public event Action<BitmapSource>? FrameRendered;
    public IReadOnlyList<string> Connected { get { lock (_screens) return _screens.Values.Select(s => s.Name).ToList(); } }

    public void Start() => _thread.Start();

    private void Loop()
    {
        var ct = _cts.Token;
        DateTime nextScan = DateTime.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (DateTime.UtcNow >= nextScan && !_app.IsDemo) { Scan(); nextScan = DateTime.UtcNow.AddSeconds(10); }
                var s = _app.Settings;
                ApplyDisplaySettings(s);
                var frame = Render(_app.Engine.Latest, s.LcdMode);
                FrameRendered?.Invoke(frame);
                if (s.LcdMode != LcdMode.Off) Send(Jpeg(frame));
            }
            catch (Exception ex) { AppLog.Error("LCD update failed", ex); }
            ct.WaitHandle.WaitOne(1000);
        }
        lock (_screens) { foreach (var lcd in _screens.Values) lcd.Dispose(); _screens.Clear(); }
    }

    private void Scan()
    {
        foreach (var (device, name, serial) in LinkLcd.Find())
        {
            lock (_screens) if (_screens.ContainsKey(serial)) continue;
            try
            {
                var lcd = LinkLcd.Open(device, name, serial);
                lock (_screens) _screens[serial] = lcd;
                _applied = null;   // push brightness/rotation to the new screen
                AppLog.Info($"Connected: {name}");
            }
            catch (Exception ex) { AppLog.Error($"{name} connect failed", ex); }
        }
    }

    private void ApplyDisplaySettings(AppSettings s)
    {
        var wanted = (s.LcdMode, s.LcdBrightness, s.LcdRotation);
        if (_applied == wanted) return;
        ForEachScreen(lcd =>
        {
            lcd.SetRotation(s.LcdRotation);
            lcd.SetBrightness(s.LcdMode == LcdMode.Off ? 0 : s.LcdBrightness);
        });
        _applied = wanted;
    }

    private void Send(byte[] jpeg) => ForEachScreen(lcd => lcd.SendImage(jpeg));

    private void ForEachScreen(Action<LinkLcd> action)
    {
        List<KeyValuePair<string, LinkLcd>> screens;
        lock (_screens) screens = _screens.ToList();
        foreach (var (serial, lcd) in screens)
        {
            try { action(lcd); }
            catch (Exception ex)
            {
                AppLog.Error($"{lcd.Name} write failed, reconnecting", ex);
                lock (_screens) _screens.Remove(serial);
                try { lcd.Dispose(); } catch { }
            }
        }
    }

    // ---------------------------------------------------------------- rendering

    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface Regular = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    /// <summary>Round-screen gauge: arc for the value, big number, label above, unit below.</summary>
    public static BitmapSource Render(EngineSnapshot? s, LcdMode mode)
    {
        const int size = LinkLcdProtocol.Size;
        var c = new Point(size / 2.0, size / 2.0);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, size, size));
            dc.DrawEllipse(new RadialGradientBrush(Color.FromRgb(0x17, 0x20, 0x2A), Color.FromRgb(0x0D, 0x11, 0x15)), null, c, size / 2.0, size / 2.0);
            switch (mode)
            {
                case LcdMode.Coolant: Gauge(dc, c, "LIQUID", s?.CoolantTemp, 20, 60, 45, 52, "0.0"); break;
                case LcdMode.Cpu: Gauge(dc, c, "CPU", s?.CpuTemp, 30, 95, 75, 88, "0"); break;
                case LcdMode.Gpu: Gauge(dc, c, "GPU", s?.GpuTemp, 30, 90, 70, 83, "0"); break;
                case LcdMode.CpuGpu: Dual(dc, c, s); break;
                case LcdMode.Off: break;
            }
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        return bmp;
    }

    private static void Gauge(DrawingContext dc, Point c, string label, double? value, double min, double max, double warm, double hot, string format)
    {
        double r = 200, t = 26;
        var track = new Pen(new SolidColorBrush(Color.FromRgb(0x22, 0x30, 0x3C)), t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, track, Arc(c, r, 135, 405));
        if (value is { } v)
        {
            double k = Math.Clamp((v - min) / (max - min), 0.001, 1);
            var pen = new Pen(Theme.ForTemp(v, warm, hot), t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawGeometry(null, pen, Arc(c, r, 135, 135 + 270 * k));
        }
        Text(dc, label, Regular, 34, Theme.Muted, new Point(c.X, c.Y - 98));
        Text(dc, value is { } x ? x.ToString(format, CultureInfo.InvariantCulture) : "–", Bold, 132, Brushes.White, new Point(c.X, c.Y + 4));
        Text(dc, "°C", Regular, 30, Theme.Muted, new Point(c.X, c.Y + 100));
    }

    private static void Dual(DrawingContext dc, Point c, EngineSnapshot? s)
    {
        Text(dc, "CPU", Regular, 30, Theme.Muted, new Point(c.X, c.Y - 128));
        Text(dc, s?.CpuTemp is { } cpu ? $"{cpu:0}°" : "–", Bold, 96, Theme.ForTemp(s?.CpuTemp, 75, 88), new Point(c.X, c.Y - 62));
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(0x22, 0x30, 0x3C)), 3), new Point(c.X - 120, c.Y), new Point(c.X + 120, c.Y));
        Text(dc, s?.GpuTemp is { } gpu ? $"{gpu:0}°" : "–", Bold, 96, Theme.ForTemp(s?.GpuTemp, 70, 83), new Point(c.X, c.Y + 62));
        Text(dc, "GPU", Regular, 30, Theme.Muted, new Point(c.X, c.Y + 128));
    }

    private static void Text(DrawingContext dc, string text, Typeface face, double size, Brush brush, Point center)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, 1.0);
        dc.DrawText(ft, new Point(center.X - ft.Width / 2, center.Y - ft.Height / 2));
    }

    private static Geometry Arc(Point c, double r, double fromDeg, double toDeg)
    {
        Point At(double d) => new(c.X + r * Math.Cos(d * Math.PI / 180), c.Y + r * Math.Sin(d * Math.PI / 180));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(At(fromDeg), false, false);
            ctx.ArcTo(At(toDeg), new Size(r, r), 0, toDeg - fromDeg > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    public static byte[] Jpeg(BitmapSource frame)
    {
        var enc = new JpegBitmapEncoder { QualityLevel = 90 };
        enc.Frames.Add(BitmapFrame.Create(frame));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_thread.IsAlive) _thread.Join(3000);
    }
}
