namespace LinkControl.Core.Devices.Link;

/// <param name="Id">Stable id stored in settings (0 = nothing connected).</param>
/// <param name="Command">Device command code the hub needs for this accessory.</param>
/// <param name="Parts">Sub-devices in LED order, e.g. the six strips of a 5000T case.</param>
public sealed record AdapterAccessory(int Id, string Name, int Command, IReadOnlyList<(string Name, int Leds)> Parts)
{
    public int Leds => Parts.Sum(p => p.Leds);
}

/// <summary>
/// What can be plugged into an iCUE LINK Adapter. The adapter can't report it, so the user picks one (as in iCUE).
/// LED counts and command codes as documented by OpenLinkHub (database/external/linkadapter.json).
/// </summary>
public static class LinkAdapterCatalog
{
    public static readonly IReadOnlyList<AdapterAccessory> Accessories = Build();

    public static AdapterAccessory? Find(int id) => Accessories.FirstOrDefault(a => a.Id == id);

    private static List<AdapterAccessory> Build()
    {
        var list = new List<AdapterAccessory> { new(0, "Nothing connected", 0, []) };
        int id = 1;
        void Repeat(string name, int max, int leds, string part)
        {
            for (int n = 1; n <= max; n++, id++)
                list.Add(new(id, $"{n}x {name}", 1, Enumerable.Range(1, n).Select(i => ($"{part} {i}", leds)).ToList()));
        }
        Repeat("LS350 Aurora strip", 5, 40, "LS350");
        Repeat("LS430 Aurora strip", 4, 49, "LS430");
        list.Add(new(id++, "iCUE LINK 5000T RGB case", 0x1C,
            [("Strip 1", 32), ("Strip 2", 38), ("Strip 3", 32), ("Strip 4", 32), ("Strip 5", 38), ("Strip 6", 32)]));
        Repeat("QX series fan", 6, 34, "Fan");
        Repeat("LL series fan", 6, 16, "Fan");
        Repeat("RGB LED strip", 6, 10, "Strip");
        Repeat("8-LED series fan", 6, 8, "Fan");
        list.Add(new(id++, "iCUE LINK 9000D RGB AIRFLOW case", 1, [("Logo", 4), ("I/O panel", 18)]));
        list.Add(new(id++, "LC100 starter kit", 1, Enumerable.Range(1, 9).Select(i => ($"Triangle {i}", 9)).ToList()));
        return list;
    }
}
