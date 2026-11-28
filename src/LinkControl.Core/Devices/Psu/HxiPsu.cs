using LinkControl.Core.Hid;

namespace LinkControl.Core.Devices.Psu;

public sealed record PsuRail(string Name, double Volts, double Amps, double Watts);

public sealed record PsuStatus(
    double InputVolts,
    double VrmTempC,
    double CaseTempC,
    double FanRpm,
    bool FanSoftwareMode,
    bool MultiRailOcp,
    IReadOnlyList<PsuRail> Rails,
    double OutputWatts,
    double? InputWatts,
    double? EfficiencyPercent,
    TimeSpan Uptime,
    TimeSpan TotalUptime);

public interface IPsu : IDisposable
{
    string Name { get; }
    void Initialize();
    PsuStatus ReadStatus();
    void SetFanHardwareMode();
    void SetFanDuty(int percent);
}

/// <summary>Corsair HXi / RMi power supplies (PMBus tunnelled over 64-byte HID reports).</summary>
public sealed class HxiPsu : IPsu
{
    public const int MinFanDuty = 30;

    private const byte Address = 0x02;
    private const byte WriteBit = 0x00;
    private const byte ReadBit = 0x01;

    private const byte Page = 0x00;
    private const byte FanCommand1 = 0x3B;
    private const byte ReadVin = 0x88;
    private const byte ReadVout = 0x8B;
    private const byte ReadIout = 0x8C;
    private const byte ReadTemp1 = 0x8D;
    private const byte ReadTemp2 = 0x8E;
    private const byte ReadFanSpeed1 = 0x90;
    private const byte ReadPout = 0x96;
    private const byte TotalUptime = 0xD1;
    private const byte CurrentUptime = 0xD2;
    private const byte OcpMode = 0xD8;
    private const byte TotalOutputPower = 0xEE;
    private const byte FanControlMode = 0xF0;

    private static readonly string[] RailNames = ["+12V", "+5V", "+3.3V"];

    private readonly IHidTransport _hid;
    private readonly PsuModel _model;
    private readonly Lock _lock = new();

    public HxiPsu(IHidTransport hid, PsuModel model)
    {
        _hid = hid;
        _model = model;
    }

    public string Name => $"Corsair {_model.Name}";

    public void Initialize()
    {
        lock (_lock)
        {
            _hid.DrainInput();
            // Raw init; without it the PSU only answers <addr> FE 00 00.
            _hid.Write([0xFE, 0x03]);
            _hid.Read();
        }
    }

    public PsuStatus ReadStatus()
    {
        lock (_lock)
        {
            _hid.DrainInput();
            Exec(WriteBit, Page, 0x00);
            double vin = ReadFloat(ReadVin);
            var up = ReadUInt32(CurrentUptime);
            var total = ReadUInt32(TotalUptime);
            double t1 = ReadFloat(ReadTemp1);
            double t2 = ReadFloat(ReadTemp2);
            bool softwareFan = Exec(ReadBit, FanControlMode)[0] == 0x01;
            double rpm = ReadFloat(ReadFanSpeed1);
            bool multiRail = Exec(ReadBit, OcpMode)[0] == 0x02;

            var rails = new List<PsuRail>(3);
            for (byte rail = 0; rail < 3; rail++)
            {
                Exec(WriteBit, Page, rail);
                double v = ReadFloat(ReadVout);
                double a = ReadFloat(ReadIout);
                double w = ReadFloat(ReadPout);
                rails.Add(new PsuRail(RailNames[rail], v, a, w));
            }
            double pout = ReadFloat(TotalOutputPower);
            Exec(WriteBit, Page, 0x00);

            double? pin = null, eff = null;
            if (_model.Fit115 is { } f115 && _model.Fit230 is { } f230 && vin > 50)
            {
                double p115 = f115.InputPower(pout);
                double p230 = f230.InputPower(pout);
                pin = Math.Round(p115 + (p230 - p115) * (vin - 115) / 115);
                if (pin > 0) eff = Math.Round(pout / pin.Value * 100);
            }

            return new PsuStatus(vin, t1, t2, rpm, softwareFan, multiRail, rails, pout, pin, eff,
                TimeSpan.FromSeconds(up), TimeSpan.FromSeconds(total));
        }
    }

    public void SetFanHardwareMode()
    {
        lock (_lock) Exec(WriteBit, FanControlMode, 0x00);
    }

    public void SetFanDuty(int percent)
    {
        percent = Math.Clamp(percent, MinFanDuty, 100);
        lock (_lock)
        {
            Exec(WriteBit, FanControlMode, 0x01);
            Exec(WriteBit, FanCommand1, (byte)percent);
        }
    }

    private double ReadFloat(byte cmd) => Linear11.Decode(Exec(ReadBit, cmd));

    private uint ReadUInt32(byte cmd)
    {
        var p = Exec(ReadBit, cmd);
        return (uint)(p[0] | p[1] << 8 | p[2] << 16 | p[3] << 24);
    }

    private byte[] Exec(byte rw, byte cmd, params byte[] data)
    {
        var msg = new byte[2 + data.Length];
        msg[0] = (byte)(Address | rw);
        msg[1] = cmd;
        data.CopyTo(msg, 2);
        _hid.Write(msg);
        var resp = _hid.Read();
        if (resp.Length < 6 || resp[0] != msg[0] || resp[1] != msg[1])
            throw new IOException($"PSU: invalid response to 0x{cmd:X2} (is another program, e.g. iCUE, using the PSU?)");
        return resp[2..];
    }

    public void Dispose() => _hid.Dispose();
}
