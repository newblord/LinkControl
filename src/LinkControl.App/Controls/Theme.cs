using System.Windows.Media;

namespace LinkControl.App.Controls;

/// <summary>Cockpit palette, shared by XAML resources (App.xaml) and code-drawn controls.</summary>
public static class Theme
{
    public static readonly SolidColorBrush Bg = Make(0x0D, 0x11, 0x15);
    public static readonly SolidColorBrush Panel = Make(0x17, 0x20, 0x2A);
    public static readonly SolidColorBrush Track = Make(0x22, 0x30, 0x3C);
    public static readonly SolidColorBrush TrackHover = Make(0x2E, 0x40, 0x50);
    public static readonly SolidColorBrush Text = Make(0xE6, 0xED, 0xF3);
    public static readonly SolidColorBrush Muted = Make(0x7D, 0x8B, 0x99);
    public static readonly SolidColorBrush Cyan = Make(0x2E, 0xC5, 0xFF);
    public static readonly SolidColorBrush Green = Make(0x7C, 0xE3, 0x8B);
    public static readonly SolidColorBrush Amber = Make(0xFF, 0xB1, 0x3B);
    public static readonly SolidColorBrush Red = Make(0xFF, 0x6B, 0x6B);

    private static SolidColorBrush Make(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>Gauge colour for a temperature: cyan when cool, amber when warm, red when hot.</summary>
    public static Brush ForTemp(double? t, double warm, double hot) =>
        t is null ? Muted : t >= hot ? Red : t >= warm ? Amber : Cyan;
}
