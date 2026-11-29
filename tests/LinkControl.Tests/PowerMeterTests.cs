using LinkControl.Core.Power;
using Xunit;

namespace LinkControl.Tests;

public class PowerMeterTests
{
    private static readonly DateTime T0 = new(2026, 11, 29, 12, 0, 0);

    [Fact]
    public void Integrates_wall_power_into_kwh()
    {
        var m = new PowerMeter();
        // 3600 one-second samples at 500 W from the wall = 0.5 kWh.
        for (int i = 0; i <= 3600; i++) m.Add(T0.AddSeconds(i), 460, 500);
        Assert.Equal(0.5, m.SessionKwh, 3);
        Assert.Equal(0.5, m.KwhOn(T0), 3);
    }

    [Fact]
    public void Uses_output_when_wall_power_is_unknown_and_skips_gaps()
    {
        var m = new PowerMeter();
        m.Add(T0, 360, null);
        m.Add(T0.AddSeconds(10), 360, null);           // 10 s at 360 W = 0.001 kWh
        m.Add(T0.AddMinutes(30), 360, null);           // after sleep: not counted
        Assert.Equal(0.001, m.SessionKwh, 6);
    }

    [Fact]
    public void Keeps_one_hour_of_history_and_filters_by_window()
    {
        var m = new PowerMeter();
        for (int i = 0; i <= 90; i++) m.Add(T0.AddMinutes(i), i, null);
        var now = T0.AddMinutes(90);
        Assert.Equal(61, m.Samples(TimeSpan.FromHours(2), now).Count);
        Assert.Equal(11, m.Samples(TimeSpan.FromMinutes(10), now).Count);
    }

    [Fact]
    public void Energy_survives_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"lc-energy-{Guid.NewGuid():N}.json");
        try
        {
            var m = new PowerMeter(path);
            m.Add(T0, 1000, 1000);
            m.Add(T0.AddSeconds(9), 1000, 1000);       // 0.0025 kWh
            m.Save(T0.AddSeconds(9));
            var again = new PowerMeter(path);
            Assert.Equal(0.0025, again.KwhOn(T0), 6);
            Assert.Equal(0, again.SessionKwh);
            Assert.Equal(0.0025, again.KwhLastDays(T0.AddDays(3), 7), 6);
            Assert.Equal(0, again.KwhLastDays(T0.AddDays(8), 7));
        }
        finally { File.Delete(path); }
    }
}
