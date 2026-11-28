using LinkControl.Core.Devices.Link;
using LinkControl.Core.Devices.Psu;
using LinkControl.Core.Lighting;
using LinkControl.Core.Profiles;

namespace LinkControl.Tests;

public class Linear11Tests
{
    [Fact] public void Decodes_3_3_volts() => Assert.Equal(3.30, Linear11.Decode(0x4D, 0xC3), 2);
    [Fact] public void Decodes_zero() => Assert.Equal(0, Linear11.Decode(0x00, 0x00));
    [Fact] public void Decodes_negative_mantissa() => Assert.Equal(-1.0, Linear11.Decode(0xFF, 0x07));   // exp 0, mantissa -1
    [Fact] public void Decodes_positive_exponent() => Assert.Equal(20.0, Linear11.Decode(0x0A, 0x08));    // exp 1, mantissa 10
}

public class LinkProtocolTests
{
    [Fact]
    public void Frame_has_header_and_padding()
    {
        var f = LinkProtocol.Frame([0x02, 0x13]);
        Assert.Equal(512, f.Length);
        Assert.Equal(new byte[] { 0x00, 0x01, 0x02, 0x13, 0x00 }, f[..5]);
    }

    [Fact]
    public void WritePayload_length_counts_data_plus_two()
    {
        var p = LinkProtocol.WritePayload([0x07, 0x00], [0xAA, 0xBB, 0xCC]);
        Assert.Equal(new byte[] { 0x05, 0x00, 0x00, 0x00, 0x07, 0x00, 0xAA, 0xBB, 0xCC }, p);
    }

    [Fact]
    public void SpeedData_is_sorted_with_count()
    {
        var d = LinkProtocol.SpeedData(new Dictionary<byte, byte> { [3] = 60, [1] = 80 });
        Assert.Equal(new byte[] { 2, 1, 0, 80, 0, 3, 0, 60, 0 }, d);
    }

    [Fact]
    public void Chunk_splits_at_508()
    {
        var chunks = LinkProtocol.Chunk(new byte[1100]);
        Assert.Equal([508, 508, 84], chunks.Select(c => c.Length));
    }

    [Fact]
    public void ParseDevices_skips_empty_slots_and_numbers_from_one()
    {
        var resp = new byte[64];
        resp[6] = 3;            // three channels
        int pos = 7;
        pos += 8;               // ch1 empty (id len 0)
        resp[pos + 2] = 1; resp[pos + 3] = 0; resp[pos + 7] = 4;     // ch2: QX, serial "ABCD"
        "ABCD"u8.CopyTo(resp.AsSpan(pos + 8));
        pos += 12;
        resp[pos + 2] = 7; resp[pos + 3] = 2; resp[pos + 7] = 2;     // ch3: H150i, serial "XY"
        "XY"u8.CopyTo(resp.AsSpan(pos + 8));

        var devs = LinkProtocol.ParseDevices(resp);
        Assert.Equal(2, devs.Count);
        Assert.Equal((byte)2, devs[0].Channel);
        Assert.Equal("ABCD", devs[0].Serial);
        Assert.Equal(34, devs[0].LedCount);
        Assert.Equal((byte)3, devs[1].Channel);
        Assert.True(devs[1].Model.IsPump);
    }

    [Fact]
    public void ParseSpeeds_and_temps_index_by_channel()
    {
        var resp = new byte[64];
        resp[6] = 3; resp[7] = 0x01;
        // ch1 at 7+3: status 0, 1200 rpm
        resp[10] = 0; resp[11] = 0xB0; resp[12] = 0x04;
        // ch2 at 13: status non-zero => skipped
        resp[13] = 1;
        var speeds = LinkProtocol.ParseSpeeds(resp);
        Assert.Equal(1200, speeds[1]);
        Assert.False(speeds.ContainsKey(2));

        var t = new byte[64];
        t[6] = 2; t[7] = 0x00;
        t[10] = 0; t[11] = 0x2E; t[12] = 0x01;   // 302 => 30.2 °C
        Assert.Equal(30.2, LinkProtocol.ParseTemps(t)[1], 1);
    }

    [Fact]
    public void ClampDuty_protects_pumps()
    {
        Assert.Equal(50, LinkProtocol.ClampDuty(LinkCatalog.Find(7, 2)!, 10));
        Assert.Equal(20, LinkProtocol.ClampDuty(LinkCatalog.Find(1, 0)!, 0));
        Assert.Equal(100, LinkProtocol.ClampDuty(LinkCatalog.Find(1, 0)!, 150));
    }
}

public class CurveTests
{
    private static readonly CoolingSettings Curve = new() { Points = [new(30, 20), new(40, 60), new(50, 100)] };

    [Theory]
    [InlineData(20, 20)]
    [InlineData(30, 20)]
    [InlineData(35, 40)]
    [InlineData(45, 80)]
    [InlineData(70, 100)]
    public void Interpolates(double t, int expected) => Assert.Equal(expected, Curve.Evaluate(t));

    [Fact] public void Empty_curve_is_full_speed() => Assert.Equal(100, new CoolingSettings().Evaluate(40));
}

public class EffectTests
{
    [Fact]
    public void Static_fills_color()
    {
        var leds = new Rgb[8];
        EffectRenderer.Render(new LightingSettings { Effect = LightingEffect.Static, Colors = ["#102030"] }, 0, new(0, 0, 8), null, leds);
        Assert.All(leds, c => Assert.Equal(new Rgb(0x10, 0x20, 0x30), c));
    }

    [Fact]
    public void Temperature_maps_low_to_first_color_and_high_to_last()
    {
        var s = new LightingSettings { Effect = LightingEffect.Temperature, Colors = ["#0000FF", "#FF0000"], TempLow = 30, TempHigh = 40 };
        var leds = new Rgb[1];
        EffectRenderer.Render(s, 0, new(0, 0, 1), 25, leds);
        Assert.Equal(new Rgb(0, 0, 255), leds[0]);
        EffectRenderer.Render(s, 0, new(0, 0, 1), 45, leds);
        Assert.Equal(new Rgb(255, 0, 0), leds[0]);
    }

    [Fact]
    public void Profile_round_trips()
    {
        var p = Defaults.BuiltIn().First(x => x.Name == "Quiet");
        var c = p.Clone();
        Assert.Equal(p.Fans.Points.Count, c.Fans.Points.Count);
        Assert.Equal(LightingEffect.Breathing, c.Lighting.Effect);
    }
}
