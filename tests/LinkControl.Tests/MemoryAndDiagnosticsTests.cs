using System.Text;
using LinkControl.Core.Devices.Memory;
using LinkControl.Core.Diagnostics;
using LinkControl.Core.Lighting;

namespace LinkControl.Tests;

public class CorsairDramProtocolTests
{
    [Fact]
    public void Crc8_matches_the_standard_check_value() =>
        Assert.Equal(0xF4, CorsairDramProtocol.Crc8(Encoding.ASCII.GetBytes("123456789")));   // CRC-8/SMBUS check

    [Fact]
    public void Identifies_only_corsair_register_values()
    {
        Assert.True(CorsairDramProtocol.IsCorsairId(0x1B, 0x04));
        Assert.False(CorsairDramProtocol.IsCorsairId(0x1B, 0x02));
        Assert.False(CorsairDramProtocol.IsCorsairId(-1, 0x04));
        Assert.Equal("Vengeance RGB DDR5", CorsairDramProtocol.FindModel(0x0700)!.Name);
        Assert.Null(CorsairDramProtocol.FindModel(0x1234));
    }

    [Fact]
    public void Direct_packet_layout_and_reverse()
    {
        var leds = Enumerable.Range(0, 12).Select(i => new Rgb((byte)i, (byte)(i + 50), (byte)(i + 100))).ToArray();
        var p = CorsairDramProtocol.DirectPacket(leds, reverse: true);
        Assert.Equal(38, p.Length);                         // 12 * 3 + count + CRC
        Assert.Equal(12, p[0]);
        Assert.Equal(new byte[] { 11, 61, 111 }, p[1..4]);  // reversed: last LED first
        Assert.Equal(CorsairDramProtocol.Crc8(p.AsSpan(0, 37)), p[37]);

        var blocks = CorsairDramProtocol.Blocks(p).ToList();
        Assert.Equal((byte)0x31, blocks[0].Register);
        Assert.Equal(32, blocks[0].Data.Length);
        Assert.Equal((byte)0x32, blocks[1].Register);
        Assert.Equal(6, blocks[1].Data.Length);
    }

    [Fact]
    public void Word_writes_encode_five_bytes_per_step()
    {
        var p = Enumerable.Range(0, 32).Select(i => (byte)(i * 7 + 1)).ToArray();   // 10-LED packet length
        var w = CorsairDramProtocol.WordWrites(p).ToList();
        Assert.Equal(13, w.Count);                                   // 6 full steps (2 writes) + 1 final word
        Assert.Equal((byte)(0x90 | p[2] >> 4), w[0].Register);       // first step: 0x90 + high nibble of byte 2
        Assert.Equal((ushort)(p[0] | p[1] << 8), w[0].Value);
        Assert.Equal((byte)(0xA0 | (p[2] & 0x0F)), w[1].Register);   // low nibble of byte 2
        Assert.Equal((ushort)(p[3] | p[4] << 8), w[1].Value);
        Assert.Equal((byte)(0xA0 | p[7] >> 4), w[2].Register);       // later steps start at 0xA0
        Assert.Equal((byte)0xA0, w[12].Register);                    // last step: bytes 30-31 only, no nibble byte
        Assert.Equal((ushort)(p[30] | p[31] << 8), w[12].Value);
    }

    [Fact]
    public void Word_writes_put_the_high_nibble_in_the_first_register()
    {
        // Packet bytes 0x0A, 0x23, 0x40 (count, R, G of the first LED): 0x40 is split 4 / 0.
        var w = CorsairDramProtocol.WordWrites([0x0A, 0x23, 0x40, 0x99, 0x23]).ToList();
        Assert.Equal(((byte)0x94, (ushort)0x230A), w[0]);
        Assert.Equal(((byte)0xA0, (ushort)0x2399), w[1]);
    }

    [Fact]
    public void Word_writes_with_trailing_nibble_byte_send_zero_second_word()
    {
        var w = CorsairDramProtocol.WordWrites(new byte[38]).ToList();   // 12-LED packet: 7 steps + 3 bytes
        Assert.Equal(16, w.Count);
        Assert.Equal((byte)0xA0, w[^1].Register);
        Assert.Equal(0, w[^1].Value);
    }

    [Fact]
    public void Ten_led_packet_is_one_block()
    {
        var p = CorsairDramProtocol.DirectPacket(new Rgb[10], reverse: false);
        Assert.Single(CorsairDramProtocol.Blocks(p));
    }
}

public class CorsairMemoryTests
{
    [Fact]
    public void Detects_modules_and_writes_colours()
    {
        var bus = new SimulatedSmBus();
        var modules = CorsairMemory.Detect(bus, _ => { });
        Assert.Equal(new byte[] { 0x19, 0x1B }, modules.Select(m => m.Address));
        Assert.All(modules, m => Assert.Equal(10, m.Model.Leds));

        var mem = new CorsairMemory(bus, modules);
        Assert.Equal(2, mem.Channels.Count);
        var red = Enumerable.Repeat(new Rgb(255, 0, 0), 10).ToArray();
        mem.WriteColors(mem.Channels.ToDictionary(c => c.Id, _ => red));
        Assert.Equal(2, bus.Blocks.Count);
        Assert.All(bus.Blocks, b => Assert.Equal((byte)0x31, b.Register));
        Assert.Equal(new byte[] { 10, 255, 0, 0 }, bus.Blocks[0].Data[..4]);

        mem.WriteColors(mem.Channels.ToDictionary(c => c.Id, _ => red));   // immediately again: throttled
        Assert.Equal(2, bus.Blocks.Count);
    }

    [Fact]
    public void Falls_back_to_word_writes_when_block_writes_fail()
    {
        var bus = new SimulatedSmBus(blockWrites: false);
        var mem = new CorsairMemory(bus, CorsairMemory.Detect(bus, _ => { }));
        int switched = 0;
        mem.BlockWritesUnsupported += _ => switched++;
        mem.WriteColors(mem.Channels.ToDictionary(c => c.Id, _ => Enumerable.Repeat(new Rgb(0, 0, 255), 10).ToArray()));
        Assert.Equal(1, switched);
        Assert.Empty(bus.Blocks);
        Assert.Equal(26, bus.Words.Count);                          // 13 word writes per module
        Assert.Equal(0x0A | 0 << 8, bus.Words[0].Value & 0xFF);      // LED count goes out first
    }

    [Fact]
    public void Skips_unknown_products_and_old_protocols()
    {
        Assert.Empty(CorsairMemory.Detect(new SimulatedSmBus(pid: 0x1234), _ => { }));
        Assert.Empty(CorsairMemory.Detect(new SimulatedSmBus(protocol: 3), _ => { }));
    }

    [Fact]
    public void Detection_never_writes_to_addresses_that_failed_the_id_check()
    {
        var bus = new SimulatedSmBus(modules: [0x19]);
        CorsairMemory.Detect(bus, _ => { });
        Assert.All(bus.ByteWrites, w => Assert.Equal(0x19, w.Address));
    }
}

public class DiagnosticsTests
{
    [Fact]
    public void Scrub_removes_user_machine_and_profile_paths()
    {
        var text = @"Failed at C:\Users\Jane Doe\AppData\Roaming\LinkControl\x.json on JANE-PC by jane, also D:\Users\other\f";
        var s = IssueReport.Scrub(text, "jane", "JANE-PC", @"C:\Users\Jane Doe");
        Assert.DoesNotContain("Jane", s, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("JANE-PC", s);
        Assert.DoesNotContain("other", s);
        Assert.Contains(@"%USERPROFILE%\AppData\Roaming\LinkControl", s);
    }

    [Fact]
    public void Issue_url_stays_under_the_limit_and_keeps_newest_log_lines()
    {
        var log = Enumerable.Range(0, 400).Select(i => new LogEntry(DateTime.Now, LogLevel.Info, $"line {i} " + new string('x', 60), null));
        var body = IssueReport.BuildBody("It broke", "0.2.3", ["Hub"], log, maxLogLines: 400);
        var url = IssueReport.BuildUrl("Crash", body);
        Assert.True(url.Length <= IssueReport.MaxUrlLength);
        Assert.StartsWith("https://github.com/newblord/LinkControl/issues/new?title=Crash", url);
        var decoded = Uri.UnescapeDataString(url);
        Assert.Contains("line 399", decoded);
        Assert.DoesNotContain("line 0 ", decoded);
        Assert.Contains("LinkControl 0.2.3", decoded);
    }

    [Fact]
    public void Repeated_errors_are_written_once_per_minute()
    {
        AppLog.UseDirectory(Path.Combine(Path.GetTempPath(), "linkcontrol-test-logs-" + Guid.NewGuid()));
        int before = AppLog.ErrorCount;
        for (int i = 0; i < 5; i++) AppLog.Error("Same failure " + before, new IOException("boom"));
        Assert.Equal(before + 1, AppLog.ErrorCount);
        Assert.Contains(File.ReadAllLines(AppLog.CurrentFile), l => l.Contains("Same failure") && l.Contains("IOException"));
    }
}
