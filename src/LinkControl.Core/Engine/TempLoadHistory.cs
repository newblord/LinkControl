namespace LinkControl.Core.Engine;

public readonly record struct TempLoadPoint(DateTime Time, double? Temp, double? Load);

/// <summary>
/// The last hour of a temperature and a load reading (CPU or GPU) for the System screen's graphs.
/// Thread-safe: the engine adds points on its own thread while the UI reads them.
/// </summary>
public sealed class TempLoadHistory
{
    public static readonly TimeSpan Length = TimeSpan.FromHours(1);
    private readonly object _lock = new();
    private readonly Queue<TempLoadPoint> _points = new();

    public void Add(DateTime now, double? temp, double? load)
    {
        if (temp is null && load is null) return;
        lock (_lock)
        {
            _points.Enqueue(new TempLoadPoint(now, temp, load));
            while (_points.Count > 0 && now - _points.Peek().Time > Length) _points.Dequeue();
        }
    }

    public IReadOnlyList<TempLoadPoint> Points(TimeSpan window, DateTime now)
    {
        lock (_lock) return _points.Where(p => now - p.Time <= window).ToList();
    }
}
