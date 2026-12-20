namespace PCTune.Core.Monitoring;

/// <summary>Une fuente de sensores, histórico (memoria y disco), alertas y detección de throttling. Un Tick por segundo.</summary>
public sealed class TemperatureMonitor(ISensorSource source, AlertRules? rules = null, HistoryStore? store = null) : IDisposable
{
    private readonly ThrottleDetector _throttle = new();

    public ISensorSource Source => source;
    public SensorHistory History { get; } = new();
    public HistoryStore Store { get; } = store ?? new HistoryStore();
    public AlertEngine Alerts { get; } = new(rules ?? AlertRules.LoadDefault());
    public List<AlertEvent> AlertLog { get; } = [];

    public MonitorFrame Tick()
    {
        var reading = source.Read();
        History.Add(reading);
        Store.Append(reading);
        var events = Alerts.Evaluate(reading);
        AlertLog.InsertRange(0, events);
        if (AlertLog.Count > 200) AlertLog.RemoveRange(200, AlertLog.Count - 200);
        return new MonitorFrame(reading, _throttle.Read(reading.Sensors), events);
    }

    public void Dispose()
    {
        _throttle.Dispose();
        source.Dispose();
    }
}
