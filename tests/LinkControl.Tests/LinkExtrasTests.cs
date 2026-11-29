using LinkControl.Core.Devices.Controllers;
using LinkControl.Core.Devices.Lcd;
using LinkControl.Core.Devices.Link;
using LinkControl.Core.Hid;
using LinkControl.Core.Lighting;

namespace LinkControl.Tests;

public class LinkExtrasProtocolTests
{
    private static byte[] DeviceList(params (byte Type, byte Model, string Serial)[] channels)
    {
        var resp = new byte[128];
        resp[6] = (byte)channels.Length;
        int pos = 7;
        foreach (var (type, model, serial) in channels)
        {
            resp[pos + 2] = type; resp[pos + 3] = model; resp[pos + 7] = (byte)serial.Length;
            System.Text.Encoding.ASCII.GetBytes(serial).CopyTo(resp, pos + 8);
            pos += 8 + serial.Length;
        }
        return resp;
    }

    [Fact]
    public void Lcd_on_the_chain_adds_the_ring_leds_to_the_aio()
    {
        var withLcd = LinkProtocol.ParseDevices(DeviceList((17, 2, "AIO"), (6, 0, "LCD"), (15, 0, "FAN")));
        Assert.Equal(["AIO", "FAN"], withLcd.Select(d => d.Serial));          // the LCD isn't a device of its own
        Assert.Equal(20 + LinkProtocol.LcdRingLeds, withLcd[0].LedCount);
        Assert.Equal(8, withLcd[1].LedCount);

        var without = LinkProtocol.ParseDevices(DeviceList((17, 2, "AIO"), (15, 0, "FAN")));
        Assert.Equal(20, without[0].LedCount);
    }

    [Fact]
    public void Commander_duo_ports_on_the_chain_are_controllable_fans()
    {
        var duo = LinkProtocol.ParseDevices(DeviceList((27, 0, "DUO1")))[0];
        Assert.True(duo.Model.HasSpeed);
        Assert.Equal(LinkKind.Fan, duo.Model.Kind);
    }

    [Fact]
    public void Command_code_table_round_trips_and_changes_only_one_channel()
    {
        // 4 channels: hub (00), fan with code 0x05, adapter (00), fan (00)
        var resp = new byte[32];
        resp[6] = 4;
        byte[] entries = [0x00, 0x01, 0x05, 0x00, 0x00];
        entries.CopyTo(resp, 7);
        var codes = LinkProtocol.ParseCommandCodes(resp);
        Assert.Equal(4, codes.Count);
        Assert.Equal(new byte[] { 4, 0x00, 0x01, 0x05, 0x00, 0x00 }, LinkProtocol.BuildCommandCodes(codes));

        LinkProtocol.SetCommandCode(codes, 2, 0x1C);
        Assert.Equal(new byte[] { 4, 0x00, 0x01, 0x05, 0x01, 0x1C, 0x00 }, LinkProtocol.BuildCommandCodes(codes));
        LinkProtocol.SetCommandCode(codes, 2, null);
        Assert.Equal(new byte[] { 4, 0x00, 0x01, 0x05, 0x00, 0x00 }, LinkProtocol.BuildCommandCodes(codes));
    }

    [Fact]
    public void Led_count_table_is_le16_per_channel_from_channel_zero()
    {
        var resp = new byte[32];
        resp[6] = 3;
        byte[] counts = [0, 0, 8, 0, 0, 0];   // hub, fan (8), adapter (0)
        counts.CopyTo(resp, 7);
        var table = LinkProtocol.ParseLedCounts(resp);
        Assert.Equal(new byte[] { 3, 0, 0, 8, 0, 0, 0 }, table);
        LinkProtocol.SetLedCount(table, 2, 204);
        Assert.Equal(new byte[] { 3, 0, 0, 8, 0, 204, 0 }, table);           // only channel 2 changed
        Assert.Throws<ArgumentOutOfRangeException>(() => LinkProtocol.SetLedCount(table, 3, 1));
    }

    [Fact]
    public void Adapter_catalogue_matches_the_known_accessories()
    {
        var all = LinkAdapterCatalog.Accessories;
        Assert.Equal(37, all.Count);
        Assert.Equal(Enumerable.Range(0, 37), all.Select(a => a.Id));
        Assert.Equal(0, LinkAdapterCatalog.Find(0)!.Leds);
        Assert.Equal(200, all.Single(a => a.Name == "5x LS350 Aurora strip").Leds);
        Assert.Equal(204, all.Single(a => a.Name.Contains("5000T")).Leds);
        Assert.Equal(0x1C, all.Single(a => a.Name.Contains("5000T")).Command);
        Assert.Equal(81, all.Single(a => a.Name.Contains("LC100")).Leds);
    }

    [Fact]
    public void Lcd_image_reports_have_header_and_flag_the_last_chunk()
    {
        var jpeg = Enumerable.Range(0, 2100).Select(i => (byte)i).ToArray();
        var reports = LinkLcdProtocol.ImageReports(jpeg);
        Assert.Equal(3, reports.Count);
        Assert.All(reports, r => Assert.Equal(1024, r.Length));
        Assert.Equal(new byte[] { 0x02, 0x05, 0x01, 0x00, 0x00, 0x00, 0xF8, 0x03 }, reports[0][..8]);   // 1016 bytes
        Assert.Equal(new byte[] { 0x02, 0x05, 0x01, 0x01, 0x02, 0x00, 0x44, 0x00 }, reports[2][..8]);   // last: 68 bytes
        Assert.Equal(jpeg[2032], reports[2][8]);

        var exact = LinkLcdProtocol.ImageReports(new byte[2032]);      // exact multiple of 1016
        Assert.Equal(0x01, exact[^1][3]);
        Assert.Equal(new byte[] { 0x03, 0x0B, 0x32, 0x01 }, LinkLcdProtocol.Brightness(50));
        Assert.Equal(new byte[] { 0x03, 0x0C, 0x03, 0x01 }, LinkLcdProtocol.Rotation(-1));
    }
}

public class CommanderDuoTests
{
    [Fact]
    public void Open_reads_ports_and_drives_fans_lighting_and_hardware_mode()
    {
        var dev = new FakeDuo();
        var duo = new CommanderDuo(dev, ControllerCatalog.Find(0x0C56)!, "DUO");
        duo.Open();

        Assert.Equal("1.2.300", duo.Firmware);
        Assert.Equal(["DUO:fan1", "DUO:led1", "DUO:led2"], duo.Channels.Select(c => c.Id));
        Assert.Equal(34, duo.Channels.Single(c => c.Id == "DUO:led1").LedCount);
        Assert.Equal(["DUO:temp1"], duo.Probes.Select(p => p.Id));

        var s = duo.Read();
        Assert.Equal(1200, s.Rpm["DUO:fan1"]);
        Assert.Equal(31.5, s.Temps["DUO:temp1"], 1);

        duo.SetDuties(new Dictionary<string, int> { ["DUO:fan1"] = 5 });
        Assert.Contains(dev.Sent, p => p[1] == 0x06 && p[2] == 0x01 && p[^4] == 0 && p[^2] == 20);   // port 0, duty floored to 20%

        duo.WriteColors(new Dictionary<string, Rgb[]> { ["DUO:led2"] = Enumerable.Repeat(new Rgb(9, 8, 7), 10).ToArray() });
        var color = dev.ColorBytes();
        Assert.Equal((34 + 10) * 3, color.Length);
        Assert.Equal(new byte[] { 0, 0, 0, 9, 8, 7 }, color[(33 * 3)..(35 * 3)]);   // port 2 starts after port 1's 34 LEDs

        duo.Close();
        Assert.Equal(new byte[] { 0x08, 0x01, 0x03, 0x00, 0x01 }, dev.Sent[^1]);
    }

    /// <summary>Answers like a Commander DUO: fan 1 only, LEDs 34 + 10, one probe.</summary>
    private sealed class FakeDuo : IHidTransport
    {
        private byte _endpoint;
        private byte[] _reply = [];
        private readonly List<byte> _color = [];
        public List<byte[]> Sent { get; } = [];
        public int OutputLength => 64;
        public void DrainInput() { }
        public void Dispose() { }
        public byte[] Read() => _reply;
        public byte[] ColorBytes() => _color.Count > 6 ? _color.ToArray()[6..] : [];

        public void Write(ReadOnlySpan<byte> m)
        {
            Sent.Add(m.ToArray());
            var r = new byte[64];
            switch (m[1], m[2])
            {
                case (0x02, 0x13): (r[3], r[4], r[5], r[6]) = (1, 2, 0x2C, 0x01); break;
                case (0x0D, 0x01): _endpoint = m[3]; break;
                case (0x08, 0x01):
                    switch (_endpoint)
                    {
                        case 0x1A: r[5] = 2; r[6] = 0x03; r[7] = 0x00; break;                              // fan 1 present
                        case 0x20: (r[6], r[8], r[10], r[12]) = (2, 34, 2, 10); break;                      // LEDs 34 + 10
                        case 0x17: (r[6], r[7]) = (0xB0, 0x04); break;                                      // 1200 rpm
                        case 0x21: r[5] = 2; (r[6], r[7], r[8]) = (0, 0x3B, 0x01); r[9] = 1; break;        // 31.5 °C, probe 2 absent
                    }
                    break;
                case (0x06, 0x00): _color.Clear(); _color.AddRange(m[3..].ToArray()); break;
                case (0x07, 0x00): _color.AddRange(m[3..].ToArray()); break;
            }
            _reply = r;
        }
    }
}
