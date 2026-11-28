using LinkControl.Core.Devices.Controllers;
using LinkControl.Core.Devices.Link;
using LinkControl.Core.Lighting;

namespace LinkControl.Core.Devices.Memory;

/// <summary>Minimal SMBus access (return values follow Linux i2c-smbus: negative = error).</summary>
public interface ISmBus
{
    string Name { get; }
    int ReadByteData(byte address, byte command);
    int WriteByteData(byte address, byte command, byte value);
    int WriteBlockData(byte address, byte command, byte[] data);
    int WriteWordData(byte address, byte command, ushort value);
}

/// <summary>
/// Serialises SMBus use. In-process: LibreHardwareMonitor's DIMM temperature reads and our RGB writes share one lock.
/// Across processes: the "Access_SMBUS.HTP.Method" mutex that HWiNFO, OpenRGB and similar tools also take.
/// </summary>
public static class SmBusGate
{
    public static readonly Lock InProcess = new();
    private static Mutex? _global;

    /// <summary>Run <paramref name="body"/> holding both locks; false if another program held the bus too long.</summary>
    public static bool TryRun(Action body, int timeoutMs = 250)
    {
        lock (InProcess)
        {
            bool owned;
            try
            {
                _global ??= new Mutex(false, @"Global\Access_SMBUS.HTP.Method");
                owned = _global.WaitOne(timeoutMs);
            }
            catch (AbandonedMutexException) { owned = true; }
            catch (Exception) { _global = null; owned = false; }   // e.g. no rights to the global namespace
            if (!owned && _global is not null) return false;
            try { body(); return true; }
            finally { if (owned) try { _global?.ReleaseMutex(); } catch { } }
        }
    }
}

public sealed record DramModel(string Name, int Leds, bool Reverse, ushort[] Pids);

/// <summary>
/// Corsair RGB memory (DDR4 Vengeance RGB PRO / RS, Dominator Platinum RGB; DDR5 Vengeance RGB / RS, Dominator
/// Platinum / Titanium RGB). One RGB controller per module on the memory SMBus. Protocol as documented by OpenRGB
/// (CorsairDRAMController): identification registers 0x43/0x44, a 32-byte device-info block, and "direct" colour
/// packets [LED count, R,G,B..., CRC-8] written to registers 0x31 (first 32 bytes) and 0x32 (rest).
/// </summary>
public static class CorsairDramProtocol
{
    /// <summary>DDR4 modules answer at 0x58-0x5F, DDR5 at 0x18-0x1F.</summary>
    public static readonly byte[] Addresses = [.. Enumerable.Range(0x58, 8).Select(a => (byte)a), .. Enumerable.Range(0x18, 8).Select(a => (byte)a)];

    public const byte RegId1 = 0x43, RegId2 = 0x44;
    public const byte RegInfoReset = 0x61, RegInfoStart = 0x21, RegInfoData = 0x40, RegInfoCrc = 0x42;
    public const byte RegDirect1 = 0x31, RegDirect2 = 0x32;
    public const int MinDirectProtocol = 4;

    public static readonly IReadOnlyList<DramModel> Models =
    [
        new("Vengeance RGB PRO DDR4", 10, false, [0x0100, 0x0101]),
        new("Dominator Platinum RGB DDR4", 12, true, [0x0200, 0x0201]),
        new("Vengeance RGB PRO SL DDR4", 10, false, [0x0300, 0x0301]),
        new("Vengeance RGB RS DDR4", 6, false, [0x0400, 0x0401]),
        new("Dominator Platinum RGB DDR5", 12, true, [0x0600, 0x0601]),
        new("Vengeance RGB DDR5", 10, false, [0x0700, 0x0701, 0x0900, 0x0901, 0x0910, 0x0911]),
        new("Dominator Titanium RGB DDR5", 12, true, [0x0800, 0x0801, 0x0810, 0x0811]),
        new("Vengeance RGB DDR5 (Shugo)", 10, false, [0x0A00, 0x0A01, 0x0A10, 0x0A11]),
        new("Vengeance RGB RS DDR5", 6, false, [0x0B00, 0x0B01]),
    ];

    public static bool IsCorsairId(int reg43, int reg44) => reg43 is 0x1A or 0x1B or 0x1C && reg44 is 0x01 or 0x03 or 0x04;

    public static DramModel? FindModel(ushort pid) => Models.FirstOrDefault(m => m.Pids.Contains(pid));

    public sealed record DeviceInfo(ushort Vid, ushort Pid, string Firmware, byte Protocol);

    /// <summary>The 32-byte device-info block: VID (LE) at 0, PID (LE) at 2, firmware at 8-11, protocol version at 28.</summary>
    public static DeviceInfo ParseInfo(ReadOnlySpan<byte> info) => new(
        (ushort)(info[0] | info[1] << 8),
        (ushort)(info[2] | info[3] << 8),
        $"{info[8]}.{info[9]}.{info[10]}.{info[11]}",
        info[28]);

    /// <summary>CRC-8, polynomial 0x07, initial value 0, no reflection (CRC-8/SMBUS).</summary>
    public static byte Crc8(ReadOnlySpan<byte> data)
    {
        byte crc = 0;
        foreach (var b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (byte)((crc & 0x80) != 0 ? crc << 1 ^ 0x07 : crc << 1);
        }
        return crc;
    }

    /// <summary>Direct-mode packet: LED count, RGB per LED (reversed on modules wired back to front), CRC-8.</summary>
    public static byte[] DirectPacket(IReadOnlyList<Rgb> leds, bool reverse)
    {
        int n = leds.Count;
        var p = new byte[n * 3 + 2];
        p[0] = (byte)n;
        for (int i = 0; i < n; i++)
        {
            var c = leds[reverse ? n - 1 - i : i];
            (p[1 + i * 3], p[2 + i * 3], p[3 + i * 3]) = (c.R, c.G, c.B);
        }
        p[^1] = Crc8(p.AsSpan(0, p.Length - 1));
        return p;
    }

    /// <summary>
    /// Word-write encoding for buses without SMBus block writes (e.g. AMD PIIX4 through PawnIO). The packet goes out
    /// in 5-byte steps: a word (bytes 0-1) to register 0x90 on the first step and 0xA0 after, with the HIGH nibble of
    /// byte 2 folded into the register number; then, if byte 2 exists, a word (bytes 3-4) to 0xA0 + the LOW nibble
    /// of byte 2. Missing trailing bytes count as zero.
    /// Verified on Vengeance RGB DDR5 (AMD PIIX4 via PawnIO): with the nibbles the other way round only colours made
    /// of 0x00/0xFF bytes display correctly (their nibbles are symmetric) and everything else turns into a rainbow.
    /// </summary>
    public static IEnumerable<(byte Register, ushort Value)> WordWrites(byte[] packet)
    {
        int i = 0, n = packet.Length;
        bool first = true;
        while (i < n)
        {
            int reg0 = first ? 0x90 : 0xA0;
            first = false;
            int v0 = packet[i++];
            if (i < n) v0 |= packet[i++] << 8;
            int reg1 = 0;
            if (i < n)
            {
                byte nibbles = packet[i++];
                reg0 |= nibbles >> 4;
                reg1 = 0xA0 | nibbles & 0x0F;
            }
            int v1 = 0;
            if (reg1 != 0 && i < n) v1 = packet[i++];
            if (reg1 != 0 && i < n) v1 |= packet[i++] << 8;
            yield return ((byte)reg0, (ushort)v0);
            if (reg1 != 0) yield return ((byte)reg1, (ushort)v1);
        }
    }

    /// <summary>SMBus block writes for a packet: up to 32 bytes to 0x31, the remainder to 0x32.</summary>
    public static IEnumerable<(byte Register, byte[] Data)> Blocks(byte[] packet)
    {
        yield return (RegDirect1, packet[..Math.Min(32, packet.Length)]);
        if (packet.Length > 32) yield return (RegDirect2, packet[32..]);
    }
}

/// <summary>
/// All detected Corsair RGB memory modules, presented as one lighting-only controller (one channel per module),
/// so effects such as rainbow wave run across the modules in order.
/// </summary>
public sealed class CorsairMemory : ICoolingController
{
    /// <summary>
    /// The memory SMBus is slow and shared with the DIMM temperature reads. A frame for two modules takes about 13 ms
    /// with word writes (measured on AMD PIIX4), so ~30 fps (the lighting loop's rate) keeps effects smooth while
    /// leaving more than half the bus free.
    /// </summary>
    public static readonly TimeSpan MinFrameInterval = TimeSpan.FromMilliseconds(30);

    public sealed record Module(byte Address, DramModel Model, string Firmware);

    private readonly ISmBus _bus;
    private readonly List<Module> _modules;
    private DateTime _lastWrite;
    private bool _useWordWrites;   // set once the bus rejects block writes

    public CorsairMemory(ISmBus bus, IReadOnlyList<Module> modules)
    {
        _bus = bus;
        _modules = modules.OrderBy(m => m.Address).ToList();
        Channels = _modules.Select((m, i) => new ControllerChannel(
            $"DRAM:{bus.Name}:{m.Address:X2}", i + 1, $"Memory {i + 1} ({m.Model.Name})", LinkKind.Memory, m.Model.Leds, 0)).ToList();
    }

    public string Name => "Corsair RGB memory";
    public string Firmware => _modules.FirstOrDefault()?.Firmware ?? "?";
    public string Serial => $"DRAM:{_bus.Name}";
    public IReadOnlyList<ControllerChannel> Channels { get; }
    public IReadOnlyList<ControllerProbe> Probes => [];
    public bool SupportsLighting => true;

    /// <summary>
    /// Find modules: read-only ID check at each candidate address, then the device-info block of matching ones.
    /// Only modules with a known product ID, a valid info checksum and direct-colour support (protocol 4+) are used.
    /// </summary>
    public static List<Module> Detect(ISmBus bus, Action<string> log)
    {
        var found = new List<Module>();
        foreach (var addr in CorsairDramProtocol.Addresses)
        {
            int r43 = -1, r44 = -1;
            if (!SmBusGate.TryRun(() =>
                {
                    r43 = bus.ReadByteData(addr, CorsairDramProtocol.RegId1);
                    r44 = r43 < 0 ? -1 : bus.ReadByteData(addr, CorsairDramProtocol.RegId2);
                })) { log($"SMBus busy, skipped memory address 0x{addr:X2}"); continue; }
            Thread.Sleep(10);
            if (!CorsairDramProtocol.IsCorsairId(r43, r44)) continue;

            byte[] info = new byte[32];
            int crc = -1;
            SmBusGate.TryRun(() =>
            {
                bus.WriteByteData(addr, CorsairDramProtocol.RegInfoReset, 0x00);
                bus.WriteByteData(addr, CorsairDramProtocol.RegInfoStart, 0x00);
                for (int i = 0; i < 32; i++) info[i] = (byte)Math.Max(0, bus.ReadByteData(addr, CorsairDramProtocol.RegInfoData));
                crc = bus.ReadByteData(addr, CorsairDramProtocol.RegInfoCrc);
            });
            if (crc < 0 || CorsairDramProtocol.Crc8(info) != crc)
            {
                log($"Memory at 0x{addr:X2}: device info checksum mismatch, skipped");
                continue;
            }
            var di = CorsairDramProtocol.ParseInfo(info);
            var model = CorsairDramProtocol.FindModel(di.Pid);
            if (model is null) { log($"Memory at 0x{addr:X2}: unknown Corsair product 0x{di.Pid:X4}, skipped"); continue; }
            if (di.Protocol < CorsairDramProtocol.MinDirectProtocol)
            {
                log($"Memory at 0x{addr:X2}: {model.Name} uses protocol {di.Protocol}, which has no direct colour mode; skipped");
                continue;
            }
            log($"Memory at 0x{addr:X2}: {model.Name}, firmware {di.Firmware}, protocol {di.Protocol}, {model.Leds} LEDs");
            found.Add(new Module(addr, model, di.Firmware));
        }
        return found;
    }

    /// <summary>Raised once when the bus rejects block writes and the driver switches to word writes.</summary>
    public event Action<int>? BlockWritesUnsupported;

    public void Open() { }
    public ControllerStatus Read() => new(new Dictionary<string, int>(), new Dictionary<string, double>(), null);
    public void SetDuties(IReadOnlyDictionary<string, int> duties) { }
    public void SetLedCount(string channelId, int count) { }

    public void WriteColors(IReadOnlyDictionary<string, Rgb[]> colors)
    {
        if (DateTime.UtcNow - _lastWrite < MinFrameInterval) return;
        _lastWrite = DateTime.UtcNow;
        for (int i = 0; i < _modules.Count; i++)
        {
            if (!colors.TryGetValue(Channels[i].Id, out var leds) || leds.Length < _modules[i].Model.Leds) continue;
            var m = _modules[i];
            var packet = CorsairDramProtocol.DirectPacket(leds[..m.Model.Leds], m.Model.Reverse);
            int result = 0;
            if (!SmBusGate.TryRun(() =>
                {
                    if (!_useWordWrites)
                    {
                        foreach (var (reg, data) in CorsairDramProtocol.Blocks(packet))
                            if ((result = _bus.WriteBlockData(m.Address, reg, data)) < 0) break;
                        if (result >= 0) return;
                        _useWordWrites = true;   // e.g. AMD PIIX4 via PawnIO: no block writes; use the word encoding from now on
                        BlockWritesUnsupported?.Invoke(result);
                    }
                    foreach (var (reg, value) in CorsairDramProtocol.WordWrites(packet))
                        if ((result = _bus.WriteWordData(m.Address, reg, value)) < 0) return;
                })) continue;   // bus busy: the next frame retries
            if (result < 0) throw new IOException($"SMBus write to memory at 0x{m.Address:X2} failed ({result})");
        }
    }

    /// <summary>Modules keep the last colours until power-off; there's nothing to hand back.</summary>
    public void Close() { }
    public void Dispose() { }
}
