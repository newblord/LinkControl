using LinkControl.Core.Devices.Link;
using LinkControl.Core.Hid;
using LinkControl.Core.Lighting;

namespace LinkControl.Core.Devices.Controllers;

/// <summary>
/// iCUE COMMANDER DUO over its own USB connection (1B1C:0C56), as documented by OpenLinkHub (cduo.go): the iCUE LINK
/// hub's command set with 64-byte reports. Two fan ports, temperature probes and two ARGB ports.
/// Commands are <c>0x08, command, args</c>; data endpoints are read and written through handle 1
/// (close 05 01 01 EP, open 0D 01 EP, read 08 01 EP / write 06 01 payload), colours through 0D 00 0x22.
/// </summary>
public static class CommanderDuoProtocol
{
    public static readonly byte[] CmdSoftwareMode = [0x01, 0x03, 0x00, 0x02];
    public static readonly byte[] CmdHardwareMode = [0x01, 0x03, 0x00, 0x01];
    public static readonly byte[] CmdFirmware = [0x02, 0x13];
    public static readonly byte[] CmdOpen = [0x0D, 0x01];
    public static readonly byte[] CmdOpenColor = [0x0D, 0x00];
    public static readonly byte[] CmdClose = [0x05, 0x01, 0x01];
    public static readonly byte[] CmdRead = [0x08, 0x01];
    public static readonly byte[] CmdWrite = [0x06, 0x01];

    public const byte EpFans = 0x1A, EpSpeeds = 0x17, EpTemps = 0x21, EpSetSpeed = 0x18, EpLeds = 0x20, EpColor = 0x22;
    public static readonly byte[] DtSetSpeed = [0x07, 0x00];
    public const byte FanPresent = 0x03;
    public const int Ports = 2;
    public const int MaxLedsPerPort = 50;

    public static byte[] Packet(ReadOnlySpan<byte> command, ReadOnlySpan<byte> data = default) => [0x08, .. command, .. data];

    public static string ParseFirmware(byte[] r) => r.Length >= 7 ? $"{r[3]}.{r[4]}.{r[5] | r[6] << 8}" : "?";

    /// <summary>Fan-status read: count at [5], one status per port from [6] (0x03 = fan connected).</summary>
    public static bool[] ParseFans(byte[] r) =>
        Enumerable.Range(0, r.Length > 5 ? r[5] : 0).Select(i => 6 + i < r.Length && r[6 + i] == FanPresent).ToArray();

    /// <summary>Speed read: LE16 rpm per port from [6].</summary>
    public static int[] ParseSpeeds(byte[] r) =>
        Enumerable.Range(0, Ports).Select(i => 7 + i * 2 < r.Length ? r[6 + i * 2] | r[7 + i * 2] << 8 : 0).ToArray();

    /// <summary>Temperature read: count at [5], 3-byte entries from [6] (status 0 = present, then int16 LE tenths).</summary>
    public static double?[] ParseTemps(byte[] r)
    {
        int n = r.Length > 5 ? r[5] : 0;
        var t = new double?[n];
        for (int i = 0; i < n; i++)
        {
            int o = 6 + i * 3;
            if (o + 2 >= r.Length) break;
            t[i] = r[o] == 0x00 ? (short)(r[o + 1] | r[o + 2] << 8) / 10.0 : null;
        }
        return t;
    }

    /// <summary>LED read: per port 4 bytes from [6]: LE16 status (2 = connected), LE16 LED count (capped at 50).</summary>
    public static int[] ParseLeds(byte[] r) =>
        Enumerable.Range(0, Ports).Select(i =>
        {
            int o = 6 + i * 4;
            if (o + 3 >= r.Length || (r[o] | r[o + 1] << 8) != 2) return 0;
            return Math.Min(MaxLedsPerPort, r[o + 2] | r[o + 3] << 8);
        }).ToArray();
}

public sealed class CommanderDuo : ICoolingController
{
    private readonly IHidTransport _io;
    private readonly ControllerModel _model;
    private readonly Lock _lock = new();
    private List<ControllerChannel> _channels = [];
    private List<(ControllerProbe Probe, int Index)> _probes = [];
    private int[] _leds = new int[CommanderDuoProtocol.Ports];
    private bool _open;

    public CommanderDuo(IHidTransport io, ControllerModel model, string serial)
    {
        _io = io;
        _model = model;
        Serial = serial;
    }

    public string Name => _model.Name;
    public string Firmware { get; private set; } = "?";
    public string Serial { get; }
    public IReadOnlyList<ControllerChannel> Channels => _channels;
    public IReadOnlyList<ControllerProbe> Probes => _probes.Select(p => p.Probe).ToList();
    public bool SupportsLighting => _leds.Any(n => n > 0);

    public void Open()
    {
        lock (_lock)
        {
            Firmware = CommanderDuoProtocol.ParseFirmware(Send(CommanderDuoProtocol.CmdFirmware));
            Send(CommanderDuoProtocol.CmdSoftwareMode);
            _open = true;
            Thread.Sleep(200);

            var fans = CommanderDuoProtocol.ParseFans(Read(CommanderDuoProtocol.EpFans));
            _leds = CommanderDuoProtocol.ParseLeds(Read(CommanderDuoProtocol.EpLeds));
            var channels = new List<ControllerChannel>();
            for (int i = 0; i < CommanderDuoProtocol.Ports; i++)
            {
                if (i < fans.Length && fans[i])
                    channels.Add(new($"{Serial}:fan{i + 1}", i, $"Fan {i + 1}", LinkKind.Fan, 0, MinDuty: 20));
                if (_leds[i] > 0)
                    channels.Add(new($"{Serial}:led{i + 1}", i, $"RGB port {i + 1}", LinkKind.LedStrip, _leds[i], 0));
            }
            _channels = channels;

            var temps = CommanderDuoProtocol.ParseTemps(Read(CommanderDuoProtocol.EpTemps));
            _probes = temps.Select((t, i) => (t, i)).Where(x => x.t is not null)
                .Select(x => (new ControllerProbe($"{Serial}:temp{x.i + 1}", $"Temp probe {x.i + 1}"), x.i)).ToList();

            // Open the colour endpoint once; it stays open for streaming.
            Send([.. CommanderDuoProtocol.CmdClose, CommanderDuoProtocol.EpColor]);
            Send([.. CommanderDuoProtocol.CmdOpenColor, CommanderDuoProtocol.EpColor]);
        }
    }

    public ControllerStatus Read()
    {
        int[] speeds;
        double?[] temps;
        lock (_lock)
        {
            speeds = CommanderDuoProtocol.ParseSpeeds(Read(CommanderDuoProtocol.EpSpeeds));
            temps = CommanderDuoProtocol.ParseTemps(Read(CommanderDuoProtocol.EpTemps));
            ReopenColor();
        }
        var rpm = _channels.Where(c => c.HasSpeed).ToDictionary(c => c.Id, c => speeds[c.Index]);
        var t = new Dictionary<string, double>();
        foreach (var (probe, i) in _probes)
            if (i < temps.Length && temps[i] is { } v) t[probe.Id] = v;
        return new ControllerStatus(rpm, t, null);
    }

    public void SetDuties(IReadOnlyDictionary<string, int> duties)
    {
        var data = new Dictionary<byte, byte>();
        foreach (var ch in _channels.Where(c => c.HasSpeed))
            if (duties.TryGetValue(ch.Id, out var d)) data[(byte)ch.Index] = (byte)Math.Clamp(d, ch.MinDuty, 100);
        if (data.Count == 0) return;
        var payload = LinkProtocol.SpeedData(data);
        lock (_lock)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                var resp = Write(CommanderDuoProtocol.EpSetSpeed, CommanderDuoProtocol.DtSetSpeed, payload);
                if (resp.Length > 2 && resp[2] == 0x00) break;
                Thread.Sleep(100);
            }
            ReopenColor();
        }
    }

    public void WriteColors(IReadOnlyDictionary<string, Rgb[]> colors)
    {
        if (!SupportsLighting) return;
        var rgb = new byte[_leds.Sum() * 3];
        int offset = 0;
        for (int port = 0; port < CommanderDuoProtocol.Ports; port++)
        {
            var ch = _channels.FirstOrDefault(c => c.Kind == LinkKind.LedStrip && c.Index == port);
            if (ch is not null && colors.TryGetValue(ch.Id, out var leds))
                for (int j = 0; j < Math.Min(leds.Length, _leds[port]); j++)
                    (rgb[offset + j * 3], rgb[offset + j * 3 + 1], rgb[offset + j * 3 + 2]) = (leds[j].R, leds[j].G, leds[j].B);
            offset += _leds[port] * 3;
        }
        lock (_lock)
            foreach (var packet in CommanderCoreProtocol.ColorPackets(rgb, _io.OutputLength - 3))
                Send(packet[..2], packet[2..]);
    }

    public void SetLedCount(string channelId, int count) { }   // reported by the device

    public void Close()
    {
        lock (_lock)
        {
            if (!_open) return;
            _open = false;
            try { Send(CommanderDuoProtocol.CmdHardwareMode); } catch { }
        }
    }

    public void Dispose()
    {
        try { Close(); } catch { }
        _io.Dispose();
    }

    // ---------------------------------------------------------------- transport

    private void ReopenColor()
    {
        if (!SupportsLighting) return;
        Send([.. CommanderDuoProtocol.CmdClose, CommanderDuoProtocol.EpColor]);
        Send([.. CommanderDuoProtocol.CmdOpenColor, CommanderDuoProtocol.EpColor]);
    }

    private byte[] Read(byte endpoint)
    {
        Send([.. CommanderDuoProtocol.CmdClose, endpoint]);
        Send([.. CommanderDuoProtocol.CmdOpen, endpoint]);
        var resp = Send([.. CommanderDuoProtocol.CmdRead, endpoint]);
        Send([.. CommanderDuoProtocol.CmdClose, endpoint]);
        return resp;
    }

    private byte[] Write(byte endpoint, byte[] dataType, byte[] data)
    {
        Send([.. CommanderDuoProtocol.CmdClose, endpoint]);
        Send([.. CommanderDuoProtocol.CmdOpen, endpoint]);
        var resp = Send(CommanderDuoProtocol.CmdWrite, LinkProtocol.WritePayload(dataType, data));
        Send([.. CommanderDuoProtocol.CmdClose, endpoint]);
        return resp;
    }

    private byte[] Send(byte[] command, byte[]? data = null)
    {
        _io.Write(CommanderDuoProtocol.Packet(command, data));
        var resp = _io.Read();
        if (resp.Length == 0) throw new IOException($"{Name}: no reply to command 0x{command[0]:X2}");
        return resp;
    }
}
