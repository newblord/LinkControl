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

    [Fact]
    public void Configured_link_adapter_streams_its_accessory_leds()
    {
        var settings = new AppSettings { LinkAdapters = { ["SIM-ADAPTER-01"] = 2 } };   // 2x LS350 = 80 LEDs
        using var engine = new ControlEngine(Defaults.BuiltIn().First(), settings, demo: true);
        EngineSnapshot? snap = null;
        using var got = new ManualResetEventSlim();
        engine.Updated += s => { if (s.HubConnected) { snap = s; got.Set(); } };
        engine.Start();
        Assert.True(got.Wait(TimeSpan.FromSeconds(15)), "no snapshot from the demo engine");
        var adapter = snap!.Devices.Single(d => d.Serial == "SIM-ADAPTER-01");
        Assert.Equal(80, adapter.LedCount);

        settings.LinkAdapters["SIM-ADAPTER-01"] = 0;                  // switched off again in Settings
        engine.ApplySettings(settings);
        Assert.True(SpinWait.SpinUntil(() => engine.Latest?.Devices.Single(d => d.Serial == "SIM-ADAPTER-01").LedCount == 0, 5000));
    }

    [Fact]
    public void Renamed_devices_keep_their_model_name_and_can_be_reset()
    {
        var settings = new AppSettings { DeviceNames = { ["SIM-AIO-0001"] = "  Loop pump  " } };
        using var engine = new ControlEngine(Defaults.BuiltIn().First(), settings, demo: true);
        engine.Start();
        Assert.True(SpinWait.SpinUntil(() => engine.Latest?.Devices.Any(d => d.Serial == "SIM-AIO-0001") == true, 15000));
        var aio = engine.Latest!.Devices.Single(d => d.Serial == "SIM-AIO-0001");
        Assert.Equal("Loop pump", aio.Name);
        Assert.True(aio.IsRenamed);
        Assert.StartsWith("iCUE LINK", aio.Model);

        settings.DeviceNames.Clear();
        engine.ApplySettings(settings);
        Assert.True(SpinWait.SpinUntil(() => engine.Latest?.Devices.Single(d => d.Serial == "SIM-AIO-0001").IsRenamed == false, 5000));
    }
}
