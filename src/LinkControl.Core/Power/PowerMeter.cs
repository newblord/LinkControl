using System.Text.Json;

namespace LinkControl.Core.Power;

public readonly record struct PowerSample(DateTime Time, double OutputWatts, double? WallWatts);

/// <summary>
/// Keeps the last hour of PSU readings for the Power screen's chart and adds up the energy drawn per day.
/// Energy uses the power from the wall when the PSU reports it (otherwise its output) and is kept in
/// energy.json next to the settings, so "today" survives a restart. Thread-safe: the engine adds samples
/// on its own thread while the UI reads them.
/// </summary>
public sealed class PowerMeter
{
    public static readonly TimeSpan HistoryLength = TimeSpan.FromHours(1);
    /// <summary>A longer gap (sleep, app closed, PSU unplugged) isn't counted as energy.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(15);
    private const int DaysKept = 400;

    private readonly object _lock = new();
    private readonly Queue<PowerSample> _samples = new();
    private readonly string? _path;
    private Dictionary<string, double> _kwhByDay = [];
    private PowerSample? _last;
    private DateTime _lastSave;
    private bool _dirty;

    public PowerMeter(string? path = null)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            var file = JsonSerializer.Deserialize<EnergyFile>(File.ReadAllText(path));
            if (file?.KwhByDay is { } days) _kwhByDay = days;
        }
        catch { /* a damaged file just starts the counts again */ }
    }

    /// <summary>Energy since this meter was created (this run of the app).</summary>
    public double SessionKwh { get; private set; }

    public void Add(DateTime now, double outputWatts, double? wallWatts)
    {
        var sample = new PowerSample(now, outputWatts, wallWatts);
        lock (_lock)
        {
            if (_last is { } prev && now > prev.Time && now - prev.Time <= MaxGap)
            {
                double w0 = prev.WallWatts ?? prev.OutputWatts, w1 = wallWatts ?? outputWatts;
                double kwh = (w0 + w1) / 2 * (now - prev.Time).TotalHours / 1000;
                // A sample spanning midnight is booked to the day it ends in; close enough at one-second steps.
                var day = DayKey(now);
                _kwhByDay[day] = _kwhByDay.GetValueOrDefault(day) + kwh;
                SessionKwh += kwh;
                _dirty = true;
            }
            _last = sample;
            _samples.Enqueue(sample);
            while (_samples.Count > 0 && now - _samples.Peek().Time > HistoryLength) _samples.Dequeue();
        }
        if (now - _lastSave > TimeSpan.FromMinutes(1)) Save(now);
    }

    public IReadOnlyList<PowerSample> Samples(TimeSpan window, DateTime now)
    {
        lock (_lock) return _samples.Where(s => now - s.Time <= window).ToList();
    }

    public double KwhOn(DateTime day)
    {
        lock (_lock) return _kwhByDay.GetValueOrDefault(DayKey(day));
    }

    /// <summary>Energy over the last <paramref name="days"/> days including today.</summary>
    public double KwhLastDays(DateTime now, int days)
    {
        lock (_lock) return Enumerable.Range(0, days).Sum(i => _kwhByDay.GetValueOrDefault(DayKey(now.AddDays(-i))));
    }

    public void Save(DateTime now)
    {
        Dictionary<string, double> copy;
        lock (_lock)
        {
            _lastSave = now;
            if (!_dirty || _path is null) return;
            _dirty = false;
            foreach (var old in _kwhByDay.Keys.OrderByDescending(k => k).Skip(DaysKept).ToList()) _kwhByDay.Remove(old);
            copy = new(_kwhByDay);
        }
        try
        {
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new EnergyFile { KwhByDay = copy }, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _path, overwrite: true);
        }
        catch { lock (_lock) _dirty = true; /* try again at the next save */ }
    }

    private static string DayKey(DateTime t) => t.ToString("yyyy-MM-dd");

    private sealed class EnergyFile
    {
        public Dictionary<string, double> KwhByDay { get; set; } = [];
    }
}
