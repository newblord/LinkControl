namespace LinkControl.Core.Devices.Link;

public sealed record LinkChannelDevice(byte Channel, string Serial, LinkModel Model)
{
    public string Name => Model.Name;
    public int LedCount => Model.LedCount;
}

public sealed record ChannelReading(byte Channel, int? Rpm, double? TempC);

/// <summary>Pure packet building/parsing for the iCUE LINK System Hub. No I/O, unit-testable.</summary>
public static class LinkProtocol
{
    public const int MessageLength = 512;          // output report minus report-ID byte
    public const int MaxColorChunk = 508;

    // Commands (placed after the [header, 0x01] prefix).
    public static readonly byte[] CmdSoftwareMode = [0x01, 0x03, 0x00, 0x02];
    public static readonly byte[] CmdHardwareMode = [0x01, 0x03, 0x00, 0x01];
    public static readonly byte[] CmdFirmware = [0x02, 0x13];
    public static readonly byte[] CmdOpenEndpoint = [0x0D, 0x01];
    public static readonly byte[] CmdOpenColorEndpoint = [0x0D, 0x00];
    public static readonly byte[] CmdCloseEndpoint = [0x05, 0x01, 0x01];
    public static readonly byte[] CmdRead = [0x08, 0x01];
    public static readonly byte[] CmdWrite = [0x06, 0x01];
    public static readonly byte[] CmdWriteColor = [0x06, 0x00];
    public static readonly byte[] CmdWriteColorNext = [0x07, 0x00];

    // Endpoints and data types.
    public const byte EpDevices = 0x36;
    public const byte EpSpeeds = 0x17;
    public const byte EpTemps = 0x21;
    public const byte EpSetSpeed = 0x18;
    public const byte EpColor = 0x22;
    public static readonly byte[] DtDevices = [0x21, 0x00];
    public static readonly byte[] DtSpeeds = [0x25, 0x00];
    public static readonly byte[] DtTemps = [0x10, 0x00];
    public static readonly byte[] DtSetSpeed = [0x07, 0x00];
    public static readonly byte[] DtColor = [0x12, 0x00];

    /// <summary>Build a message: [header, 0x01, command..., data...] zero-padded to 512 bytes.</summary>
    public static byte[] Frame(ReadOnlySpan<byte> command, ReadOnlySpan<byte> data = default, byte header = 0x00)
    {
        if (2 + command.Length + data.Length > MessageLength) throw new ArgumentException("Frame too large");
        var msg = new byte[MessageLength];
        msg[0] = header;
        msg[1] = 0x01;
        command.CopyTo(msg.AsSpan(2));
        data.CopyTo(msg.AsSpan(2 + command.Length));
        return msg;
    }

    /// <summary>[LE16(len(data)+2)] [00 00] [datatype] [data]</summary>
    public static byte[] WritePayload(ReadOnlySpan<byte> dataType, ReadOnlySpan<byte> data)
    {
        var buf = new byte[4 + dataType.Length + data.Length];
        int len = data.Length + 2;
        buf[0] = (byte)len;
        buf[1] = (byte)(len >> 8);
        dataType.CopyTo(buf.AsSpan(4));
        data.CopyTo(buf.AsSpan(4 + dataType.Length));
        return buf;
    }

    public static List<byte[]> Chunk(byte[] data, int max = MaxColorChunk)
    {
        var chunks = new List<byte[]>();
        for (int i = 0; i < data.Length; i += max)
            chunks.Add(data[i..Math.Min(i + max, data.Length)]);
        return chunks;
    }

    public static (int Major, int Minor, int Build) ParseFirmware(byte[] resp) =>
        (resp[4], resp[5], resp[6] | resp[7] << 8);

    /// <summary>Parse the device list (endpoint 0x36). Channel IDs start at 1.</summary>
    public static List<LinkChannelDevice> ParseDevices(byte[] resp, Action<string>? log = null)
    {
        var list = new List<LinkChannelDevice>();
        int channels = resp[6];
        int pos = 7;
        for (int ch = 1; ch <= channels; ch++)
        {
            if (pos + 8 > resp.Length) break;
            int idLen = resp[pos + 7];
            if (idLen == 0) { pos += 8; continue; }
            byte type = resp[pos + 2];
            byte model = resp[pos + 3];
            if (pos + 8 + idLen > resp.Length) break;
            string serial = System.Text.Encoding.ASCII.GetString(resp, pos + 8, idLen).TrimEnd('\0');
            var meta = LinkCatalog.Find(type, model);
            if (meta is null)
                log?.Invoke($"Channel {ch}: unknown LINK device type {type} model {model} ({serial}), skipped");
            else
                list.Add(new LinkChannelDevice((byte)ch, serial, meta));
            pos += 8 + idLen;
        }
        return list;
    }

    /// <summary>Records start at resp[7], 3 bytes each: [status][LE16 value]. Record index == channel ID.</summary>
    public static Dictionary<byte, int> ParseSpeeds(byte[] resp)
    {
        var result = new Dictionary<byte, int>();
        if (resp.Length < 8 || resp[7] != 0x01) return result;
        int count = resp[6];
        for (int i = 1; i < count; i++)
        {
            int o = 7 + i * 3;
            if (o + 2 >= resp.Length) break;
            if (resp[o] != 0x00) continue;
            int rpm = (short)(resp[o + 1] | resp[o + 2] << 8);
            if (rpm > 1) result[(byte)i] = rpm;
        }
        return result;
    }

    public static Dictionary<byte, double> ParseTemps(byte[] resp)
    {
        var result = new Dictionary<byte, double>();
        if (resp.Length < 8 || resp[3] != 0x00 || resp[7] > 0x01) return result;
        int count = resp[6];
        for (int i = 1; i < count; i++)
        {
            int o = 7 + i * 3;
            if (o + 2 >= resp.Length) break;
            if (resp[o] != 0x00) continue;
            double t = (short)(resp[o + 1] | resp[o + 2] << 8) / 10.0;
            if (t > 1.0) result[(byte)i] = t;
        }
        return result;
    }

    /// <summary>[count] then per channel ascending: [channel][mode=0][duty%][0x00].</summary>
    public static byte[] SpeedData(IReadOnlyDictionary<byte, byte> duties)
    {
        var ordered = duties.OrderBy(kv => kv.Key).ToList();
        var buf = new byte[1 + ordered.Count * 4];
        buf[0] = (byte)ordered.Count;
        for (int i = 0; i < ordered.Count; i++)
        {
            buf[1 + i * 4] = ordered[i].Key;
            buf[2 + i * 4] = 0x00;
            buf[3 + i * 4] = ordered[i].Value;
        }
        return buf;
    }

    /// <summary>Enforce safe minimums: fans >= 20%, AIO pumps >= 50%, other pumps >= 30%.</summary>
    public static byte ClampDuty(LinkModel model, int duty)
    {
        int min = model.Kind switch
        {
            LinkKind.AioPump when model.IsTitan => 31,
            LinkKind.AioPump => 50,
            LinkKind.Pump => 30,
            _ => 20,
        };
        return (byte)Math.Clamp(duty, min, 100);
    }

    /// <summary>Port power protection: dim all LEDs when the chain is long.</summary>
    public static double PortBrightnessLimit(int totalLeds) => totalLeds switch
    {
        > 442 => 0.1,
        > 340 => 0.33,
        > 238 => 0.66,
        _ => 1.0,
    };
}
