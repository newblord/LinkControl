using LinkControl.Core.Devices.Link;
using LinkControl.Core.Lighting;

namespace LinkControl.Core.Devices.Controllers;

/// <summary>
/// One controllable output of a cooling/lighting controller: a fan header, a pump, or an ARGB port.
/// <see cref="Id"/> is unique across all controllers ("{controller serial}:fan3") and is what profiles key overrides on.
/// </summary>
public sealed record ControllerChannel(string Id, int Index, string Name, LinkKind Kind, int LedCount, int MinDuty)
{
    public bool HasSpeed => Kind is LinkKind.Fan or LinkKind.Pump or LinkKind.AioPump;
    public bool IsPump => Kind is LinkKind.Pump or LinkKind.AioPump;
}

/// <summary>A temperature input on a controller (external probe, or the AIO's liquid sensor).</summary>
public sealed record ControllerProbe(string Id, string Name);

public sealed record ControllerStatus(
    IReadOnlyDictionary<string, int> Rpm,
    IReadOnlyDictionary<string, double> Temps,
    double? CoolantC);

/// <summary>
/// A Corsair fan / pump / lighting controller other than the iCUE LINK hub
/// (Commander PRO, Commander CORE / CORE XT / ST, Lighting Node PRO / CORE).
/// </summary>
public interface ICoolingController : IDisposable
{
    string Name { get; }
    string Firmware { get; }
    /// <summary>USB serial number, or the device path when the device has none.</summary>
    string Serial { get; }
    IReadOnlyList<ControllerChannel> Channels { get; }
    IReadOnlyList<ControllerProbe> Probes { get; }
    bool SupportsLighting { get; }

    /// <summary>Query the device and enumerate its channels and probes.</summary>
    void Open();
    ControllerStatus Read();
    /// <summary>Duty in percent per channel id; channels not in the map are left alone.</summary>
    void SetDuties(IReadOnlyDictionary<string, int> duties);
    /// <summary>Colours per ARGB channel id. Must be called at least every few seconds to keep software lighting.</summary>
    void WriteColors(IReadOnlyDictionary<string, Rgb[]> colors);
    /// <summary>Change the LED count of an ARGB port the device can't detect itself. Ignored by devices that report it.</summary>
    void SetLedCount(string channelId, int count);
    /// <summary>Leave the device in a safe state that does not need LinkControl running.</summary>
    void Close();
}
