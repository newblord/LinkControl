using System.Diagnostics;

namespace LinkControl.Core.Engine;

/// <summary>
/// Programs that drive the same Corsair hardware. Two programs sending commands to an iCUE LINK hub at the same time
/// can interleave them; this has left a hub refusing all control (hardware error 7) even after power cycles. While
/// any of these run, LinkControl hands its devices back to hardware control and doesn't touch them.
/// </summary>
public static class ConflictingSoftware
{
    /// <summary>Process name (without .exe) to the name shown to the user.</summary>
    public static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["iCUE"] = "iCUE",
        ["Corsair.Service"] = "Corsair Service",
        ["CorsairService"] = "Corsair Service",
        ["CorsairDeviceControlService"] = "Corsair Device Control Service",
        ["CorsairLink"] = "Corsair Link",
        ["CorsairLink4"] = "Corsair Link",
        ["SignalRgb"] = "SignalRGB",
        ["OpenRGB"] = "OpenRGB",
        ["OpenLinkHub"] = "OpenLinkHub",
        ["liquidctl"] = "liquidctl",
    };

    /// <summary>The conflicting programs among these process names, each named once.</summary>
    public static IReadOnlyList<string> Match(IEnumerable<string> processNames) =>
        processNames.Select(n => Known.GetValueOrDefault(n)).OfType<string>().Distinct().ToList();

    /// <summary>Conflicting programs running now.</summary>
    public static IReadOnlyList<string> Running()
    {
        var names = new List<string>();
        foreach (var p in Process.GetProcesses())
        {
            try { names.Add(p.ProcessName); }
            catch { /* exited meanwhile */ }
            finally { p.Dispose(); }
        }
        return Match(names);
    }
}
