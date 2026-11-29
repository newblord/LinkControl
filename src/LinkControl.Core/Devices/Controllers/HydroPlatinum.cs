using LinkControl.Core.Devices.Link;
using LinkControl.Core.Devices.Memory;
using LinkControl.Core.Hid;
using LinkControl.Core.Lighting;

namespace LinkControl.Core.Devices.Controllers;

/// <summary>
/// Hydro Platinum / Hydro PRO XT / iCUE Elite RGB AIO wire format, as documented by liquidctl (hydro_platinum.py).
/// Every message is 64 bytes: <c>0x3F</c>, a sequence byte (<c>seq &lt;&lt; 3 | feature</c>, seq 1..31), the command,
/// data, and a CRC-8 (poly 0x07) over bytes 1..62 in the last byte. Lighting commands have no feature: the command
/// goes in the sequence byte and data starts one byte earlier.
/// </summary>
public static class HydroPlatinumProtocol
{
    public const int Length = 64;
    public const byte Prefix = 0x3F;
    public const byte FeatureCooling = 0b000;
    public const byte FeatureCooling2 = 0b011;   // third fan on 360 mm models
    public const byte CmdGetStatus = 0xFF;
    public const byte CmdSetCooling = 0x14;
    public const byte CmdLighting1 = 0b100, CmdLighting2 = 0b101, CmdLighting3 = 0b110;
    public const int PumpLeds = 16;

    public const byte FanModeProfile = 0x00, FanModeFixedDuty = 0x02;
    public const byte PumpQuiet = 0x00, PumpBalanced = 0x01, PumpExtreme = 0x02;

    private static readonly byte[] CoolingPrefix = [0x00, 0xFF, 0x05, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
    private static readonly int[] FanModeOffset = [8, 14], FanDutyOffset = [13, 19], FanProfileOffset = [27, 41];
    private const int PumpModeOffset = 20, ProfileLengthOffset = 26, ProfilePoints = 7;

    /// <summary>
    /// Liquid-temperature curve the device runs on its own after LinkControl exits (°C, duty %).
    /// Safe on any of these coolers: never below 30%, full speed from 45 °C liquid.
    /// </summary>
    public static readonly (int TempC, int Duty)[] ExitProfile = [(20, 30), (25, 35), (30, 45), (35, 60), (40, 80), (45, 100), (60, 100)];

    /// <summary>Feature command (cooling, status): data from byte 3.</summary>
    public static byte[] Command(int sequence, byte feature, byte command, ReadOnlySpan<byte> data = default)
    {
        var m = new byte[Length];
        m[0] = Prefix;
        m[1] = (byte)(sequence << 3 | feature);
        m[2] = command;
        data[..Math.Min(data.Length, Length - 4)].CopyTo(m.AsSpan(3));
        m[^1] = CorsairDramProtocol.Crc8(m.AsSpan(1, Length - 2));
        return m;
    }

    /// <summary>Lighting command (no feature): the command is in the sequence byte, data from byte 2.</summary>
    public static byte[] Lighting(int sequence, byte command, ReadOnlySpan<byte> data = default)
    {
        var m = new byte[Length];
        m[0] = Prefix;
        m[1] = (byte)(sequence << 3 | command);
        data[..Math.Min(data.Length, Length - 3)].CopyTo(m.AsSpan(2));
        m[^1] = CorsairDramProtocol.Crc8(m.AsSpan(1, Length - 2));
        return m;
    }

    /// <summary>Percent to the device's 0-255 duty.</summary>
    public static byte Duty(int percent) => (byte)Math.Round(Math.Clamp(percent, 0, 100) * 255 / 100.0, MidpointRounding.ToEven);

    /// <summary>The pump runs one of three modes; map a duty onto them (100% = extreme, so fail-safes reach full speed).</summary>
    public static byte PumpMode(int duty) => duty >= 85 ? PumpExtreme : duty >= 60 ? PumpBalanced : PumpQuiet;

    /// <summary>
    /// Cooling payload for up to two fans. A fan with a duty runs fixed duty; a fan with null runs <see cref="ExitProfile"/>
    /// on the liquid temperature. <paramref name="pumpMode"/> 0xFF leaves the pump alone (second payload on 3-fan models).
    /// </summary>
    public static byte[] CoolingData(IReadOnlyList<int?> fanDuties, byte pumpMode)
    {
        var d = new byte[Length - 4];
        CoolingPrefix.CopyTo(d, 0);
        d[ProfileLengthOffset] = ProfilePoints;
        d[PumpModeOffset] = pumpMode;
        for (int i = 0; i < Math.Min(2, fanDuties.Count); i++)
        {
            if (fanDuties[i] is { } duty)
            {
                d[FanModeOffset[i]] = FanModeFixedDuty;
                d[FanDutyOffset[i]] = Duty(duty);
            }
            else
            {
                d[FanModeOffset[i]] = FanModeProfile;
                for (int p = 0; p < ProfilePoints; p++)
                {
                    d[FanProfileOffset[i] + p * 2] = (byte)ExitProfile[p].TempC;
                    d[FanProfileOffset[i] + p * 2 + 1] = Duty(ExitProfile[p].Duty);
                }
            }
        }
        return d;
    }

    public static double LiquidC(byte[] status) => status[8] + status[7] / 255.0;

    /// <summary>Status offsets of each fan's duty byte; its rpm (u16 LE) follows.</summary>
    public static readonly int[] FanStatusOffset = [14, 21, 42];
    public const int PumpStatusOffset = 28;

    public static int Rpm(byte[] status, int offset) => status[offset + 1] | status[offset + 2] << 8;

    public static string Firmware(byte[] reply) => reply.Length > 3 ? $"{reply[2] >> 4}.{reply[2] & 0xF}.{reply[3]}" : "?";

    /// <summary>Colour data as the device wants it: B, G, R per LED, 20 LEDs per lighting command.</summary>
    public static List<(byte Command, byte[] Data)> ColorCommands(ReadOnlySpan<Rgb> leds, int ledCount)
    {
        var bgr = new byte[ledCount * 3];
        for (int i = 0; i < Math.Min(leds.Length, ledCount); i++)
            (bgr[i * 3], bgr[i * 3 + 1], bgr[i * 3 + 2]) = (leds[i].B, leds[i].G, leds[i].R);
        var list = new List<(byte, byte[])> { (CmdLighting1, bgr[..Math.Min(60, bgr.Length)]) };
        if (ledCount > 20) list.Add((CmdLighting2, bgr[60..Math.Min(120, bgr.Length)]));
        if (ledCount > 40) list.Add((CmdLighting3, bgr[120..]));
        return list;
    }

    /// <summary>One-time lighting setup sent before the first colours (liquidctl: "magic values that work").</summary>
    public static readonly (byte Command, byte[] Data)[] LightingInit =
    [
        (0b001, Convert.FromHexString("0101ffffffffffffffffffffffffff7f7f7f7fff00ffffffff00ffffffff00ffffffff00ffffffff00ffffffff00ffffffffffffffffffffffffffffff")),
        (0b010, Convert.FromHexString("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f2021222324252627ffffffffffffffffffffffffffffffffffffffffff")),
        (0b011, Convert.FromHexString("28292a2b2c2d2e2f303132333435363738393a3b3c3d3e3f404142434445464748494a4b4c4d4e4fffffffffffffffffffffffffffffffffffffffffff")),
    ];
}

/// <summary>
/// Hydro Platinum (H100i / H115i / H100i SE), Hydro PRO XT and iCUE Elite RGB AIOs: pump, 2 or 3 fans, the liquid sensor
/// and the pump cap's 16 LEDs (plus the fan LEDs on the Platinum models).
/// The pump only has quiet / balanced / extreme modes, so its duty is mapped onto those. Settings stay in the device;
/// on exit the fans are handed a liquid-temperature curve the AIO runs by itself, and the pump goes to balanced.
/// </summary>
public sealed class HydroPlatinum : ICoolingController
{
    private static readonly TimeSpan MinFrameInterval = TimeSpan.FromMilliseconds(33);

    private readonly IHidTransport _io;
    private readonly ControllerModel _model;
    private readonly Lock _lock = new();
    private List<ControllerChannel> _channels = [];
    private int _sequence;
    private int?[] _fanDuty;
    private byte _pumpMode = HydroPlatinumProtocol.PumpBalanced;
    private string? _lastCooling;
    private DateTime _lastCoolingWrite;
    private DateTime _lastFrame;
    private bool _lightingReady;
    private bool _controlled;
    private bool _closed;

    public HydroPlatinum(IHidTransport io, ControllerModel model, string serial)
    {
        _io = io;
        _model = model;
        Serial = serial;
        _fanDuty = new int?[model.Fans];
    }

    public string Name => _model.Name;
    public string Firmware { get; private set; } = "?";
    public string Serial { get; }
    public IReadOnlyList<ControllerChannel> Channels => _channels;
    public IReadOnlyList<ControllerProbe> Probes { get; private set; } = [];
    public bool SupportsLighting => true;
    private string LiquidId => $"{Serial}:liquid";
    private int LedCount => HydroPlatinumProtocol.PumpLeds + _model.Fans * _model.FanLeds;

    public void Open()
    {
        var status = Status();
        Firmware = HydroPlatinumProtocol.Firmware(status);
        var channels = new List<ControllerChannel>
        {
            new($"{Serial}:pump", 0, "Pump", LinkKind.AioPump, HydroPlatinumProtocol.PumpLeds, MinDuty: 0),
        };
        for (int i = 0; i < _model.Fans; i++)
            channels.Add(new($"{Serial}:fan{i + 1}", i + 1, $"Fan {i + 1}", LinkKind.Fan, _model.FanLeds, MinDuty: 20));
        _channels = channels;
        Probes = [new ControllerProbe(LiquidId, "Liquid temperature")];
    }

    public ControllerStatus Read()
    {
        var s = Status();
        var rpm = new Dictionary<string, int> { [$"{Serial}:pump"] = HydroPlatinumProtocol.Rpm(s, HydroPlatinumProtocol.PumpStatusOffset) };
        for (int i = 0; i < _model.Fans; i++)
            rpm[$"{Serial}:fan{i + 1}"] = HydroPlatinumProtocol.Rpm(s, HydroPlatinumProtocol.FanStatusOffset[i]);
        double liquid = Math.Round(HydroPlatinumProtocol.LiquidC(s), 1);
        return new ControllerStatus(rpm, new Dictionary<string, double> { [LiquidId] = liquid }, liquid);
    }

    public void SetDuties(IReadOnlyDictionary<string, int> duties)
    {
        bool any = false;
        foreach (var ch in _channels)
        {
            if (!duties.TryGetValue(ch.Id, out var d)) continue;
            any = true;
            if (ch.IsPump) _pumpMode = HydroPlatinumProtocol.PumpMode(d);
            else _fanDuty[ch.Index - 1] = Math.Clamp(d, ch.MinDuty, 100);
        }
        if (!any) return;
        _controlled = true;
        // Settings live in the device; rewrite on change, plus a periodic refresh.
        string key = $"{_pumpMode}:{string.Join(",", _fanDuty)}";
        if (key == _lastCooling && DateTime.UtcNow - _lastCoolingWrite < TimeSpan.FromSeconds(10)) return;
        // Fans never set by LinkControl keep running the device-side curve.
        SendCooling(_fanDuty, _pumpMode);
        _lastCooling = key;
        _lastCoolingWrite = DateTime.UtcNow;
    }

    public void WriteColors(IReadOnlyDictionary<string, Rgb[]> colors)
    {
        if (DateTime.UtcNow - _lastFrame < MinFrameInterval) return;
        _lastFrame = DateTime.UtcNow;
        var leds = new Rgb[LedCount];
        int offset = 0;
        foreach (var ch in _channels.Where(c => c.LedCount > 0))
        {
            if (colors.TryGetValue(ch.Id, out var c))
                Array.Copy(c, 0, leds, offset, Math.Min(c.Length, ch.LedCount));
            offset += ch.LedCount;
        }
        lock (_lock)
        {
            if (!_lightingReady)
            {
                foreach (var (cmd, data) in HydroPlatinumProtocol.LightingInit)
                    Transact(HydroPlatinumProtocol.Lighting(NextSequence(), cmd, data));
                _lightingReady = true;
            }
            foreach (var (cmd, data) in HydroPlatinumProtocol.ColorCommands(leds, LedCount))
                Transact(HydroPlatinumProtocol.Lighting(NextSequence(), cmd, data));
        }
    }

    public void SetLedCount(string channelId, int count) { }   // fixed per model

    public void Close()
    {
        if (_closed || !_controlled) return;
        _closed = true;
        try { SendCooling(new int?[_model.Fans], HydroPlatinumProtocol.PumpBalanced); } catch { }
    }

    public void Dispose()
    {
        try { Close(); } catch { }
        _io.Dispose();
    }

    // ---------------------------------------------------------------- transport

    private byte[] Status()
    {
        lock (_lock) return Transact(HydroPlatinumProtocol.Command(NextSequence(), HydroPlatinumProtocol.FeatureCooling, HydroPlatinumProtocol.CmdGetStatus));
    }

    private void SendCooling(int?[] fanDuties, byte pumpMode)
    {
        lock (_lock)
        {
            if (fanDuties.Length > 2)
                Transact(HydroPlatinumProtocol.Command(NextSequence(), HydroPlatinumProtocol.FeatureCooling2, HydroPlatinumProtocol.CmdSetCooling,
                    HydroPlatinumProtocol.CoolingData(fanDuties[2..], 0xFF)));
            var reply = Transact(HydroPlatinumProtocol.Command(NextSequence(), HydroPlatinumProtocol.FeatureCooling, HydroPlatinumProtocol.CmdSetCooling,
                HydroPlatinumProtocol.CoolingData(fanDuties, pumpMode)));
            Firmware = HydroPlatinumProtocol.Firmware(reply);
        }
    }

    private int NextSequence() => _sequence = _sequence % 31 + 1;

    private byte[] Transact(byte[] message)
    {
        _io.DrainInput();
        _io.Write(message);
        var reply = _io.Read();
        if (reply.Length < 45) throw new IOException($"{Name}: short reply ({reply.Length} bytes)");
        return reply;
    }
}
