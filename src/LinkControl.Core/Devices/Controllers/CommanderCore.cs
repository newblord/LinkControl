using LinkControl.Core.Devices.Link;
using LinkControl.Core.Hid;
using LinkControl.Core.Lighting;

namespace LinkControl.Core.Devices.Controllers;

/// <summary>
/// Commander CORE / CORE XT / ST wire format, as documented by liquidctl (commander_core.py).
/// Every command is <c>0x08, command bytes, data</c>; the reply echoes the first command byte at index 1.
/// Data is read and written through "endpoints": reset, open endpoint (set mode), then read or write.
/// The device is woken into software mode for each transaction and put back to sleep (hardware mode) after it,
/// so the fixed duties written here keep running if LinkControl stops.
/// </summary>
public static class CommanderCoreProtocol
{
    public static readonly byte[] CmdWake = [0x01, 0x03, 0x00, 0x02];
    public static readonly byte[] CmdSleep = [0x01, 0x03, 0x00, 0x01];
    public static readonly byte[] CmdFirmware = [0x02, 0x13];
    public static readonly byte[] CmdReset = [0x05, 0x01, 0x00];
    public static readonly byte[] CmdSetMode = [0x0D, 0x00];
    public static readonly byte[] CmdRead = [0x08, 0x00];
    public static readonly byte[] CmdWrite = [0x06, 0x00];

    public static readonly byte[] ModeSpeeds = [0x17];
    public static readonly byte[] ModeTemps = [0x21];
    public static readonly byte[] ModeConnected = [0x1A];
    public static readonly byte[] ModeHwSpeedMode = [0x60, 0x6D];
    public static readonly byte[] ModeHwFixedPercent = [0x61, 0x6D];

    public static readonly byte[] TypeSpeeds = [0x06, 0x00];
    public static readonly byte[] TypeTemps = [0x10, 0x00];
    public static readonly byte[] TypeConnected = [0x09, 0x00];
    public static readonly byte[] TypeHwSpeedMode = [0x03, 0x00];
    public static readonly byte[] TypeHwFixedPercent = [0x04, 0x00];

    // Software mode (used only while LinkControl drives the lighting). Speed and colour formats are the
    // same as the iCUE LINK hub's, which shares this protocol family.
    public static readonly byte[] ModeLedCount = [0x20];
    public static readonly byte[] TypeLedCount = [0x0F, 0x00];
    public static readonly byte[] ModeSwSpeed = [0x18];
    public static readonly byte[] TypeSwSpeed = [0x07, 0x00];
    public static readonly byte[] ModeColor = [0x22];
    public static readonly byte[] TypeColor = [0x12, 0x00];
    public static readonly byte[] CmdWriteColorNext = [0x07, 0x00];
    public const ushort LedPortConnected = 0x0002;

    public const byte SpeedModeFixedPercent = 0x00;
    public const byte FanConnected = 0x07;

    public static byte[] Packet(ReadOnlySpan<byte> command, ReadOnlySpan<byte> data = default) => [0x08, .. command, .. data];

    /// <summary>Payload for an endpoint write: u16 LE length (data + type), two zero bytes, data type, data.</summary>
    public static byte[] WritePayload(ReadOnlySpan<byte> dataType, ReadOnlySpan<byte> data)
    {
        int len = data.Length + dataType.Length;
        return [(byte)len, (byte)(len >> 8), 0, 0, .. dataType, .. data];
    }

    /// <summary>Data part of an endpoint read reply; throws if the endpoint returned a different data type.</summary>
    public static byte[] ParseRead(byte[] reply, ReadOnlySpan<byte> dataType)
    {
        if (reply.Length < 5 || reply[3] != dataType[0] || reply[4] != dataType[1])
            throw new IOException($"Commander CORE: unexpected data type {(reply.Length >= 5 ? $"{reply[3]:X2}{reply[4]:X2}" : "(short reply)")}");
        return reply[5..];
    }

    public static string ParseFirmware(byte[] reply) => reply.Length >= 6 ? $"{reply[3]}.{reply[4]}.{reply[5]}" : "?";

    /// <summary>Speeds: count, then u16 LE rpm per channel.</summary>
    public static int[] ParseSpeeds(byte[] data)
    {
        int n = data.Length > 0 ? data[0] : 0;
        return Enumerable.Range(0, n).Where(i => 2 + i * 2 < data.Length)
            .Select(i => data[1 + i * 2] | data[2 + i * 2] << 8).ToArray();
    }

    /// <summary>Temperatures: count, then per probe a status byte (0 = connected) and u16 LE tenths of a degree.</summary>
    public static double?[] ParseTemps(byte[] data)
    {
        int n = data.Length > 0 ? data[0] : 0;
        var result = new double?[n];
        for (int i = 0; i < n; i++)
        {
            int o = 1 + i * 3;
            if (o + 2 >= data.Length) break;
            result[i] = data[o] == 0x00 ? (data[o + 1] | data[o + 2] << 8) / 10.0 : null;
        }
        return result;
    }

    /// <summary>Connected-fan table: count, then one status byte per channel (0x07 = fan present).</summary>
    public static bool[] ParseConnected(byte[] data)
    {
        int n = data.Length > 0 ? data[0] : 0;
        return Enumerable.Range(0, n).Select(i => 1 + i < data.Length && data[1 + i] == FanConnected).ToArray();
    }

    /// <summary>LED counts per channel: count, then per channel u16 LE status (2 = LEDs connected) and u16 LE LED count.</summary>
    public static int[] ParseLedCounts(byte[] data)
    {
        int n = data.Length > 0 ? data[0] : 0;
        var result = new int[n];
        for (int i = 0; i < n; i++)
        {
            int o = 1 + i * 4;
            if (o + 3 >= data.Length) break;
            int status = data[o] | data[o + 1] << 8;
            result[i] = status == LedPortConnected ? data[o + 2] | data[o + 3] << 8 : 0;
        }
        return result;
    }

    /// <summary>
    /// Colour write as command packets (without the 0x08 prefix): the first carries the length header and data type,
    /// the rest continue it. <paramref name="maxData"/> is the room left in a report after prefix and command bytes.
    /// </summary>
    public static List<byte[]> ColorPackets(ReadOnlySpan<byte> rgb, int maxData)
    {
        var payload = WritePayload(TypeColor, rgb);
        var packets = new List<byte[]>();
        for (int o = 0; o < payload.Length; o += maxData)
            packets.Add([.. (o == 0 ? CmdWrite : CmdWriteColorNext), .. payload.AsSpan(o, Math.Min(maxData, payload.Length - o))]);
        return packets;
    }

    /// <summary>Speed-mode table with the given channels switched to fixed percent.</summary>
    public static byte[] WithFixedMode(byte[] current, IEnumerable<int> channels)
    {
        int n = current[0];
        var data = current[..Math.Min(current.Length, n + 1)];
        foreach (var ch in channels) if (ch < n) data[1 + ch] = SpeedModeFixedPercent;
        return data;
    }

    /// <summary>Fixed-percent table with new duties for the given channels.</summary>
    public static byte[] WithDuties(byte[] current, IReadOnlyDictionary<int, int> duties)
    {
        int n = current[0];
        var data = current[..Math.Min(current.Length, n * 2 + 1)];
        foreach (var (ch, duty) in duties)
        {
            if (ch >= n) continue;
            int d = Math.Clamp(duty, 0, 100);
            data[1 + ch * 2] = (byte)d;
            data[2 + ch * 2] = 0;
        }
        return data;
    }
}

/// <summary>
/// Commander CORE (ships with Elite Capellix / Elite LCD AIOs: pump + 6 fans), Commander ST, and Commander CORE XT (6 fans).
/// Lighting is optional (<c>softwareLighting</c>): when on, the device is kept in software mode so LinkControl can stream
/// colours, and fan/pump speeds are sent as software commands too. When off, it only wakes for each transaction and the
/// ARGB keeps running the lighting stored in the device.
/// </summary>
public sealed class CommanderCore : ICoolingController
{
    public const int ExitFanDuty = 60;
    public const int ExitPumpDuty = 100;
    public const int MinPumpDuty = 50;

    private readonly IHidTransport _io;
    private readonly ControllerModel _model;
    private readonly Lock _lock = new();
    private List<ControllerChannel> _channels = [];
    private List<(ControllerProbe Probe, int Index)> _probes = [];
    private Dictionary<int, int> _lastWritten = [];
    private DateTime _lastWrite;
    private bool _closed;
    private bool _controlled;   // only park the device if LinkControl actually changed its speeds
    private readonly bool _softwareLighting;
    private int[] _ledCounts = [];
    private bool _awake;        // held in software mode for lighting

    public CommanderCore(IHidTransport io, ControllerModel model, string serial, bool softwareLighting = false)
    {
        _io = io;
        _model = model;
        Serial = serial;
        _softwareLighting = softwareLighting;
    }

    public string Name => _model.Name;
    public string Firmware { get; private set; } = "?";
    public string Serial { get; }
    public IReadOnlyList<ControllerChannel> Channels => _channels;
    public IReadOnlyList<ControllerProbe> Probes => _probes.Select(p => p.Probe).ToList();
    private string LiquidId => $"{Serial}:liquid";
    public bool SupportsLighting => _softwareLighting && _ledCounts.Any(n => n > 0);

    public void Open() => Session(() =>
    {
        Firmware = CommanderCoreProtocol.ParseFirmware(Send(CommanderCoreProtocol.CmdFirmware));
        var speeds = CommanderCoreProtocol.ParseSpeeds(ReadEndpoint(CommanderCoreProtocol.ModeSpeeds, CommanderCoreProtocol.TypeSpeeds));
        bool[] connected;
        try { connected = CommanderCoreProtocol.ParseConnected(ReadEndpoint(CommanderCoreProtocol.ModeConnected, CommanderCoreProtocol.TypeConnected)); }
        catch (IOException) { connected = speeds.Select(s => s > 0).ToArray(); }

        if (_softwareLighting)
        {
            try { _ledCounts = CommanderCoreProtocol.ParseLedCounts(ReadEndpoint(CommanderCoreProtocol.ModeLedCount, CommanderCoreProtocol.TypeLedCount)); }
            catch (IOException) { _ledCounts = []; }
        }
        int Leds(int i) => i < _ledCounts.Length ? _ledCounts[i] : 0;

        var channels = new List<ControllerChannel>();
        for (int i = 0; i < speeds.Length; i++)
        {
            bool pump = _model.HasPump && i == 0;
            // The pump is always listed; fans only when the controller reports one (or it is spinning).
            if (!pump && !(i < connected.Length && connected[i]) && speeds[i] == 0) continue;
            int number = _model.HasPump ? i : i + 1;
            channels.Add(pump
                ? new($"{Serial}:pump", i, "Pump", LinkKind.AioPump, Leds(i), MinPumpDuty)
                : new($"{Serial}:fan{number}", i, $"Fan {number}", LinkKind.Fan, Leds(i), MinDuty: 20));
        }
        _channels = channels;

        var temps = CommanderCoreProtocol.ParseTemps(ReadEndpoint(CommanderCoreProtocol.ModeTemps, CommanderCoreProtocol.TypeTemps));
        // CORE / ST: input 0 is the AIO's liquid sensor and inputs 1+ are probes; CORE XT: all inputs are probes.
        _probes = temps.Select((t, i) => (t, i)).Where(x => x.t is not null)
            .Select(x =>
            {
                if (_model.HasPump && x.i == 0) return (new ControllerProbe(LiquidId, "Liquid temperature"), x.i);
                int n = _model.HasPump ? x.i : x.i + 1;
                return (new ControllerProbe($"{Serial}:temp{n}", $"Temp probe {n}"), x.i);
            })
            .ToList();
    });

    public ControllerStatus Read()
    {
        int[] speeds = [];
        double?[] temps = [];
        Session(() =>
        {
            speeds = CommanderCoreProtocol.ParseSpeeds(ReadEndpoint(CommanderCoreProtocol.ModeSpeeds, CommanderCoreProtocol.TypeSpeeds));
            temps = CommanderCoreProtocol.ParseTemps(ReadEndpoint(CommanderCoreProtocol.ModeTemps, CommanderCoreProtocol.TypeTemps));
        });
        var rpm = _channels.Where(c => c.Index < speeds.Length).ToDictionary(c => c.Id, c => speeds[c.Index]);
        var t = new Dictionary<string, double>();
        foreach (var (probe, i) in _probes)
            if (i < temps.Length && temps[i] is { } v) t[probe.Id] = v;
        double? coolant = t.TryGetValue(LiquidId, out var liquid) ? liquid : null;
        return new ControllerStatus(rpm, t, coolant);
    }

    public void SetDuties(IReadOnlyDictionary<string, int> duties)
    {
        var byIndex = new Dictionary<int, int>();
        foreach (var ch in _channels)
            if (duties.TryGetValue(ch.Id, out var d)) byIndex[ch.Index] = Math.Clamp(d, ch.MinDuty, 100);
        if (byIndex.Count == 0) return;
        _controlled = true;
        // While held in software mode the device takes software speed commands, sent every tick as a keepalive.
        // The hardware table below is still kept current so the fans hold their speed if software mode times out.
        if (_awake)
        {
            var sw = byIndex.ToDictionary(kv => (byte)kv.Key, kv => (byte)kv.Value);
            // Best effort: if the firmware rejects it, the hardware table written below still sets the speed.
            try { lock (_lock) WriteEndpoint(CommanderCoreProtocol.ModeSwSpeed, CommanderCoreProtocol.TypeSwSpeed, LinkProtocol.SpeedData(sw)); }
            catch (IOException) { }
        }
        // Duties live in device RAM; rewrite only on change, plus a periodic refresh.
        bool changed = byIndex.Count != _lastWritten.Count || byIndex.Any(kv => _lastWritten.GetValueOrDefault(kv.Key, -1) != kv.Value);
        if (!changed && DateTime.UtcNow - _lastWrite < TimeSpan.FromSeconds(30)) return;
        Session(() => WriteFixed(byIndex));
        _lastWritten = byIndex;
        _lastWrite = DateTime.UtcNow;
    }

    public void WriteColors(IReadOnlyDictionary<string, Rgb[]> colors)
    {
        if (!SupportsLighting) return;
        // All LED-bearing channels in index order; unknown or missing channels stay black.
        var rgb = new byte[_ledCounts.Sum() * 3];
        int offset = 0;
        for (int i = 0; i < _ledCounts.Length; i++)
        {
            var ch = _channels.FirstOrDefault(c => c.Index == i);
            if (ch is not null && colors.TryGetValue(ch.Id, out var leds))
                for (int j = 0; j < Math.Min(leds.Length, _ledCounts[i]); j++)
                    (rgb[offset + j * 3], rgb[offset + j * 3 + 1], rgb[offset + j * 3 + 2]) = (leds[j].R, leds[j].G, leds[j].B);
            offset += _ledCounts[i] * 3;
        }

        lock (_lock)
        {
            if (!_awake)
            {
                Send(CommanderCoreProtocol.CmdWake);
                _awake = true;
                _controlled = true;
            }
            // Data reads share the endpoint handle, so reopen the colour endpoint for every frame.
            Send(CommanderCoreProtocol.CmdReset);
            Send(CommanderCoreProtocol.CmdSetMode, CommanderCoreProtocol.ModeColor);
            foreach (var packet in CommanderCoreProtocol.ColorPackets(rgb, _io.OutputLength - 3))
                Send(packet[..2], packet[2..]);
        }
    }

    public void SetLedCount(string channelId, int count) { }   // reported by the device

    public void Close()
    {
        if (_closed || !_controlled || _channels.Count == 0) return;
        _closed = true;
        var park = _channels.ToDictionary(c => c.Index, c => c.IsPump ? ExitPumpDuty : ExitFanDuty);
        try { Session(() => WriteFixed(park)); } catch { }
        // Leave software mode so the device's stored lighting comes back.
        lock (_lock)
        {
            if (_awake) { try { Send(CommanderCoreProtocol.CmdSleep); } catch { } }
            _awake = false;
        }
    }

    public void Dispose()
    {
        try { Close(); } catch { }
        _io.Dispose();
    }

    // ---------------------------------------------------------------- transport

    private void WriteFixed(IReadOnlyDictionary<int, int> duties)
    {
        var modes = ReadEndpoint(CommanderCoreProtocol.ModeHwSpeedMode, CommanderCoreProtocol.TypeHwSpeedMode);
        WriteEndpoint(CommanderCoreProtocol.ModeHwSpeedMode, CommanderCoreProtocol.TypeHwSpeedMode,
            CommanderCoreProtocol.WithFixedMode(modes, duties.Keys));
        var fixedPct = ReadEndpoint(CommanderCoreProtocol.ModeHwFixedPercent, CommanderCoreProtocol.TypeHwFixedPercent);
        WriteEndpoint(CommanderCoreProtocol.ModeHwFixedPercent, CommanderCoreProtocol.TypeHwFixedPercent,
            CommanderCoreProtocol.WithDuties(fixedPct, duties));
    }

    /// <summary>
    /// Wake the device, run the transaction, and put it back to sleep (hardware mode).
    /// While held awake for lighting, just run the transaction.
    /// </summary>
    private void Session(Action body)
    {
        lock (_lock)
        {
            if (_awake) { body(); return; }
            Send(CommanderCoreProtocol.CmdWake);
            try { body(); }
            finally { try { Send(CommanderCoreProtocol.CmdSleep); } catch { } }
        }
    }

    private byte[] ReadEndpoint(byte[] mode, byte[] dataType)
    {
        Send(CommanderCoreProtocol.CmdReset);
        Send(CommanderCoreProtocol.CmdSetMode, mode);
        return CommanderCoreProtocol.ParseRead(Send(CommanderCoreProtocol.CmdRead), dataType);
    }

    private void WriteEndpoint(byte[] mode, byte[] dataType, byte[] data)
    {
        ReadEndpoint(mode, dataType);
        Send(CommanderCoreProtocol.CmdWrite, CommanderCoreProtocol.WritePayload(dataType, data));
    }

    private byte[] Send(byte[] command, byte[]? data = null)
    {
        _io.DrainInput();
        _io.Write(CommanderCoreProtocol.Packet(command, data));
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var reply = _io.Read();
            if (reply.Length > 1 && reply[1] == command[0]) return reply;
        }
        throw new IOException($"{Name}: no matching reply to command 0x{command[0]:X2}");
    }
}
