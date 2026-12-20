using PCTune.Core.Models;

namespace PCTune.Core.Monitoring;

public enum SensorKind { Temperature, Fan, Load, Power, Other }

public enum ComponentKind { Cpu, Gpu, Storage, Motherboard, Memory, Other }

/// <summary>Una lectura de un sensor. <see cref="Id"/> es estable entre lecturas (identificador de LibreHardwareMonitor).</summary>
public sealed record SensorSample(string Id, string Component, ComponentKind ComponentKind, string Name, SensorKind Kind, float? Value);

/// <param name="FullAccess">true si la fuente tiene privilegios (servicio o proceso elevado) y ve todos los sensores.</param>
/// <param name="Hint">Qué falta para ver más sensores (p. ej. instalar PawnIO), o null.</param>
public sealed record SensorReading(DateTimeOffset Time, List<SensorSample> Sensors, string Source, bool FullAccess, string? Hint = null);

/// <summary>Fuente de sensores: el servicio con privilegios o, si no está, lectura local limitada.</summary>
public interface ISensorSource : IDisposable
{
    string Description { get; }
    SensorReading Read();
}

public enum ThrottleKind { Thermal, Power, Other }

public sealed record ThrottleState(string Component, ThrottleKind Kind, string Detail);

public sealed record AlertEvent(DateTimeOffset Time, FindingSeverity Severity, string Component, string Sensor, float Value, float Threshold, bool Cleared)
{
    public string Text => Cleared
        ? $"{Component} · {Sensor}: vuelve a la normalidad ({Value:0} °C)"
        : $"{Component} · {Sensor}: {Value:0} °C (umbral {(Severity == FindingSeverity.Critical ? "crítico" : "de aviso")} {Threshold:0} °C)";
}

/// <summary>Resultado de un ciclo del monitor.</summary>
public sealed record MonitorFrame(SensorReading Reading, List<ThrottleState> Throttling, List<AlertEvent> NewAlerts);
