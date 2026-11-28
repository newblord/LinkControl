using LinkControl.Core.Devices.Link;
using LinkControl.Core.Hid;
using LinkControl.Core.Lighting;

namespace LinkControl.Core.Devices.Controllers;

/// <summary>
/// Commander PRO / Lighting Node PRO / Lighting Node CORE wire format: 64-byte command, 16-byte reply.
/// Byte 0 of the command is the opcode; byte 0 of the reply is a status byte and data starts at byte 1.
/// Protocol as documented by liquidctl (commander_pro.py) and OpenRGB (CorsairLightingNode).
/// </summary>
public static class CommanderProProtocol
{
    public const byte GetFirmware = 0x02;
    public const byte GetTempConfig = 0x10;
    public const byte GetTemp = 0x11;
    public const byte GetFanModes = 0x20;
    public const byte GetFanRpm = 0x21;
    public const byte SetFanDuty = 0x23;
    public const byte LedDirect = 0x32;
    public const byte LedCommit = 0x33;
    public const byte LedBegin = 0x34;
    public const byte LedReset = 0x37;
    public const byte LedPortState = 0x38;

    public const byte PortHardware = 0x01;
    public const byte PortSoftware = 0x02;

    /// <summary>LEDs per direct-colour packet (one colour plane per packet).</summary>
    public const int LedsPerPacket = 50;

    public enum FanMode : byte { Disconnected = 0, Dc = 1, Pwm = 2 }

    public static string ParseFirmware(byte[] r) => r.Length >= 4 ? $"{r[1]}.{r[2]}.{r[3]}" : "?";

    /// <summary>Which of the 4 temperature probe inputs have a probe attached.</summary>
    public static bool[] ParseTempConfig(byte[] r) =>
        Enumerable.Range(0, 4).Select(i => r.Length > i + 1 && r[i + 1] == 0x01).ToArray();

    /// <summary>Detected mode of the 6 fan headers.</summary>
    public static FanMode[] ParseFanModes(byte[] r) =>
        Enumerable.Range(0, 6).Select(i => r.Length > i + 1 ? (FanMode)(r[i + 1] & 0x03) : FanMode.Disconnected).ToArray();

    /// <summary>Temperature reply: big-endian hundredths of a degree.</summary>
    public static double ParseTemp(byte[] r) => r.Length >= 3 ? (r[1] << 8 | r[2]) / 100.0 : double.NaN;

    /// <summary>Fan speed reply: big-endian rpm.</summary>
    public static int ParseRpm(byte[] r) => r.Length >= 3 ? r[1] << 8 | r[2] : 0;

    /// <summary>Direct-mode colour packets for one port: R, G and B planes in chunks of 50 LEDs. Follow with a commit.</summary>
    public static IEnumerable<byte[]> DirectPackets(byte port, IReadOnlyList<Rgb> leds)
    {
        for (int start = 0; start < leds.Count; start += LedsPerPacket)
        {
            int count = Math.Min(LedsPerPacket, leds.Count - start);
            for (byte plane = 0; plane < 3; plane++)
            {
                var p = new byte[5 + count];
                p[0] = LedDirect;
                p[1] = port;
                p[2] = (byte)start;
                p[3] = (byte)count;
                p[4] = plane;
                for (int i = 0; i < count; i++)
                {
                    var c = leds[start + i];
                    p[5 + i] = plane switch { 0 => c.R, 1 => c.G, _ => c.B };
                }
                yield return p;
            }
        }
    }
}

/// <summary>
/// Commander PRO (6 fan headers, 4 temperature probes, 2 ARGB ports) and the Lighting Node PRO / CORE (ARGB only).
/// Fan duty set here persists in the device until it is power-cycled, so <see cref="Close"/> parks the fans at a safe fixed duty.
/// ARGB LED counts can't be read from the device; they come from settings (default <see cref="DefaultLedCount"/>).
/// </summary>
public sealed class CommanderPro : ICoolingController
{
    public const int DefaultLedCount = 30;
    public const int ExitFanDuty = 60;
    /// <summary>Per port; the device addresses LEDs with a byte offset in packets of 50.</summary>
    public const int MaxLeds = 204;

    private readonly IHidTransport _io;
    private readonly ControllerModel _model;
    private readonly Func<string, int?> _ledCount;
    private readonly Lock _lock = new();
    private List<ControllerChannel> _channels = [];
    private List<(ControllerProbe Probe, byte Index)> _probes = [];
    private bool _lightingStarted;
    private bool _closed;
    private bool _controlled;   // only park the device if LinkControl actually changed something

    public CommanderPro(IHidTransport io, ControllerModel model, string serial, Func<string, int?>? ledCount = null)
    {
        _io = io;
        _model = model;
        Serial = serial;
        _ledCount = ledCount ?? (_ => null);
    }

    public string Name => _model.Name;
    public string Firmware { get; private set; } = "?";
    public string Serial { get; }
    public IReadOnlyList<ControllerChannel> Channels => _channels;
    public IReadOnlyList<ControllerProbe> Probes => _probes.Select(p => p.Probe).ToList();
    public bool SupportsLighting => _model.LedPorts > 0;

    public void Open()
    {
        Firmware = CommanderProProtocol.ParseFirmware(Exchange(CommanderProProtocol.GetFirmware));
        var channels = new List<ControllerChannel>();
        if (_model.Fans > 0)
        {
            var modes = CommanderProProtocol.ParseFanModes(Exchange(CommanderProProtocol.GetFanModes));
            for (int i = 0; i < _model.Fans; i++)
            {
                if (modes[i] == CommanderProProtocol.FanMode.Disconnected) continue;
                string kind = modes[i] == CommanderProProtocol.FanMode.Pwm ? "4-pin" : "3-pin";
                channels.Add(new($"{Serial}:fan{i + 1}", i + 1, $"Fan {i + 1} ({kind})", LinkKind.Fan, 0, MinDuty: 20));
            }

            var probes = CommanderProProtocol.ParseTempConfig(Exchange(CommanderProProtocol.GetTempConfig));
            _probes = probes.Select((on, i) => (on, i)).Where(x => x.on)
                .Select(x => (new ControllerProbe($"{Serial}:temp{x.i + 1}", $"Temp probe {x.i + 1}"), (byte)x.i)).ToList();
        }
        for (int p = 0; p < _model.LedPorts; p++)
        {
            string id = $"{Serial}:led{p + 1}";
            int leds = Math.Clamp(_ledCount(id) ?? DefaultLedCount, 0, MaxLeds);
            channels.Add(new(id, p + 1, $"RGB port {p + 1}", LinkKind.LedStrip, leds, MinDuty: 0));
        }
        _channels = channels;
    }

    public ControllerStatus Read()
    {
        var rpm = new Dictionary<string, int>();
        var temps = new Dictionary<string, double>();
        foreach (var ch in _channels.Where(c => c.Kind == LinkKind.Fan))
            rpm[ch.Id] = CommanderProProtocol.ParseRpm(Exchange(CommanderProProtocol.GetFanRpm, (byte)(ch.Index - 1)));
        foreach (var (probe, index) in _probes)
        {
            double t = CommanderProProtocol.ParseTemp(Exchange(CommanderProProtocol.GetTemp, index));
            if (t is > -40 and < 150) temps[probe.Id] = t;
        }
        return new ControllerStatus(rpm, temps, null);
    }

    public void SetDuties(IReadOnlyDictionary<string, int> duties)
    {
        _controlled = true;
        foreach (var ch in _channels.Where(c => c.Kind == LinkKind.Fan))
            if (duties.TryGetValue(ch.Id, out var d))
                Exchange(CommanderProProtocol.SetFanDuty, (byte)(ch.Index - 1), (byte)Math.Clamp(d, ch.MinDuty, 100));
    }

    public void WriteColors(IReadOnlyDictionary<string, Rgb[]> colors)
    {
        if (!SupportsLighting) return;
        _controlled = true;
        if (!_lightingStarted)
        {
            foreach (var ch in _channels.Where(c => c.Kind == LinkKind.LedStrip))
            {
                byte port = (byte)(ch.Index - 1);
                Exchange(CommanderProProtocol.LedReset, port);
                Exchange(CommanderProProtocol.LedBegin, port);
                Exchange(CommanderProProtocol.LedPortState, port, CommanderProProtocol.PortSoftware);
            }
            _lightingStarted = true;
        }
        foreach (var ch in _channels.Where(c => c.Kind == LinkKind.LedStrip))
            if (colors.TryGetValue(ch.Id, out var leds) && leds.Length > 0)
                foreach (var packet in CommanderProProtocol.DirectPackets((byte)(ch.Index - 1), leds))
                    Exchange(packet);
        Exchange(CommanderProProtocol.LedCommit, 0xFF);
    }

    public void SetLedCount(string channelId, int count)
    {
        lock (_lock)
            _channels = _channels.Select(c => c.Id == channelId && c.Kind == LinkKind.LedStrip
                ? c with { LedCount = Math.Clamp(count, 0, MaxLeds) } : c).ToList();
    }

    public void Close()
    {
        if (_closed || !_controlled) return;
        _closed = true;
        foreach (var ch in _channels.Where(c => c.Kind == LinkKind.Fan))
            try { Exchange(CommanderProProtocol.SetFanDuty, (byte)(ch.Index - 1), ExitFanDuty); } catch { }
        if (_lightingStarted)
            foreach (var ch in _channels.Where(c => c.Kind == LinkKind.LedStrip))
                try { Exchange(CommanderProProtocol.LedPortState, (byte)(ch.Index - 1), CommanderProProtocol.PortHardware); } catch { }
        _lightingStarted = false;
    }

    public void Dispose()
    {
        try { Close(); } catch { }
        _io.Dispose();
    }

    private byte[] Exchange(byte opcode, params byte[] data) => Exchange([opcode, .. data]);

    private byte[] Exchange(byte[] message)
    {
        lock (_lock)
        {
            _io.DrainInput();
            _io.Write(message);
            var reply = _io.Read();
            if (reply.Length == 0) throw new IOException($"{Name}: no reply to command 0x{message[0]:X2}");
            return reply;
        }
    }
}
