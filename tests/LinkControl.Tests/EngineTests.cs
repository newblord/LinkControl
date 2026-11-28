using LinkControl.Core.Engine;
using LinkControl.Core.Profiles;

namespace LinkControl.Tests;

public class EngineTests
{
    [Fact]
    public void Link_device_temperatures_are_listed_first_as_curve_sources()
    {
        using var engine = new ControlEngine(Defaults.BuiltIn().First(), new AppSettings(), demo: true);
        EngineSnapshot? snap = null;
        using var got = new ManualResetEventSlim();
        engine.Updated += s => { if (s.HubConnected && s.Temperatures.Count > 0) { snap = s; got.Set(); } };
        engine.Start();
        Assert.True(got.Wait(TimeSpan.FromSeconds(15)), "no snapshot from the demo engine");

        var qx = snap!.Temperatures.Where(t => t.Id.StartsWith("link:SIM-QX")).ToList();
        Assert.Equal(3, qx.Count);                                    // the demo hub has three QX fans
        Assert.All(qx, t => Assert.Equal("iCUE LINK", t.Hardware));
        Assert.Contains(snap.Temperatures, t => t.Id == "link:SIM-AIO-0001" && t.Name.Contains("coolant"));
        Assert.StartsWith("link:", snap.Temperatures[0].Id);          // device sensors before system sensors
    }
}
