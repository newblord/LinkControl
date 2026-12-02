using LinkControl.Core.Hid;
using static LinkControl.Core.Devices.Link.LinkProtocol;

namespace LinkControl.Core.Devices.Link;

public interface ILinkHub : IDisposable
{
    string Name { get; }
    string Firmware { get; }
    IReadOnlyList<LinkChannelDevice> Devices { get; }
    /// <summary>Take control (software mode) and enumerate devices.</summary>
    void Open();
    /// <summary>Hand control back to the hub firmware (hardware mode).</summary>
    void Close();
    IReadOnlyList<ChannelReading> ReadSensors();
    void SetDuties(IReadOnlyDictionary<byte, byte> duties);
    /// <summary>Tell the hub what's plugged into an iCUE LINK Adapter; its channel then streams that many LEDs.</summary>
    void ConfigureAdapter(byte channel, AdapterAccessory accessory);
    /// <summary>RGB bytes for all LEDs of all devices, ascending channel order.</summary>
    void WriteColors(byte[] rgb);
}

/// <summary>The hub wouldn't switch to software control: another program has it, or it's in a fault state.</summary>
public sealed class HubRefusedException(byte status) : IOException(
    $"The LINK hub refused software control (status {status:X2}). Another program such as iCUE may be controlling it, " +
    "or the hub is in a fault state; LinkControl leaves it alone.")
{
    public byte Status { get; } = status;
}

/// <summary>The hub is already under software control, and not from an earlier LinkControl session.</summary>
public sealed class HubControlledElsewhereException() : IOException(
    "The LINK hub is already being controlled by another program; LinkControl leaves it alone.");

/// <summary>Driver for the Corsair iCUE LINK System Hub (USB 1B1C:0C3F).</summary>
public sealed class LinkHub : ILinkHub
{
    private readonly IHidTransport _hid;
    private readonly Action<string> _log;
    private readonly Lock _lock = new();
    private List<LinkChannelDevice> _devices = [];
    private bool _open;

    public LinkHub(IHidTransport hid, Action<string>? log = null)
    {
        _hid = hid;
        _log = log ?? (_ => { });
    }

    public string Name => "iCUE LINK System Hub";
    /// <summary>
    /// Take control even if the hub is already in software mode: set when that mode was left by an earlier LinkControl
    /// session, or when the user chose "Take control anyway".
    /// </summary>
    public bool TakeOver { get; set; }
    public string Firmware { get; private set; } = "?";
    public IReadOnlyList<LinkChannelDevice> Devices => _devices;

    public void Open()
    {
        lock (_lock)
        {
            var fw = ParseFirmware(Transfer(CmdFirmware));
            Firmware = $"{fw.Major}.{fw.Minor}.{fw.Build}";
            _log($"LINK hub firmware {Firmware}");

            // Operating mode 2 means some program already has the hub in software control. Don't fight over it.
            var current = Transfer(CmdGetOperatingMode);
            if (current[3] == 0 && current[4] == ModeHostControlled && !TakeOver) throw new HubControlledElsewhereException();

            // The hub answers a mode change with a status byte; anything but 0 means it refused (status 7 is the
            // hardware error iCUE reports too). Send nothing more to a hub in that state.
            var mode = Transfer(CmdSoftwareMode);
            if (mode[3] != 0) throw new HubRefusedException(mode[3]);
            _open = true;
            Thread.Sleep(500);

            var raw = ReadEndpoint(EpDevices, DtDevices);
            _devices = ParseDevices(raw, _log);
            // An empty list usually means the hub answered with something other than its device list (seen after
            // iCUE was force-closed mid-session); keep the reply for problem reports.
            if (_devices.Count == 0)
                _log($"LINK hub listed no devices ({DataTypeOf(raw)}); reply {Convert.ToHexString(raw, 0, Math.Min(raw.Length, 48))}");
            foreach (var d in _devices)
                _log($"  ch{d.Channel,2}: {d.Name} [{d.Serial}] leds={d.LedCount}");

            // Open the colour endpoint once; it stays open for streaming.
            Transfer([.. CmdCloseEndpoint, EpColor]);
            Transfer([.. CmdOpenColorEndpoint, EpColor]);
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            if (!_open) return;
            try { Transfer(CmdHardwareMode); }
            finally { _open = false; }
            _log("LINK hub returned to hardware mode");
        }
    }

    public IReadOnlyList<ChannelReading> ReadSensors()
    {
        lock (_lock)
        {
            var rpm = ParseSpeeds(ReadEndpoint(EpSpeeds, DtSpeeds));
            var temps = ParseTemps(ReadEndpoint(EpTemps, DtTemps));
            return _devices
                .Select(d => new ChannelReading(d.Channel,
                    rpm.TryGetValue(d.Channel, out var r) ? r : null,
                    temps.TryGetValue(d.Channel, out var t) ? t : null))
                .ToList();
        }
    }

    public void SetDuties(IReadOnlyDictionary<byte, byte> duties)
    {
        if (duties.Count == 0) return;
        var data = SpeedData(duties);
        lock (_lock)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                var resp = WriteEndpoint(EpSetSpeed, DtSetSpeed, data);
                if (resp[3] == 0x00) return;
                Thread.Sleep(100);
            }
            _log("Speed write not acknowledged after 20 attempts");
        }
    }

    public void WriteColors(byte[] rgb)
    {
        var payload = WritePayload(DtColor, rgb);
        lock (_lock)
        {
            var chunks = Chunk(payload);
            for (int i = 0; i < chunks.Count; i++)
                Transfer([.. (i == 0 ? CmdWriteColor : CmdWriteColorNext), .. chunks[i]]);
        }
    }

    public void ConfigureAdapter(byte channel, AdapterAccessory accessory)
    {
        lock (_lock)
        {
            int index = _devices.FindIndex(d => d.Channel == channel && d.Model.Kind == LinkKind.Adapter);
            if (index < 0) throw new ArgumentException($"No iCUE LINK Adapter on channel {channel}");

            // Read both tables, change only this channel, write them back.
            var codes = ParseCommandCodes(ReadEndpoint(EpCommandCodes, DtCommandCodes));
            SetCommandCode(codes, channel, accessory.Id == 0 ? null : (byte)accessory.Command);
            var leds = ParseLedCounts(ReadEndpoint(EpLedCounts, DtLedCounts));
            SetLedCount(leds, channel, accessory.Leds);
            WriteEndpoint(EpCommandCodes, DtCommandCodes, BuildCommandCodes(codes));
            WriteEndpoint(EpLedCounts, DtLedCounts, leds);
            Transfer(CmdResetLedPower);

            // Swap in a new list: the lighting thread may be iterating the current one.
            var updated = _devices.ToList();
            updated[index] = updated[index] with { LedOverride = accessory.Leds };
            _devices = updated;
            _log($"  ch{channel,2}: adapter set to {accessory.Name} ({accessory.Leds} LEDs)");

            // Reading data endpoints shares the handle; reopen the colour stream.
            Transfer([.. CmdCloseEndpoint, EpColor]);
            Transfer([.. CmdOpenColorEndpoint, EpColor]);
        }
    }

    private byte[] ReadEndpoint(byte endpoint, byte[] dataType)
    {
        Transfer([.. CmdCloseEndpoint, endpoint]);
        Transfer([.. CmdOpenEndpoint, endpoint]);
        var resp = Transfer([.. CmdRead, endpoint]);
        if (resp.Length >= 6 && resp[4] == dataType[0] && resp[5] == dataType[1])
        {
            var more = Transfer([.. CmdRead, endpoint]);
            if (more.Length > 4) resp = [.. resp, .. more[4..]];
        }
        Transfer([.. CmdCloseEndpoint, endpoint]);
        return resp;
    }

    private static string DataTypeOf(byte[] resp) => resp.Length >= 6 ? $"data type {resp[4]:X2} {resp[5]:X2}" : "a short reply";

    private byte[] WriteEndpoint(byte endpoint, byte[] dataType, byte[] data)
    {
        Transfer([.. CmdCloseEndpoint, endpoint]);
        Transfer([.. CmdOpenEndpoint, endpoint]);
        var resp = Transfer([.. CmdWrite, .. WritePayload(dataType, data)]);
        Transfer([.. CmdCloseEndpoint, endpoint]);
        return resp;
    }

    private byte[] Transfer(byte[] commandAndData)
    {
        _hid.Write(Frame(commandAndData));
        var resp = _hid.Read();
        return resp.Length >= 8 ? resp : [.. resp, .. new byte[8 - resp.Length]];
    }

    public void Dispose()
    {
        try { Close(); } catch (Exception ex) { _log($"Hub close failed: {ex.Message}"); }
        _hid.Dispose();
    }
}
