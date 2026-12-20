namespace PCTune.Core.Monitoring;

public readonly record struct TimePoint(DateTimeOffset Time, float Value);

/// <summary>Histórico en memoria (por defecto 1 h a 1 lectura/s) con mínimo y máximo de la sesión por sensor.</summary>
public sealed class SensorHistory(int capacityPerSensor = 3600)
{
    private readonly Dictionary<string, Series> _series = [];
    private readonly object _lock = new();

    public sealed class Series(SensorSample meta)
    {
        public SensorSample Meta { get; internal set; } = meta;
        internal readonly Queue<TimePoint> Points = new();
        public float? Min { get; internal set; }
        public float? Max { get; internal set; }
        public float? Last { get; internal set; }
    }

    public void Add(SensorReading reading)
    {
        lock (_lock)
        {
            foreach (var s in reading.Sensors)
            {
                if (!_series.TryGetValue(s.Id, out var series)) _series[s.Id] = series = new Series(s);
                series.Meta = s;
                series.Last = s.Value;
                if (s.Value is not { } v || float.IsNaN(v)) continue;
                series.Points.Enqueue(new TimePoint(reading.Time, v));
                while (series.Points.Count > capacityPerSensor) series.Points.Dequeue();
                series.Min = series.Min is { } mn ? Math.Min(mn, v) : v;
                series.Max = series.Max is { } mx ? Math.Max(mx, v) : v;
            }
        }
    }

    public List<Series> All()
    {
        lock (_lock) return [.. _series.Values];
    }

    public List<TimePoint> Points(string id, TimeSpan window, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (!_series.TryGetValue(id, out var s)) return [];
            var from = now - window;
            return s.Points.Where(p => p.Time >= from).ToList();
        }
    }
}
