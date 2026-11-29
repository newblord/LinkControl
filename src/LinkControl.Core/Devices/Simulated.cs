using LinkControl.Core.Devices.Link;
using LinkControl.Core.Devices.Psu;

namespace LinkControl.Core.Devices;

/// <summary>Fake LINK hub for demo mode / UI development without hardware.</summary>
public sealed class SimulatedLinkHub : ILinkHub
{
    private readonly Dictionary<byte, byte> _duty = [];
    private readonly Random _rng = new(42);
    private double _coolant = 30;

    public SimulatedLinkHub()
    {
        var aio = LinkCatalog.Find(7, 2)!;
        var qx = LinkCatalog.Find(1, 0)!;
        var rx = LinkCatalog.Find(15, 0)!;
        var list = new List<LinkChannelDevice> { new(1, "SIM-AIO-0001", aio) };
        for (byte i = 0; i < 3; i++) list.Add(new((byte)(2 + i), $"SIM-QX-000{i}", qx));
        for (byte i = 0; i < 3; i++) list.Add(new((byte)(5 + i), $"SIM-RX-000{i}", rx));
        list.Add(new(8, "SIM-ADAPTER-01", LinkCatalog.Find(5, 0)!));
        Devices = list;
        foreach (var d in list) _duty[d.Channel] = 50;
    }

    public string Name => "iCUE LINK System Hub (demo)";
    public string Firmware => "2.4.438";
    public IReadOnlyList<LinkChannelDevice> Devices { get; private set; }
    public byte[] LastColors { get; private set; } = [];

    public void Open() { }
    public void Close() { }

    public void ConfigureAdapter(byte channel, AdapterAccessory accessory)
    {
        var list = Devices.ToList();
        int i = list.FindIndex(d => d.Channel == channel && d.Model.Kind == LinkKind.Adapter);
        if (i < 0) return;
        list[i] = list[i] with { LedOverride = accessory.Leds };
        Devices = list;
    }

    public IReadOnlyList<ChannelReading> ReadSensors()
    {
        double fanAvg = Devices.Where(d => d.Model.Kind == LinkKind.Fan).Average(d => _duty[d.Channel]);
        double target = 42 - fanAvg * 0.12 + Math.Sin(Environment.TickCount64 / 20000.0) * 3;
        _coolant += (target - _coolant) * 0.1;
        return Devices.Select(d =>
        {
            int max = d.Model.IsPump ? 2800 : d.Model.Type == 1 ? 2400 : 2100;
            int rpm = (int)(max * _duty[d.Channel] / 100.0 + _rng.Next(-15, 15));
            double? temp = d.Model.HasTemp ? Math.Round(_coolant + (d.Model.IsPump ? 0 : -3) + _rng.NextDouble() * 0.2, 1) : null;
            return new ChannelReading(d.Channel, rpm, temp);
        }).ToList();
    }

    public void SetDuties(IReadOnlyDictionary<byte, byte> duties)
    {
        foreach (var (ch, v) in duties) _duty[ch] = v;
    }

    public void WriteColors(byte[] rgb) => LastColors = rgb;
    public void Dispose() { }
}

public sealed class SimulatedPsu : IPsu
{
    private bool _software;
    private int _duty = 40;
    public string Name => "Corsair HX1000i (2022) (demo)";
    public void Initialize() { }

    public PsuStatus ReadStatus()
    {
        double t = Environment.TickCount64 / 1000.0;
        double load = 280 + Math.Sin(t / 7) * 90;
        var rails = new List<PsuRail>
        {
            new("+12V", 12.05, load * 0.93 / 12.05, load * 0.93),
            new("+5V", 5.02, load * 0.05 / 5.02, load * 0.05),
            new("+3.3V", 3.34, load * 0.02 / 3.34, load * 0.02),
        };
        var fit = PsuCatalog.Find(0x1C1E)!;
        double pin = Math.Round(fit.Fit115!.InputPower(load));
        return new PsuStatus(119.6, 38 + load / 60, 33 + load / 80, _software ? _duty * 18 : 0, _software, true,
            rails, load, pin, Math.Round(load / pin * 100), TimeSpan.FromSeconds(t), TimeSpan.FromHours(4211));
    }

    public void SetFanHardwareMode() => _software = false;
    public void SetFanDuty(int percent) { _software = true; _duty = Math.Clamp(percent, HxiPsu.MinFanDuty, 100); }
    public void Dispose() { }
}
