using System.Text.Json;
using System.Text.Json.Serialization;

namespace LinkControl.Core.Profiles;

public enum CoolingMode { Curve, Fixed, Max }
public enum SensorSource { Coolant, Cpu, Gpu, CpuGpuMax, PsuTemp, Custom }
public enum LightingEffect { Off, Static, Breathing, ColorShift, Rainbow, RainbowWave, ColorWave, Spinner, Marquee, Temperature }
public enum PsuFanMode { Hardware, Fixed, Curve }
public enum LcdMode { Coolant, Cpu, Gpu, CpuGpu, Off }

public sealed class CurvePoint
{
    public double Temp { get; set; }
    public int Duty { get; set; }
    public CurvePoint() { }
    public CurvePoint(double temp, int duty) { Temp = temp; Duty = duty; }
}

public sealed class CoolingSettings
{
    public CoolingMode Mode { get; set; } = CoolingMode.Curve;
    public int FixedDuty { get; set; } = 50;
    public SensorSource Source { get; set; } = SensorSource.Coolant;
    public string? CustomSensorId { get; set; }
    public List<CurvePoint> Points { get; set; } = [];

    /// <summary>Linear interpolation between curve points, flat beyond the ends.</summary>
    public int Evaluate(double temp)
    {
        if (Points.Count == 0) return 100;
        var pts = Points.OrderBy(p => p.Temp).ToList();
        if (temp <= pts[0].Temp) return pts[0].Duty;
        if (temp >= pts[^1].Temp) return pts[^1].Duty;
        for (int i = 1; i < pts.Count; i++)
        {
            if (temp > pts[i].Temp) continue;
            var a = pts[i - 1];
            var b = pts[i];
            double f = (temp - a.Temp) / (b.Temp - a.Temp);
            return (int)Math.Round(a.Duty + (b.Duty - a.Duty) * f);
        }
        return pts[^1].Duty;
    }
}

public sealed class LightingSettings
{
    public LightingEffect Effect { get; set; } = LightingEffect.RainbowWave;
    public List<string> Colors { get; set; } = ["#00B4FF", "#FF2E88"];
    /// <summary>1 (slow) .. 10 (fast).</summary>
    public int Speed { get; set; } = 5;
    /// <summary>0..100</summary>
    public int Brightness { get; set; } = 100;
    public SensorSource Source { get; set; } = SensorSource.Coolant;
    public string? CustomSensorId { get; set; }
    public double TempLow { get; set; } = 30;
    public double TempHigh { get; set; } = 45;
}

public sealed class PsuSettings
{
    public PsuFanMode FanMode { get; set; } = PsuFanMode.Hardware;
    public int FixedDuty { get; set; } = 40;
    public CoolingSettings Curve { get; set; } = new()
    {
        Source = SensorSource.PsuTemp,
        Points = [new(30, 30), new(45, 40), new(55, 60), new(65, 100)],
    };
}

public sealed class Profile
{
    public string Name { get; set; } = "Default";
    public CoolingSettings Fans { get; set; } = Defaults.BalancedFans();
    public CoolingSettings Pumps { get; set; } = Defaults.Pump();
    /// <summary>Per-device overrides keyed by LINK device serial.</summary>
    public Dictionary<string, CoolingSettings> CoolingOverrides { get; set; } = [];
    public LightingSettings Lighting { get; set; } = new();
    public Dictionary<string, LightingSettings> LightingOverrides { get; set; } = [];
    public PsuSettings Psu { get; set; } = new();

    public CoolingSettings CoolingFor(string serial, bool isPump) =>
        CoolingOverrides.TryGetValue(serial, out var c) ? c : isPump ? Pumps : Fans;

    public LightingSettings LightingFor(string serial) =>
        LightingOverrides.TryGetValue(serial, out var l) ? l : Lighting;

    public Profile Clone() => JsonSerializer.Deserialize<Profile>(JsonSerializer.Serialize(this, Json.Options), Json.Options)!;
}

public sealed class AppSettings
{
    public string ActiveProfile { get; set; } = "Balanced";
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool DemoMode { get; set; }
    /// <summary>Above this coolant temperature every fan and pump goes to 100%.</summary>
    public double CriticalCoolantC { get; set; } = 57;
    /// <summary>
    /// LED count per ARGB port of a Commander PRO / Lighting Node, keyed by channel id ("{serial}:led1").
    /// These controllers can't detect what is plugged in; ports not listed use 30 LEDs.
    /// </summary>
    public Dictionary<string, int> ArgbLedCounts { get; set; } = [];
    /// <summary>
    /// Drive Commander CORE / CORE XT / ST lighting from LinkControl (experimental). Off: the controller keeps the
    /// lighting saved in it and LinkControl only sets fan and pump speeds.
    /// </summary>
    public bool CommanderCoreLighting { get; set; }
    /// <summary>Drive Corsair RGB memory (needs the PawnIO driver). Off: modules keep their own lighting.</summary>
    public bool RgbMemory { get; set; } = true;
    /// <summary>Look for a newer release on GitHub at start-up and every 12 hours.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>What's plugged into each iCUE LINK Adapter, keyed by the adapter's serial (accessory id, see LinkAdapterCatalog).</summary>
    public Dictionary<string, int> LinkAdapters { get; set; } = [];
    /// <summary>
    /// Names the user gave devices on the Home screen, keyed by LINK serial, controller channel id ("{serial}:fan1"),
    /// or <see cref="PsuNameKey"/>. Missing or blank: the device's own name.
    /// </summary>
    public Dictionary<string, string> DeviceNames { get; set; } = [];
    public const string PsuNameKey = "psu";
    /// <summary>What iCUE LINK LCD screens show, and how.</summary>
    public LcdMode LcdMode { get; set; } = LcdMode.Coolant;
    public int LcdBrightness { get; set; } = 100;
    /// <summary>0 = normal, 1 = 90°, 2 = 180°, 3 = 270°.</summary>
    public int LcdRotation { get; set; }
    /// <summary>Download, verify and install new releases without asking (installed copies only).</summary>
    public bool AutoInstallUpdates { get; set; }
    /// <summary>Electricity price per kWh for the Power screen's cost estimate; 0 hides the cost.</summary>
    public double EnergyPricePerKwh { get; set; }
    /// <summary>Shown before the cost, e.g. "$", "€", "£".</summary>
    public string EnergyCurrency { get; set; } = "$";
    /// <summary>Sensor ids starred on the System screen; they're listed first.</summary>
    public List<string> PinnedSensors { get; set; } = [];
}

public static class Defaults
{
    public static CoolingSettings BalancedFans() => new()
    {
        Source = SensorSource.Coolant,
        Points = [new(25, 25), new(30, 35), new(35, 55), new(40, 75), new(45, 100)],
    };

    public static CoolingSettings QuietFans() => new()
    {
        Source = SensorSource.Coolant,
        Points = [new(25, 20), new(32, 25), new(38, 40), new(43, 70), new(48, 100)],
    };

    public static CoolingSettings PerformanceFans() => new()
    {
        Source = SensorSource.Coolant,
        Points = [new(25, 45), new(30, 60), new(35, 80), new(40, 100)],
    };

    public static CoolingSettings Pump() => new()
    {
        Source = SensorSource.Coolant,
        Points = [new(25, 60), new(35, 75), new(42, 100)],
    };

    public static IEnumerable<Profile> BuiltIn()
    {
        yield return new Profile { Name = "Balanced" };
        yield return new Profile
        {
            Name = "Quiet", Fans = QuietFans(),
            Pumps = new() { Mode = CoolingMode.Curve, Points = [new(25, 50), new(38, 70), new(45, 100)] },
            Lighting = new() { Effect = LightingEffect.Breathing, Colors = ["#3A6BFF"], Speed = 2, Brightness = 60 },
        };
        yield return new Profile
        {
            Name = "Performance", Fans = PerformanceFans(), Pumps = new() { Mode = CoolingMode.Max },
            Lighting = new() { Effect = LightingEffect.Temperature, Colors = ["#00B4FF", "#FF2A00"] },
        };
    }
}

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
