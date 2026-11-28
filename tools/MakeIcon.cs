// Draws the LinkControl app icon and writes src/LinkControl.App/Assets/LinkControl.ico (16-256 px) plus a 512 px PNG.
// Run from the repo root:  dotnet run tools/MakeIcon.cs
#:sdk Microsoft.NET.Sdk
#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property OutputType=Exe
#:property PublishAot=false

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// WPF rendering needs an STA thread.
var worker = new Thread(Generate);
worker.SetApartmentState(ApartmentState.STA);
worker.Start();
worker.Join();

static void Generate()
{
    var outDir = Path.Combine("src", "LinkControl.App", "Assets");
    Directory.CreateDirectory(outDir);

    int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
    var frames = sizes.Select(s => (Size: s, Bitmap: Render(s))).ToList();
    IcoWriter.Write(Path.Combine(outDir, "LinkControl.ico"), frames);

    var png = new PngBitmapEncoder();
    png.Frames.Add(BitmapFrame.Create(Render(512)));
    using (var f = File.Create(Path.Combine(outDir, "LinkControl.png"))) png.Save(f);
    Console.WriteLine($"Wrote {outDir}\\LinkControl.ico ({string.Join(", ", sizes)}) and LinkControl.png");
}

// Cockpit palette from App.xaml.
static Color Hex(string h) => (Color)ColorConverter.ConvertFromString(h);

static BitmapSource Render(int px)
{
    // Everything is drawn on a 256-unit canvas and scaled. Small sizes get heavier strokes so they stay readable.
    double small = px <= 24 ? 1.45 : px <= 48 ? 1.15 : 1.0;
    var dv = new DrawingVisual();
    using (var dc = dv.RenderOpen())
    {
        dc.PushTransform(new ScaleTransform(px / 256.0, px / 256.0));

        // Tile: dark rounded square with a subtle top-down gradient and a hairline border.
        var tile = new Rect(8, 8, 240, 240);
        var bg = new LinearGradientBrush(Hex("#1E2A36"), Hex("#0D1115"), 90);
        var edge = new Pen(new SolidColorBrush(Hex("#2A3A48")), px <= 24 ? 0 : 4);
        dc.DrawRoundedRectangle(bg, edge, tile, 56, 56);

        var c = new Point(128, 128);

        // Gauge track and value arc: 270 degrees, open at the bottom, filled ~75%.
        double r = 86, t = 22 * small;
        var track = new Pen(new SolidColorBrush(Hex("#22303C")), t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, track, Arc(c, r, 135, 405));
        var accent = new LinearGradientBrush(Hex("#7CE38B"), Hex("#2EC5FF"), 0);
        var value = new Pen(accent, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, value, Arc(c, r, 135, 337));

        // Fan: five swept blades around a hub.
        var bladeBrush = new SolidColorBrush(Hex("#E6EDF3"));
        double bladeScale = px <= 24 ? 1.15 : 1.0;
        int blades = px <= 20 ? 3 : 5;
        for (int i = 0; i < blades; i++)
        {
            dc.PushTransform(new RotateTransform(i * 360.0 / blades - 90, c.X, c.Y));
            dc.PushTransform(new ScaleTransform(bladeScale, bladeScale, c.X, c.Y));
            dc.DrawGeometry(bladeBrush, null, Blade(c));
            dc.Pop();
            dc.Pop();
        }
        dc.DrawEllipse(new SolidColorBrush(Hex("#17202A")), null, c, 15 * bladeScale, 15 * bladeScale);
        dc.DrawEllipse(new SolidColorBrush(Hex("#2EC5FF")), null, c, 8 * bladeScale, 8 * bladeScale);
        dc.Pop();
    }
    var bmp = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
    bmp.Render(dv);
    bmp.Freeze();
    return bmp;
}

// Clockwise arc between two angles (degrees, 0 = east, increasing clockwise on screen).
static Geometry Arc(Point c, double r, double fromDeg, double toDeg)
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

// One blade pointing east from the hub, swept clockwise.
static Geometry Blade(Point c)
{
    Point P(double r, double deg) => new(c.X + r * Math.Cos(deg * Math.PI / 180), c.Y + r * Math.Sin(deg * Math.PI / 180));
    var g = new StreamGeometry();
    using (var ctx = g.Open())
    {
        // Narrow root at the hub, wide swept tip: leading edge, rounded tip, then a concave trailing edge.
        ctx.BeginFigure(P(13, -28), true, true);
        ctx.BezierTo(P(34, -40), P(56, -22), P(62, -4), true, true);
        ctx.BezierTo(P(66, 12), P(62, 30), P(54, 40), true, true);
        ctx.BezierTo(P(40, 26), P(26, 22), P(13, 30), true, true);
    }
    g.Freeze();
    return g;
}

static class IcoWriter
{
    // Sizes below 256 are stored as 32-bit DIBs (read by every Windows API, including System.Drawing.Icon);
    // 256 is stored as PNG, as Windows expects.
    public static void Write(string path, List<(int Size, BitmapSource Bitmap)> frames)
    {
        var images = frames.Select(f => f.Size >= 256 ? Png(f.Bitmap) : Dib(f.Bitmap, f.Size)).ToList();
        using var w = new BinaryWriter(File.Create(path));
        w.Write((short)0); w.Write((short)1); w.Write((short)frames.Count);
        int offset = 6 + 16 * frames.Count;
        for (int i = 0; i < frames.Count; i++)
        {
            int s = frames[i].Size;
            w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }

    static byte[] Png(BitmapSource b)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(b));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    static byte[] Dib(BitmapSource b, int s)
    {
        var straight = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
        var px = new byte[s * s * 4];
        straight.CopyPixels(px, s * 4, 0);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
        w.Write(0); w.Write(s * s * 4); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (int y = s - 1; y >= 0; y--) w.Write(px, y * s * 4, s * 4);   // bottom-up rows
        int maskRow = (s + 31) / 32 * 4;
        w.Write(new byte[maskRow * s]);                                    // AND mask (alpha does the work)
        w.Flush();
        return ms.ToArray();
    }
}
