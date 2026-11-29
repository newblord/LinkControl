namespace LinkControl.Core.Devices.Controllers;

public enum ControllerFamily { CommanderPro, CommanderCore, CommanderDuo, HydroPlatinum }

/// <param name="Fans">Fan headers (Commander PRO) or fan channels (Commander CORE family).</param>
/// <param name="LedPorts">ARGB ports driven in software. 0 = lighting is left to the device.</param>
/// <param name="HasPump">Commander CORE / ST and Hydro AIOs: there is a pump and a liquid sensor.</param>
/// <param name="FanLeds">Hydro Platinum: LEDs in each bundled fan, driven through the pump.</param>
public sealed record ControllerModel(int Pid, string Name, ControllerFamily Family, int Fans, int LedPorts, bool HasPump, int FanLeds = 0);

/// <summary>USB product IDs of the supported non-LINK Corsair controllers (vendor 1B1C).</summary>
public static class ControllerCatalog
{
    public static readonly IReadOnlyList<ControllerModel> Models =
    [
        new(0x0C10, "Commander PRO", ControllerFamily.CommanderPro, Fans: 6, LedPorts: 2, HasPump: false),
        new(0x1D00, "Obsidian 1000D Commander PRO", ControllerFamily.CommanderPro, Fans: 6, LedPorts: 2, HasPump: false),
        new(0x0C0B, "Lighting Node PRO", ControllerFamily.CommanderPro, Fans: 0, LedPorts: 2, HasPump: false),
        new(0x0C1A, "Lighting Node CORE", ControllerFamily.CommanderPro, Fans: 0, LedPorts: 1, HasPump: false),
        new(0x0C1C, "Commander CORE", ControllerFamily.CommanderCore, Fans: 6, LedPorts: 0, HasPump: true),
        new(0x0C32, "Commander ST", ControllerFamily.CommanderCore, Fans: 6, LedPorts: 0, HasPump: true),
        new(0x0C2A, "Commander CORE XT", ControllerFamily.CommanderCore, Fans: 6, LedPorts: 0, HasPump: false),
        new(0x0C56, "iCUE COMMANDER DUO", ControllerFamily.CommanderDuo, Fans: 2, LedPorts: 2, HasPump: false),
        new(0x0C18, "Hydro H100i Platinum", ControllerFamily.HydroPlatinum, Fans: 2, LedPorts: 0, HasPump: true, FanLeds: 4),
        new(0x0C19, "Hydro H100i Platinum SE", ControllerFamily.HydroPlatinum, Fans: 2, LedPorts: 0, HasPump: true, FanLeds: 16),
        new(0x0C17, "Hydro H115i Platinum", ControllerFamily.HydroPlatinum, Fans: 2, LedPorts: 0, HasPump: true, FanLeds: 4),
        new(0x0C29, "Hydro H60i PRO XT", ControllerFamily.HydroPlatinum, Fans: 2, LedPorts: 0, HasPump: true, FanLeds: 0),
        new(0x0C20, "Hydro H100i PRO XT", ControllerFamily.HydroPlatinum, Fans: 2, LedPorts: 0, HasPump: true, FanLeds: 0),
        new(0x0C21, "Hydro H115i PRO XT", ControllerFamily.HydroPlatinum, Fans: 2, LedPorts: 0, HasPump: true, FanLeds: 0),
        new(0x0C22, "Hydro H150i PRO XT", ControllerFamily.HydroPlatinum, Fans: 3, LedPorts: 0, HasPump: true, FanLeds: 0),
        new(0x0C35, "iCUE H100i ELITE RGB", ControllerFamily.HydroPlatinum, Fans: 2, LedPorts: 0, HasPump: true, FanLeds: 0),
        new(0x0C36, "iCUE H115i ELITE RGB", ControllerFamily.HydroPlatinum, Fans: 2, LedPorts: 0, HasPump: true, FanLeds: 0),
        new(0x0C37, "iCUE H150i ELITE RGB", ControllerFamily.HydroPlatinum, Fans: 3, LedPorts: 0, HasPump: true, FanLeds: 0),
        new(0x0C40, "iCUE H100i ELITE RGB White", ControllerFamily.HydroPlatinum, Fans: 2, LedPorts: 0, HasPump: true, FanLeds: 0),
        new(0x0C41, "iCUE H150i ELITE RGB White", ControllerFamily.HydroPlatinum, Fans: 3, LedPorts: 0, HasPump: true, FanLeds: 0),
    ];

    public static ControllerModel? Find(int pid) => Models.FirstOrDefault(m => m.Pid == pid);
}
