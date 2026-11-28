using LinkControl.Core.Devices.Controllers;
using LinkControl.Core.Devices.Link;
using LinkControl.Core.Hid;
using LinkControl.Core.Lighting;

namespace LinkControl.Tests;

public class CommanderProProtocolTests
{
    [Fact]
    public void Parses_firmware_temps_and_rpm()
    {
        Assert.Equal("0.9.214", CommanderProProtocol.ParseFirmware([0x00, 0x00, 0x09, 0xD6]));
        Assert.Equal(31.25, CommanderProProtocol.ParseTemp([0x00, 0x0C, 0x35]), 2);   // 3125 / 100
        Assert.Equal(1234, CommanderProProtocol.ParseRpm([0x00, 0x04, 0xD2]));
    }

    [Fact]
    public void Parses_fan_modes_and_probe_config()
    {
        var modes = CommanderProProtocol.ParseFanModes([0x00, 0x02, 0x01, 0x00, 0x00, 0x02, 0x00]);
        Assert.Equal(CommanderProProtocol.FanMode.Pwm, modes[0]);
        Assert.Equal(CommanderProProtocol.FanMode.Dc, modes[1]);
        Assert.Equal(CommanderProProtocol.FanMode.Disconnected, modes[2]);
        Assert.Equal([true, false, true, false], CommanderProProtocol.ParseTempConfig([0x00, 0x01, 0x00, 0x01, 0x00]));
    }

    [Fact]
    public void Direct_packets_split_planes_and_chunks()
    {
        var leds = Enumerable.Range(0, 60).Select(i => new Rgb((byte)i, (byte)(i + 100), 7)).ToArray();
        var packets = CommanderProProtocol.DirectPackets(1, leds).ToList();
        Assert.Equal(6, packets.Count);                                   // 2 chunks x 3 planes
        Assert.Equal(new byte[] { 0x32, 1, 0, 50, 0 }, packets[0][..5]);  // port 1, start 0, 50 LEDs, red
        Assert.Equal(49, packets[0][5 + 49]);                             // red of LED 49
        Assert.Equal(new byte[] { 0x32, 1, 50, 10, 1 }, packets[4][..5]);  // second chunk, green
        Assert.Equal(150, packets[4][5]);                                 // green of LED 50
    }
}

public class CommanderProDriverTests
{
    [Fact]
    public void Open_lists_connected_fans_probes_and_rgb_ports_then_sets_duty()
    {
        var dev = new FakeCommanderPro();
        var c = new CommanderPro(dev, ControllerCatalog.Find(0x0C10)!, "ABC");
        c.Open();

        Assert.Equal("0.9.214", c.Firmware);
        Assert.Equal(["ABC:fan1", "ABC:fan2", "ABC:led1", "ABC:led2"], c.Channels.Select(x => x.Id));
        Assert.Equal(["ABC:temp2"], c.Probes.Select(x => x.Id));

        var s = c.Read();
        Assert.Equal(900, s.Rpm["ABC:fan1"]);
        Assert.Equal(33.5, s.Temps["ABC:temp2"], 2);

        c.SetDuties(new Dictionary<string, int> { ["ABC:fan2"] = 5 });   // below the 20% floor
        Assert.Contains(dev.Sent, m => m[0] == 0x23 && m[1] == 1 && m[2] == 20);

        c.Close();
        Assert.Contains(dev.Sent, m => m[0] == 0x23 && m[1] == 0 && m[2] == CommanderPro.ExitFanDuty);
    }

    [Fact]
    public void Read_only_use_never_writes_speeds()
    {
        var dev = new FakeCommanderPro();
        using (var c = new CommanderPro(dev, ControllerCatalog.Find(0x0C10)!, "ABC"))
        {
            c.Open();
            c.Read();
        }
        Assert.DoesNotContain(dev.Sent, m => m[0] is 0x23 or 0x38);
    }

    private sealed class FakeCommanderPro : IHidTransport
    {
        private byte[] _reply = [];
        public List<byte[]> Sent { get; } = [];
        public int OutputLength => 64;
        public void DrainInput() { }
        public void Dispose() { }
        public byte[] Read() => _reply;
        public void Write(ReadOnlySpan<byte> m)
        {
            Sent.Add(m.ToArray());
            var r = new byte[16];
            switch (m[0])
            {
                case 0x02: r[2] = 9; r[3] = 214; break;
                case 0x20: r[1] = 2; r[2] = 1; break;                 // fan 1 PWM, fan 2 DC
                case 0x10: r[2] = 1; break;                           // probe 2 connected
                case 0x21: r[1] = 0x03; r[2] = 0x84; break;           // 900 rpm
                case 0x11: r[1] = 0x0D; r[2] = 0x16; break;           // 33.50 °C
            }
            _reply = r;
        }
    }
}

public class CommanderCoreProtocolTests
{
    [Fact]
    public void Packet_and_write_payload_layout()
    {
        Assert.Equal(new byte[] { 0x08, 0x0D, 0x00, 0x17 }, CommanderCoreProtocol.Packet(CommanderCoreProtocol.CmdSetMode, [0x17]));
        Assert.Equal(new byte[] { 0x05, 0x00, 0x00, 0x00, 0x04, 0x00, 0x01, 0x32, 0x00 },
            CommanderCoreProtocol.WritePayload(CommanderCoreProtocol.TypeHwFixedPercent, [0x01, 0x32, 0x00]));
    }

    [Fact]
    public void Parses_speeds_temps_and_connected()
    {
        Assert.Equal([2400, 800], CommanderCoreProtocol.ParseSpeeds([2, 0x60, 0x09, 0x20, 0x03]));
        var t = CommanderCoreProtocol.ParseTemps([2, 0x00, 0x3D, 0x01, 0x01, 0x00, 0x00]);
        Assert.Equal(31.7, t[0]!.Value, 1);
        Assert.Null(t[1]);
        Assert.Equal([true, false], CommanderCoreProtocol.ParseConnected([2, 0x07, 0x01]));
    }

    [Fact]
    public void Parses_led_counts_only_for_connected_ports()
    {
        // pump: connected, 29 LEDs; fan 1: connected, 34; fan 2: status 3 (nothing), count ignored
        var counts = CommanderCoreProtocol.ParseLedCounts([3, 0x02, 0x00, 29, 0, 0x02, 0x00, 34, 0, 0x03, 0x00, 8, 0]);
        Assert.Equal([29, 34, 0], counts);
    }

    [Fact]
    public void Color_packets_carry_header_once_and_continue()
    {
        var rgb = Enumerable.Range(0, 200).Select(i => (byte)i).ToArray();
        var packets = CommanderCoreProtocol.ColorPackets(rgb, 93);
        Assert.Equal(3, packets.Count);                                     // 6 header + 200 data = 206 bytes
        Assert.Equal(new byte[] { 0x06, 0x00, 202, 0, 0, 0, 0x12, 0x00 }, packets[0][..8]);
        Assert.Equal(new byte[] { 0x07, 0x00 }, packets[1][..2]);
        Assert.Equal(206, packets.Sum(p => p.Length - 2));
    }

    [Fact]
    public void Read_rejects_wrong_data_type()
    {
        Assert.Throws<IOException>(() => CommanderCoreProtocol.ParseRead([0x00, 0x08, 0x00, 0x10, 0x00, 1], CommanderCoreProtocol.TypeSpeeds));
        Assert.Equal(new byte[] { 1 }, CommanderCoreProtocol.ParseRead([0x00, 0x08, 0x00, 0x06, 0x00, 1], CommanderCoreProtocol.TypeSpeeds));
    }

    [Fact]
    public void Duty_tables_only_touch_requested_channels()
    {
        var modes = CommanderCoreProtocol.WithFixedMode([3, 0x02, 0x02, 0x02], [0, 2]);
        Assert.Equal(new byte[] { 3, 0x00, 0x02, 0x00 }, modes);
        var duties = CommanderCoreProtocol.WithDuties([3, 10, 0, 20, 0, 30, 0], new Dictionary<int, int> { [1] = 75, [2] = 150 });
        Assert.Equal(new byte[] { 3, 10, 0, 75, 0, 100, 0 }, duties);
    }
}

public class CommanderCoreDriverTests
{
    [Fact]
    public void Core_with_pump_reports_pump_fans_liquid_and_parks_on_close()
    {
        var dev = new FakeCommanderCore();
        var c = new CommanderCore(dev, ControllerCatalog.Find(0x0C1C)!, "XYZ");
        c.Open();

        Assert.Equal("2.10.219", c.Firmware);
        Assert.Equal(["XYZ:pump", "XYZ:fan1", "XYZ:fan3"], c.Channels.Select(x => x.Id));
        Assert.Equal(LinkKind.AioPump, c.Channels[0].Kind);
        Assert.Equal(["XYZ:liquid"], c.Probes.Select(p => p.Id));

        var s = c.Read();
        Assert.Equal(2400, s.Rpm["XYZ:pump"]);
        Assert.Equal(31.7, s.CoolantC!.Value, 1);

        c.SetDuties(new Dictionary<string, int> { ["XYZ:pump"] = 10, ["XYZ:fan3"] = 40 });
        Assert.Equal(0x00, dev.Endpoint(0x60)[1]);           // pump switched to fixed percent
        Assert.Equal(0x00, dev.Endpoint(0x60)[4]);           // fan 3 (channel 3) switched too
        Assert.Equal(0x02, dev.Endpoint(0x60)[2]);           // fan 1 untouched
        Assert.Equal(CommanderCore.MinPumpDuty, dev.Endpoint(0x61)[1]);
        Assert.Equal(40, dev.Endpoint(0x61)[7]);
        Assert.True(dev.Asleep);                             // every transaction ends in hardware mode

        c.Close();
        Assert.Equal(CommanderCore.ExitPumpDuty, dev.Endpoint(0x61)[1]);
        Assert.Equal(CommanderCore.ExitFanDuty, dev.Endpoint(0x61)[3]);
        Assert.True(dev.Asleep);
    }

    [Fact]
    public void Core_lighting_holds_software_mode_and_releases_on_close()
    {
        var dev = new FakeCommanderCore();
        var c = new CommanderCore(dev, ControllerCatalog.Find(0x0C1C)!, "XYZ", softwareLighting: true);
        c.Open();
        Assert.True(c.SupportsLighting);
        Assert.Equal(29, c.Channels.Single(ch => ch.IsPump).LedCount);
        Assert.Equal(34, c.Channels.Single(ch => ch.Id == "XYZ:fan1").LedCount);

        var red = Enumerable.Repeat(new Rgb(255, 0, 0), 34).ToArray();
        c.WriteColors(new Dictionary<string, Rgb[]> { ["XYZ:fan1"] = red });
        Assert.False(dev.Asleep);                                            // held in software mode
        // pump (29 black) + fan1 (34 red) + fan3 (0 LEDs): fan1 starts after the pump's 29 LEDs
        Assert.Equal((29 + 34) * 3, dev.Colors.Length);
        Assert.Equal(new byte[] { 0, 0, 0, 255, 0, 0 }, dev.Colors[(28 * 3)..(30 * 3)]);

        c.SetDuties(new Dictionary<string, int> { ["XYZ:fan1"] = 55 });
        Assert.False(dev.Asleep);                                            // speed writes don't drop software mode
        Assert.Equal(55, dev.Endpoint(0x18)[3]);                              // software speed: count, ch, mode, duty
        Assert.Equal(55, dev.Endpoint(0x61)[3]);                              // and the hardware table as a fallback

        c.Close();
        Assert.True(dev.Asleep);
    }

    [Fact]
    public void Core_without_lighting_never_streams_colors()
    {
        var dev = new FakeCommanderCore();
        var c = new CommanderCore(dev, ControllerCatalog.Find(0x0C1C)!, "XYZ");
        c.Open();
        Assert.False(c.SupportsLighting);
        c.WriteColors(new Dictionary<string, Rgb[]> { ["XYZ:fan1"] = [new Rgb(1, 2, 3)] });
        Assert.Empty(dev.Colors);
        Assert.True(dev.Asleep);
    }

    [Fact]
    public void Core_xt_has_no_pump()
    {
        var c = new CommanderCore(new FakeCommanderCore(), ControllerCatalog.Find(0x0C2A)!, "XT");
        c.Open();
        Assert.DoesNotContain(c.Channels, ch => ch.IsPump);
        Assert.Equal("XT:fan1", c.Channels[0].Id);           // channel 0 is a fan on the XT
    }

    /// <summary>Simulates the Commander CORE endpoint protocol: reset / set mode / read / write, with wake and sleep.</summary>
    private sealed class FakeCommanderCore : IHidTransport
    {
        private readonly Dictionary<byte, byte[]> _endpoints = new()
        {
            [0x17] = [0x06, 0x00, 7, 0x60, 0x09, 0x20, 0x03, 0, 0, 0x10, 0x03, 0, 0, 0, 0, 0, 0],   // speeds: pump 2400, fan1 800, fan3 784
            [0x21] = [0x10, 0x00, 2, 0x00, 0x3D, 0x01, 0x01, 0x00, 0x00],                       // liquid 31.7 °C, probe 1 absent
            [0x1A] = [0x09, 0x00, 7, 0x07, 0x07, 0x01, 0x07, 0x01, 0x01, 0x01],                    // pump, fan1, fan3 connected
            [0x60] = [0x03, 0x00, 7, 2, 2, 2, 2, 2, 2, 2],
            [0x61] = [0x04, 0x00, 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
            [0x20] = [0x0F, 0x00, 7, 2, 0, 29, 0, 2, 0, 34, 0, 3, 0, 0, 0, 3, 0, 0, 0, 3, 0, 0, 0, 3, 0, 0, 0, 3, 0, 0, 0],
            [0x18] = [0x07, 0x00, 0],
        };
        private List<byte> _colors = [];
        /// <summary>RGB bytes of the last colour frame (without the length/type header).</summary>
        public byte[] Colors => _colors.Count > 6 ? _colors.ToArray()[6..] : [];
        private byte _mode;
        private byte[] _reply = [];
        public bool Asleep { get; private set; } = true;
        public int OutputLength => 96;
        public void DrainInput() { }
        public void Dispose() { }
        public byte[] Read() => _reply;

        /// <summary>Current endpoint data without its type bytes, i.e. [count, values...].</summary>
        public byte[] Endpoint(byte mode) => _endpoints[mode][2..];

        public void Write(ReadOnlySpan<byte> m)
        {
            Assert.Equal(0x08, m[0]);
            byte cmd = m[1];
            byte[] r = [0x00, cmd, 0x00];
            switch (cmd)
            {
                case 0x01: Asleep = m[4] == 0x01; break;
                case 0x02: r = [0x00, cmd, 0x00, 2, 10, 219]; break;
                case 0x0D: Assert.False(Asleep); _mode = m[3]; break;
                case 0x08: r = [0x00, cmd, 0x00, .. _endpoints[_mode]]; break;
                case 0x06 when _mode == 0x22:
                    Assert.False(Asleep);
                    _colors = [.. m[3..]];
                    break;
                case 0x07:
                    Assert.Equal(0x22, _mode);
                    _colors.AddRange(m[3..].ToArray());
                    break;
                case 0x06:
                    Assert.False(Asleep);
                    int len = m[3] | m[4] << 8;                       // data + 2 type bytes
                    _endpoints[_mode] = m.Slice(7, len).ToArray();    // type bytes + data
                    break;
            }
            _reply = r;
        }
    }
}
