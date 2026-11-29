using LinkControl.Core.Devices.Controllers;
using LinkControl.Core.Hid;
using LinkControl.Core.Lighting;

namespace LinkControl.Tests;

public class HydroPlatinumTests
{
    [Fact]
    public void Crc_matches_crc8_check_value_and_packets_are_framed()
    {
        Assert.Equal(0xF4, LinkControl.Core.Devices.Memory.CorsairDramProtocol.Crc8("123456789"u8));
        var m = HydroPlatinumProtocol.Command(1, HydroPlatinumProtocol.FeatureCooling, HydroPlatinumProtocol.CmdGetStatus);
        Assert.Equal(64, m.Length);
        Assert.Equal(new byte[] { 0x3F, 0x08, 0xFF }, m[..3]);
        Assert.Equal(0, LinkControl.Core.Devices.Memory.CorsairDramProtocol.Crc8(m.AsSpan(1)));   // CRC residue over bytes 1..63
        var l = HydroPlatinumProtocol.Lighting(31, HydroPlatinumProtocol.CmdLighting2, [1, 2, 3]);
        Assert.Equal(new byte[] { 0x3F, 31 << 3 | 0b101, 1, 2, 3 }, l[..5]);
    }

    [Fact]
    public void Cooling_payload_places_modes_duties_and_profile()
    {
        var d = HydroPlatinumProtocol.CoolingData([50, null], HydroPlatinumProtocol.PumpExtreme);
        Assert.Equal(60, d.Length);
        Assert.Equal(new byte[] { 0x00, 0xFF, 0x05, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, d[..8]);
        Assert.Equal(HydroPlatinumProtocol.FanModeFixedDuty, d[8]);
        Assert.Equal(128, d[13]);                                   // 50% of 255, half to even
        Assert.Equal(HydroPlatinumProtocol.FanModeProfile, d[14]);
        Assert.Equal(2, d[20]);
        Assert.Equal(7, d[26]);
        Assert.Equal(new byte[] { 20, 76, 25, 89 }, d[41..45]);      // fan 2 profile: (20 °C, 30%), (25 °C, 35%)
        Assert.Equal(HydroPlatinumProtocol.PumpQuiet, HydroPlatinumProtocol.PumpMode(50));
        Assert.Equal(HydroPlatinumProtocol.PumpBalanced, HydroPlatinumProtocol.PumpMode(70));
        Assert.Equal(HydroPlatinumProtocol.PumpExtreme, HydroPlatinumProtocol.PumpMode(100));
    }

    [Fact]
    public void Driver_reads_status_sets_cooling_lights_and_hands_back_on_close()
    {
        var dev = new FakeHydro();
        var aio = new HydroPlatinum(dev, ControllerCatalog.Find(0x0C22)!, "H150");   // H150i PRO XT: 3 fans
        aio.Open();
        Assert.Equal("1.1.15", aio.Firmware);
        Assert.Equal(["H150:pump", "H150:fan1", "H150:fan2", "H150:fan3"], aio.Channels.Select(c => c.Id));
        Assert.Equal(16, aio.Channels[0].LedCount);

        var s = aio.Read();
        Assert.Equal(31.5, s.CoolantC!.Value, 1);
        Assert.Equal(2400, s.Rpm["H150:pump"]);
        Assert.Equal(1000, s.Rpm["H150:fan3"]);

        dev.Sent.Clear();
        aio.SetDuties(new Dictionary<string, int> { ["H150:pump"] = 100, ["H150:fan1"] = 40, ["H150:fan3"] = 10 });
        Assert.Equal(2, dev.Sent.Count);
        Assert.Equal(HydroPlatinumProtocol.FeatureCooling2, dev.Sent[0][1] & 7);       // fan 3 first
        Assert.Equal(HydroPlatinumProtocol.Duty(20), dev.Sent[0][3 + 13]);           // floored to 20%
        Assert.Equal(0xFF, dev.Sent[0][3 + 20]);                                     // pump untouched there
        Assert.Equal(HydroPlatinumProtocol.PumpExtreme, dev.Sent[1][3 + 20]);
        Assert.Equal(HydroPlatinumProtocol.Duty(40), dev.Sent[1][3 + 13]);
        Assert.Equal(HydroPlatinumProtocol.FanModeProfile, dev.Sent[1][3 + 14]);     // fan 2 never set: device curve

        dev.Sent.Clear();
        aio.WriteColors(new Dictionary<string, Rgb[]> { ["H150:pump"] = Enumerable.Repeat(new Rgb(1, 2, 3), 16).ToArray() });
        Assert.Equal(4, dev.Sent.Count);                                             // 3 init commands + 1 colour command
        Assert.Equal(new byte[] { 3, 2, 1 }, dev.Sent[3][2..5]);                     // B, G, R

        dev.Sent.Clear();
        aio.Close();
        Assert.Equal(HydroPlatinumProtocol.FanModeProfile, dev.Sent[^1][3 + 8]);
        Assert.Equal(HydroPlatinumProtocol.PumpBalanced, dev.Sent[^1][3 + 20]);
    }

    private sealed class FakeHydro : IHidTransport
    {
        public List<byte[]> Sent { get; } = [];
        public int OutputLength => 64;
        public void DrainInput() { }
        public void Dispose() { }
        public void Write(ReadOnlySpan<byte> m) => Sent.Add(m.ToArray());

        public byte[] Read()
        {
            var r = new byte[64];
            (r[2], r[3]) = (0x11, 15);                 // firmware 1.1.15
            (r[7], r[8]) = (128, 31);                  // 31.5 °C
            (r[29], r[30]) = (0x60, 0x09);             // pump 2400 rpm
            (r[43], r[44]) = (0xE8, 0x03);             // fan 3 1000 rpm
            return r;
        }
    }
}
