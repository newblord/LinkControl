namespace LinkControl.Core.Devices.Psu;

/// <summary>Quadratic input-power fit: Pin = A*Pout^2 + B*Pout + C.</summary>
public sealed record EfficiencyFit(double A, double B, double C)
{
    public double InputPower(double outputWatts) => A * outputWatts * outputWatts + B * outputWatts + C;
}

public sealed record PsuModel(int ProductId, string Name, EfficiencyFit? Fit115 = null, EfficiencyFit? Fit230 = null);

public static class PsuCatalog
{
    public static readonly IReadOnlyList<PsuModel> Models =
    [
        new(0x1C05, "HX750i"),
        new(0x1C06, "HX850i"),
        new(0x1C07, "HX1000i"),
        new(0x1C08, "HX1200i"),
        new(0x1C23, "HX1200i (ATX 3.1)"),
        new(0x1C27, "HX1200i (ATX 3.1)"),
        new(0x1C0A, "RM650i"),
        new(0x1C0B, "RM750i"),
        new(0x1C0C, "RM850i"),
        new(0x1C0D, "RM1000i"),
        new(0x1C1E, "HX1000i (2022)",
            new EfficiencyFit(0.00012038623467957958, 0.9899868099948035, 13.125601514017152),
            new EfficiencyFit(8.725695209710315e-05, 1.0017598021499974, 9.789546063300154)),
        new(0x1C1F, "HX1500i (2022)"),
    ];

    public static PsuModel? Find(int pid) => Models.FirstOrDefault(m => m.ProductId == pid);
}
