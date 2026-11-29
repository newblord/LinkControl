namespace LinkControl.Core.Devices.Link;

public enum LinkKind { Fan, AioPump, Pump, CpuBlock, GpuBlock, Psu, Adapter, Lcd, Other, LedStrip, Memory }

public sealed record LinkModel(byte Type, byte Model, string Name, int LedCount, LinkKind Kind, bool HasSpeed, bool HasTemp)
{
    public bool IsPump => Kind is LinkKind.AioPump or LinkKind.Pump;
    public bool IsTitan => Type == 17;
}

/// <summary>Known iCUE LINK device types/models (type byte, model byte) as reported by the hub.</summary>
public static class LinkCatalog
{
    public static readonly IReadOnlyList<LinkModel> Models =
    [
        new(1, 0, "iCUE LINK QX RGB", 34, LinkKind.Fan, true, true),
        new(2, 0, "iCUE LINK LX RGB", 18, LinkKind.Fan, true, false),
        new(3, 0, "iCUE LINK RX RGB MAX", 8, LinkKind.Fan, true, false),
        new(15, 0, "iCUE LINK RX RGB", 8, LinkKind.Fan, true, false),
        new(4, 0, "iCUE LINK RX MAX", 0, LinkKind.Fan, true, false),
        new(19, 0, "iCUE LINK RX", 0, LinkKind.Fan, true, false),
        new(7, 0, "iCUE LINK H100i", 20, LinkKind.AioPump, true, true),
        new(7, 4, "iCUE LINK H100i", 20, LinkKind.AioPump, true, true),
        new(7, 1, "iCUE LINK H115i", 20, LinkKind.AioPump, true, true),
        new(7, 2, "iCUE LINK H150i", 20, LinkKind.AioPump, true, true),
        new(7, 5, "iCUE LINK H150i", 20, LinkKind.AioPump, true, true),
        new(7, 3, "iCUE LINK H170i", 20, LinkKind.AioPump, true, true),
        new(17, 0, "iCUE LINK TITAN 240", 20, LinkKind.AioPump, true, true),
        new(17, 4, "iCUE LINK TITAN 240", 20, LinkKind.AioPump, true, true),
        new(17, 1, "iCUE LINK TITAN 280", 20, LinkKind.AioPump, true, true),
        new(17, 2, "iCUE LINK TITAN 360", 20, LinkKind.AioPump, true, true),
        new(17, 5, "iCUE LINK TITAN 360", 20, LinkKind.AioPump, true, true),
        new(17, 3, "iCUE LINK TITAN 420", 20, LinkKind.AioPump, true, true),
        new(9, 0, "iCUE LINK XC7 ELITE", 24, LinkKind.CpuBlock, false, true),
        new(9, 1, "iCUE LINK XC7 ELITE", 24, LinkKind.CpuBlock, false, true),
        new(10, 0, "iCUE LINK XG3 HYBRID", 22, LinkKind.GpuBlock, true, false),
        new(13, 0, "iCUE LINK XG7 RGB", 16, LinkKind.GpuBlock, false, false),
        new(12, 0, "iCUE LINK XD5 ELITE", 22, LinkKind.Pump, true, true),
        new(25, 0, "iCUE LINK XD6 ELITE", 22, LinkKind.Pump, true, true),
        new(16, 0, "VRM Cooler Module", 0, LinkKind.Fan, true, false),
        new(5, 0, "iCUE LINK ADAPTER", 0, LinkKind.Adapter, false, false),
        new(5, 1, "iCUE LINK ADAPTER", 0, LinkKind.Adapter, false, false),
        new(5, 2, "iCUE LINK ADAPTER", 0, LinkKind.Adapter, false, false),
        // Each Commander DUO fan port shows up as its own LINK channel with speed and a temperature probe.
        new(27, 0, "iCUE COMMANDER DUO port", 0, LinkKind.Fan, true, true),
        new(11, 0, "HX1000i (LINK)", 0, LinkKind.Psu, false, false),
        new(11, 1, "HX1200i (LINK)", 0, LinkKind.Psu, false, false),
        new(11, 2, "HX1500i (LINK)", 0, LinkKind.Psu, false, false),
        new(26, 8, "LCD Screen Module", 32, LinkKind.Lcd, false, false),
        new(26, 1, "iCUE LINK AIO Pump", 20, LinkKind.AioPump, true, true),
        new(26, 0, "iCUE LINK Fan", 8, LinkKind.Fan, true, false),
    ];

    public static LinkModel? Find(byte type, byte model) =>
        Models.FirstOrDefault(m => m.Type == type && m.Model == model);
}
