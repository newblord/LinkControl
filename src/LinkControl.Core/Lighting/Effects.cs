using System.Globalization;
using LinkControl.Core.Profiles;

namespace LinkControl.Core.Lighting;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb Black = new(0, 0, 0);

    public static Rgb Parse(string hex)
    {
        var s = hex.TrimStart('#');
        if (s.Length != 6 || !uint.TryParse(s, NumberStyles.HexNumber, null, out var v)) return new(255, 255, 255);
        return new((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public Rgb Scale(double f) => new(Clamp(R * f), Clamp(G * f), Clamp(B * f));

    public static Rgb Lerp(Rgb a, Rgb b, double t) =>
        new(Clamp(a.R + (b.R - a.R) * t), Clamp(a.G + (b.G - a.G) * t), Clamp(a.B + (b.B - a.B) * t));

    public static Rgb FromHsv(double h, double s = 1, double v = 1)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = (int)(h / 60) switch
        {
            0 => (c, x, 0d), 1 => (x, c, 0d), 2 => (0d, c, x),
            3 => (0d, x, c), 4 => (x, 0d, c), _ => (c, 0d, x),
        };
        return new(Clamp((r + m) * 255), Clamp((g + m) * 255), Clamp((b + m) * 255));
    }

    private static byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
}

/// <summary>Where a device sits in the whole LED chain, for effects that span devices.</summary>
public readonly record struct LedContext(int DeviceIndex, int ChainOffset, int ChainLength);

public static class EffectRenderer
{
    public static void Render(LightingSettings s, double t, LedContext ctx, double? temp, Span<Rgb> leds)
    {
        int n = leds.Length;
        if (n == 0) return;
        var colors = s.Colors.Count > 0 ? s.Colors.Select(Rgb.Parse).ToArray() : [new Rgb(255, 255, 255)];
        double speed = Math.Clamp(s.Speed, 1, 10) / 5.0;

        switch (s.Effect)
        {
            case LightingEffect.Off:
                leds.Fill(Rgb.Black);
                break;

            case LightingEffect.Static:
                if (colors.Length == 1) leds.Fill(colors[0]);
                else for (int i = 0; i < n; i++) leds[i] = Gradient(colors, (double)i / Math.Max(1, n - 1));
                break;

            case LightingEffect.Breathing:
            {
                double phase = t * speed * 0.5;
                var c = colors[(int)phase % colors.Length];
                double level = (1 - Math.Cos(phase % 1 * 2 * Math.PI)) / 2;
                leds.Fill(c.Scale(level));
                break;
            }

            case LightingEffect.ColorShift:
            {
                double phase = t * speed * 0.25;
                int i0 = (int)phase % colors.Length;
                var c = Rgb.Lerp(colors[i0], colors[(i0 + 1) % colors.Length], Smooth(phase % 1));
                leds.Fill(c);
                break;
            }

            case LightingEffect.Rainbow:
                for (int i = 0; i < n; i++)
                    leds[i] = Rgb.FromHsv(t * speed * 60 + 360.0 * i / n);
                break;

            case LightingEffect.RainbowWave:
                for (int i = 0; i < n; i++)
                    leds[i] = Rgb.FromHsv(t * speed * 60 + 360.0 * (ctx.ChainOffset + i) / Math.Max(1, ctx.ChainLength));
                break;

            case LightingEffect.ColorWave:
                for (int i = 0; i < n; i++)
                {
                    double pos = (double)(ctx.ChainOffset + i) / Math.Max(1, ctx.ChainLength) - t * speed * 0.3;
                    leds[i] = Gradient([.. colors, colors[0]], ((pos % 1) + 1) % 1);
                }
                break;

            case LightingEffect.Spinner:
            {
                var bg = colors.Length > 1 ? colors[1].Scale(0.15) : Rgb.Black;
                double head = t * speed * n * 0.75 % n;
                for (int i = 0; i < n; i++)
                {
                    double d = (head - i + n) % n;
                    leds[i] = d < 6 ? Rgb.Lerp(bg, colors[0], 1 - d / 6) : bg;
                }
                break;
            }

            case LightingEffect.Marquee:
            {
                int shift = (int)(t * speed * 8);
                for (int i = 0; i < n; i++)
                    leds[i] = ((i + shift) / 3 % 2 == 0) ? colors[0] : (colors.Length > 1 ? colors[1] : Rgb.Black);
                break;
            }

            case LightingEffect.Temperature:
            {
                double f = temp is { } v ? Math.Clamp((v - s.TempLow) / Math.Max(0.1, s.TempHigh - s.TempLow), 0, 1) : 1;
                var cold = colors[0];
                var hot = colors.Length > 1 ? colors[^1] : new Rgb(255, 0, 0);
                leds.Fill(colors.Length > 2 ? Gradient(colors, f) : Rgb.Lerp(cold, hot, f));
                break;
            }
        }
    }

    private static Rgb Gradient(Rgb[] stops, double t)
    {
        if (stops.Length == 1) return stops[0];
        double x = Math.Clamp(t, 0, 1) * (stops.Length - 1);
        int i = Math.Min((int)x, stops.Length - 2);
        return Rgb.Lerp(stops[i], stops[i + 1], x - i);
    }

    private static double Smooth(double x) => x * x * (3 - 2 * x);
}
