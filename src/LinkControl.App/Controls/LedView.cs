using System.Windows;
using System.Windows.Media;
using LinkControl.Core.Devices.Link;

namespace LinkControl.App.Controls;

/// <summary>
/// Draws a device's live LED colours in roughly the shape of the hardware: fans as a frame with a ring of LEDs,
/// pumps as a round cap with a ring, memory as a vertical stick, strips as a row (wrapping when long).
/// </summary>
public sealed class LedView : FrameworkElement
{
    public static readonly DependencyProperty LedsProperty = DependencyProperty.Register(
        nameof(Leds), typeof(IReadOnlyList<Brush>), typeof(LedView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(LinkKind), typeof(LedView),
        new FrameworkPropertyMetadata(LinkKind.Other, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<Brush>? Leds { get => (IReadOnlyList<Brush>?)GetValue(LedsProperty); set => SetValue(LedsProperty, value); }
    public LinkKind Kind { get => (LinkKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    private static readonly Brush Frame = Freeze(new SolidColorBrush(Color.FromRgb(0x1A, 0x22, 0x2B)));
    private static readonly Pen FramePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x36, 0x42))), 1.5));
    private static readonly Brush Hub = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0x15, 0x1A)));
    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    protected override void OnRender(DrawingContext dc)
    {
        var leds = Leds ?? [];
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var c = new Point(w / 2, h / 2);

        switch (Kind)
        {
            case LinkKind.Fan:
            {
                // Square fan frame, a dark hub, and the LEDs around the hub.
                double s = Math.Min(w, h) - 2;
                dc.DrawRoundedRectangle(Frame, FramePen, new Rect(c.X - s / 2, c.Y - s / 2, s, s), s * 0.14, s * 0.14);
                dc.DrawEllipse(Hub, FramePen, c, s * 0.44, s * 0.44);
                Rings(dc, leds, c, s * 0.36, s);
                break;
            }
            case LinkKind.AioPump or LinkKind.Pump:
            {
                double s = Math.Min(w, h) - 2;
                dc.DrawEllipse(Frame, FramePen, c, s / 2, s / 2);
                dc.DrawEllipse(Hub, null, c, s * 0.26, s * 0.26);
                Rings(dc, leds, c, s * 0.40, s);
                break;
            }
            case LinkKind.Memory:
            {
                // A DIMM standing on its edge: LEDs down the light bar.
                double bw = Math.Min(30, w), bh = h - 2;
                var bar = new Rect(c.X - bw / 2, c.Y - bh / 2, bw, bh);
                dc.DrawRoundedRectangle(Frame, FramePen, bar, 5, 5);
                int n = leds.Count;
                if (n == 0) break;
                double step = (bh - 12) / n, r = Math.Clamp(step * 0.38, 2, 6);
                for (int i = 0; i < n; i++)
                    dc.DrawEllipse(leds[i], null, new Point(c.X, bar.Top + 6 + step * (i + 0.5)), r, r);
                break;
            }
            default:
            {
                // Strips and anything else: rows of LEDs.
                int n = leds.Count;
                if (n == 0) break;
                int perRow = Math.Min(n, 12);
                int rows = (n + perRow - 1) / perRow;
                double step = Math.Min((w - 8) / perRow, (h - 8) / rows), r = Math.Clamp(step * 0.36, 2, 6);
                double x0 = c.X - step * perRow / 2, y0 = c.Y - step * rows / 2;
                dc.DrawRoundedRectangle(Frame, FramePen, new Rect(x0 - 4, y0 - 4, step * perRow + 8, step * rows + 8), 6, 6);
                for (int i = 0; i < n; i++)
                    dc.DrawEllipse(leds[i], null, new Point(x0 + step * (i % perRow + 0.5), y0 + step * (i / perRow + 0.5)), r, r);
                break;
            }
        }
    }

    /// <summary>LEDs around a centre; more than 24 are split into concentric rings so they don't overlap.</summary>
    private static void Rings(DrawingContext dc, IReadOnlyList<Brush> leds, Point c, double radius, double size)
    {
        int n = leds.Count;
        if (n == 0) return;
        int ringCount = (n + 23) / 24;
        int start = 0;
        for (int ring = 0; ring < ringCount; ring++)
        {
            int count = (n - start) / (ringCount - ring);
            double rr = radius * (1 - ring * 0.32);
            double dot = Math.Clamp(Math.PI * rr / Math.Max(count, 6) * 0.55, 1.8, size * 0.05);
            for (int i = 0; i < count; i++)
            {
                double a = -Math.PI / 2 + 2 * Math.PI * i / count;
                dc.DrawEllipse(leds[start + i], null, new Point(c.X + rr * Math.Cos(a), c.Y + rr * Math.Sin(a)), dot, dot);
            }
            start += count;
        }
    }
}
