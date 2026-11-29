using LibreHardwareMonitor.Hardware;

namespace LinkControl.Core.Sensors;

public sealed record SensorValue(string Id, string Name, string Hardware, double Value);

/// <summary>One reading with its unit kind, for the System screen's full sensor list.</summary>
public sealed record SensorReading(string Id, string Name, string Kind, double Value, double? Min, double? Max);

public sealed record HardwareInfo(string Name, string Type, IReadOnlyList<SensorReading> Sensors);

/// <summary>Headline CPU numbers (null when the sensor isn't available).</summary>
public sealed record CpuDetails(string Name, double? Temp, double? Load, double? PackagePower, double? AvgClock, double? MaxClock, double? CoreVoltage);

/// <summary>Headline GPU numbers (null when the sensor isn't available).</summary>
public sealed record GpuDetails(string Name, double? Temp, double? HotSpot, double? MemoryTemp, double? Load, double? Power,
    double? CoreClock, double? MemoryClock, double? FanRpm, double? FanPercent, double? VramUsedMb, double? VramTotalMb);

public sealed record MemoryDetails(double? UsedGb, double? AvailableGb, double? LoadPercent);

public interface ISystemSensors : IDisposable
{
    void Update();
    IReadOnlyList<SensorValue> Temperatures { get; }
    double? CpuTemp { get; }
    double? GpuTemp { get; }
    double? CpuLoad { get; }
    double? GpuLoad { get; }
    CpuDetails? Cpu { get; }
    GpuDetails? Gpu { get; }
    MemoryDetails? Memory { get; }
    IReadOnlyList<HardwareInfo> Hardware { get; }
}

/// <summary>
/// CPU/GPU/motherboard/memory/storage sensors via LibreHardwareMonitor.
/// Needs admin, and PawnIO for AMD CPU temperature/power and motherboard Super I/O.
/// </summary>
public sealed class LhmSensors : ISystemSensors
{
    private readonly Computer _computer;

    public LhmSensors()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMotherboardEnabled = true,
            IsMemoryEnabled = true,
            IsStorageEnabled = true,
        };
        _computer.Open();
    }

    public IReadOnlyList<SensorValue> Temperatures { get; private set; } = [];
    public double? CpuTemp => Cpu?.Temp;
    public double? GpuTemp => Gpu?.Temp;
    public double? CpuLoad => Cpu?.Load;
    public double? GpuLoad => Gpu?.Load;
    public CpuDetails? Cpu { get; private set; }
    public GpuDetails? Gpu { get; private set; }
    public MemoryDetails? Memory { get; private set; }
    public IReadOnlyList<HardwareInfo> Hardware { get; private set; } = [];

    public void Update()
    {
        var temps = new List<SensorValue>();
        var hardware = new List<HardwareInfo>();
        CpuDetails? cpu = null;
        GpuDetails? gpu = null;
        MemoryDetails? mem = null;

        foreach (var hw in _computer.Hardware)
        {
            // DIMM sensors are read over the memory SMBus, which RGB memory writes share.
            if (hw.HardwareType == HardwareType.Memory) lock (Devices.Memory.SmBusGate.InProcess) hw.Update();
            else hw.Update();
            foreach (var sub in hw.SubHardware) sub.Update();
            var all = hw.Sensors.Concat(hw.SubHardware.SelectMany(s => s.Sensors)).ToList();

            foreach (var s in all)
                if (s.SensorType == SensorType.Temperature && Valid(s.Value) && s.Value > 0 && s.Value < 150)
                    temps.Add(new SensorValue(s.Identifier.ToString(), s.Name, s.Hardware.Name, s.Value!.Value));

            var readings = all
                .Where(s => Valid(s.Value) && !(s.SensorType == SensorType.Temperature && s.Value <= 0))
                .Select(s => new SensorReading(s.Identifier.ToString(), Label(hw, s), s.SensorType.ToString(), s.Value!.Value,
                    Valid(s.Min) ? s.Min : null, Valid(s.Max) ? s.Max : null))
                .ToList();
            if (readings.Count > 0) hardware.Add(new HardwareInfo(hw.Name, hw.HardwareType.ToString(), readings));

            switch (hw.HardwareType)
            {
                case HardwareType.Cpu when cpu is null:
                    cpu = ReadCpu(hw, all);
                    break;
                case HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel:
                    var g = ReadGpu(hw, all);
                    // Prefer the discrete GPU (the one reporting a core temperature and its own VRAM).
                    if (gpu is null || (gpu.VramTotalMb ?? 0) < (g.VramTotalMb ?? 0)) gpu = g;
                    break;
                // Installed RAM only: "Virtual Memory" (RAM plus the page file) and the per-DIMM devices are also
                // Memory hardware, and either can come first.
                case HardwareType.Memory when mem is null && IsPhysicalMemory(hw.Name):
                    var used = Find(all, SensorType.Data, "Memory Used");
                    if (used is null) break;
                    mem = new MemoryDetails(used, Find(all, SensorType.Data, "Memory Available"), Find(all, SensorType.Load, "Memory"));
                    break;
            }
        }

        Temperatures = temps;
        Hardware = hardware;
        Cpu = cpu;
        Gpu = gpu;
        Memory = mem;
    }

    private static CpuDetails ReadCpu(IHardware hw, List<ISensor> all)
    {
        double? temp = Find(all, SensorType.Temperature, "Core (Tctl/Tdie)", "CPU Package", "Core (Tctl)", "Core Max", "Core Average");
        if (temp is <= 0) temp = null;   // AMD without PawnIO reads 0
        var clocks = all.Where(s => s.SensorType == SensorType.Clock && s.Name.StartsWith("Core #") && Valid(s.Value) && s.Value > 0)
                        .Select(s => (double)s.Value!.Value).ToList();
        double? power = Find(all, SensorType.Power, "Package", "CPU Package");
        return new CpuDetails(hw.Name, temp,
            Find(all, SensorType.Load, "CPU Total"),
            power is > 0 ? power : null,
            clocks.Count > 0 ? clocks.Average() : null,
            clocks.Count > 0 ? clocks.Max() : null,
            Find(all, SensorType.Voltage, "Core (SVI2 TFN)", "Core (SVI3 TFN)", "CPU Core", "Core #1 VID", "Core #1"));
    }

    private static GpuDetails ReadGpu(IHardware hw, List<ISensor> all) => new(hw.Name,
        Find(all, SensorType.Temperature, "GPU Core"),
        Find(all, SensorType.Temperature, "GPU Hot Spot"),
        Find(all, SensorType.Temperature, "GPU Memory Junction", "GPU Memory"),
        Find(all, SensorType.Load, "GPU Core"),
        Find(all, SensorType.Power, "GPU Package", "GPU Power", "GPU Core"),
        Find(all, SensorType.Clock, "GPU Core"),
        Find(all, SensorType.Clock, "GPU Memory"),
        Find(all, SensorType.Fan, "GPU Fan", "GPU Fan 1"),
        Find(all, SensorType.Control, "GPU Fan", "GPU Fan 1"),
        Find(all, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used"),
        Find(all, SensorType.SmallData, "GPU Memory Total"));

    /// <summary>The installed-RAM device ("Total Memory", or "Generic Memory" in older versions), not "Virtual Memory".</summary>
    internal static bool IsPhysicalMemory(string hardwareName) =>
        !hardwareName.Contains("Virtual", StringComparison.OrdinalIgnoreCase);

    private static double? Find(List<ISensor> all, SensorType type, params string[] names)
    {
        foreach (var n in names)
        {
            var s = all.FirstOrDefault(x => x.SensorType == type && x.Name == n && Valid(x.Value));
            if (s is not null) return s.Value;
        }
        return null;
    }

    private static string Label(IHardware root, ISensor s) =>
        s.Hardware == root ? s.Name : $"{s.Hardware.Name} · {s.Name}";

    private static bool Valid(float? v) => v is { } f && !float.IsNaN(f) && !float.IsInfinity(f);

    public void Dispose() => _computer.Close();
}

public sealed class SimulatedSensors : ISystemSensors
{
    public IReadOnlyList<SensorValue> Temperatures { get; private set; } = [];
    public double? CpuTemp => Cpu?.Temp;
    public double? GpuTemp => Gpu?.Temp;
    public double? CpuLoad => Cpu?.Load;
    public double? GpuLoad => Gpu?.Load;
    public CpuDetails? Cpu { get; private set; }
    public GpuDetails? Gpu { get; private set; }
    public MemoryDetails? Memory { get; private set; }
    public IReadOnlyList<HardwareInfo> Hardware { get; private set; } = [];

    public void Update()
    {
        double t = Environment.TickCount64 / 1000.0;
        double cpuLoad = 35 + 30 * Math.Sin(t / 9);
        double gpuLoad = 50 + 40 * Math.Sin(t / 13);
        double cpuTemp = Math.Round(48 + cpuLoad * 0.3, 1);
        double gpuTemp = Math.Round(45 + gpuLoad * 0.25, 1);
        Cpu = new CpuDetails("Demo CPU", cpuTemp, cpuLoad, 40 + cpuLoad, 4800, 5200, 1.2);
        Gpu = new GpuDetails("Demo GPU", gpuTemp, gpuTemp + 9, gpuTemp + 6, gpuLoad, 80 + gpuLoad * 2.5, 2600, 11500, 1100, 38, 6200, 16376);
        Memory = new MemoryDetails(14.2, 17.6, 44.6);
        Temperatures =
        [
            new("/sim/cpu/0", "CPU Package", "Demo CPU", cpuTemp),
            new("/sim/gpu/0", "GPU Core", "Demo GPU", gpuTemp),
            new("/sim/mb/0", "System", "Demo Motherboard", 34),
        ];
        Hardware =
        [
            new("Demo CPU", "Cpu", [new("/sim/cpu/0", "CPU Package", "Temperature", cpuTemp, 40, 80), new("/sim/cpu/1", "CPU Total", "Load", cpuLoad, 0, 100)]),
            new("Demo GPU", "GpuNvidia", [new("/sim/gpu/0", "GPU Core", "Temperature", gpuTemp, 35, 75), new("/sim/gpu/1", "GPU Core", "Load", gpuLoad, 0, 100)]),
        ];
    }

    public void Dispose() { }
}
