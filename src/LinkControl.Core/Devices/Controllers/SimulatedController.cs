using LinkControl.Core.Devices.Link;
using LinkControl.Core.Lighting;

namespace LinkControl.Core.Devices.Controllers;

/// <summary>Demo-mode Commander PRO: three fans, one temperature probe and two ARGB ports.</summary>
public sealed class SimulatedController : ICoolingController
{
    private readonly Dictionary<string, int> _duty = [];
    private double _probe = 28;

    public SimulatedController()
    {
        Channels =
        [
            new($"{Serial}:fan1", 1, "Fan 1 (4-pin)", LinkKind.Fan, 0, 20),
            new($"{Serial}:fan2", 2, "Fan 2 (4-pin)", LinkKind.Fan, 0, 20),
            new($"{Serial}:fan3", 3, "Fan 3 (3-pin)", LinkKind.Fan, 0, 20),
            new($"{Serial}:led1", 1, "RGB port 1", LinkKind.LedStrip, 16, 0),
            new($"{Serial}:led2", 2, "RGB port 2", LinkKind.LedStrip, 10, 0),
        ];
        Probes = [new($"{Serial}:temp1", "Temp probe 1")];
        foreach (var c in Channels) _duty[c.Id] = 50;
    }

    public string Name => "Commander PRO (demo)";
    public string Firmware => "0.9.214";
    public string Serial => "SIM-CPRO-0001";
    public IReadOnlyList<ControllerChannel> Channels { get; private set; }
    public IReadOnlyList<ControllerProbe> Probes { get; }
    public bool SupportsLighting => true;

    public void Open() { }

    public ControllerStatus Read()
    {
        _probe += (31 + Math.Sin(Environment.TickCount64 / 15000.0) * 2 - _probe) * 0.1;
        var rpm = Channels.Where(c => c.HasSpeed).ToDictionary(c => c.Id, c => (int)(300 + _duty[c.Id] * 14 + Random.Shared.Next(-15, 15)));
        return new ControllerStatus(rpm, new Dictionary<string, double> { [Probes[0].Id] = Math.Round(_probe, 1) }, null);
    }

    public void SetDuties(IReadOnlyDictionary<string, int> duties)
    {
        foreach (var (id, d) in duties) _duty[id] = d;
    }

    public void WriteColors(IReadOnlyDictionary<string, Rgb[]> colors) { }
    public void SetLedCount(string channelId, int count) =>
        Channels = Channels.Select(c => c.Id == channelId && c.Kind == LinkKind.LedStrip ? c with { LedCount = count } : c).ToList();

    public void Close() { }
    public void Dispose() { }
}
