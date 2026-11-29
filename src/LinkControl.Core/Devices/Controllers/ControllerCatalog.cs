namespace LinkControl.Core.Devices.Controllers;

public enum ControllerFamily { CommanderPro, CommanderCore, CommanderDuo }

/// <param name="Fans">Fan headers (Commander PRO) or fan channels (Commander CORE family).</param>
/// <param name="LedPorts">ARGB ports driven in software. 0 = lighting is left to the device.</param>
/// <param name="HasPump">Commander CORE / ST: channel 0 is the AIO pump and probe 0 is its liquid sensor.</param>
public sealed record ControllerModel(int Pid, string Name, ControllerFamily Family, int Fans, int LedPorts, bool HasPump);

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
    ];

    public static ControllerModel? Find(int pid) => Models.FirstOrDefault(m => m.Pid == pid);
}
