using PCTune.Core.Models;

namespace PCTune.Core.Health;

/// <summary>Salud de un disco. Los campos nulos no están disponibles para ese disco o esa fuente.</summary>
public sealed class DiskHealthInfo
{
    public string DeviceId { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Serial { get; set; }
    public DiskBusType Bus { get; set; }
    public DiskMediaType Media { get; set; }
    public DiskHealth WindowsHealth { get; set; }

    /// <summary>Vida útil consumida en % (NVMe "Percentage Used" o contador Wear de Windows).</summary>
    public int? WearPercent { get; set; }
    public int? AvailableSparePercent { get; set; }
    public int? AvailableSpareThreshold { get; set; }
    public ulong? PowerOnHours { get; set; }
    public int? TemperatureC { get; set; }
    public ulong? Reallocated { get; set; }
    public ulong? Pending { get; set; }
    public ulong? Uncorrectable { get; set; }
    public ulong? CrcErrors { get; set; }
    public ulong? MediaErrors { get; set; }
    public ulong? UnsafeShutdowns { get; set; }
    public ulong? TerabytesWrittenTimes100 { get; set; }

    /// <summary>Byte "Critical Warning" del registro de salud NVMe (0 = sin avisos).</summary>
    public byte? NvmeCriticalWarning { get; set; }

    /// <summary>Predicción de fallo SMART que informa Windows.</summary>
    public bool? PredictFailure { get; set; }

    public string Source { get; set; } = "";
}

public sealed record BatteryInfo(string Name, uint DesignedCapacityMWh, uint FullChargeCapacityMWh, uint? CycleCount, string? Chemistry)
{
    /// <summary>Capacidad actual frente a la de diseño, en %.</summary>
    public double? HealthPercent => DesignedCapacityMWh > 0 ? 100.0 * FullChargeCapacityMWh / DesignedCapacityMWh : null;
}

/// <summary>Eventos del visor de eventos agrupados por tipo (últimos <see cref="HealthReport.EventDays"/> días).</summary>
public sealed record EventGroup(
    string Category,
    string Title,
    FindingSeverity Severity,
    int Count,
    DateTime Last,
    string Sample,
    string Recommendation);

public sealed record HealthFinding(FindingSeverity Severity, string Subject, string Title, string Detail, string Recommendation);

public sealed class HealthReport
{
    public const int EventDays = 30;
    public DateTimeOffset ScannedAt { get; set; } = DateTimeOffset.Now;
    public List<DiskHealthInfo> Disks { get; set; } = [];
    /// <summary>De dónde salen los datos SMART (servicio, proceso elevado o solo el estado general de Windows).</summary>
    public string DiskSource { get; set; } = "";
    public bool SmartAvailable { get; set; }
    public List<BatteryInfo> Batteries { get; set; } = [];
    public List<EventGroup> Events { get; set; } = [];
    public List<HealthFinding> Findings { get; set; } = [];
    public List<ScanIssue> Issues { get; set; } = [];
}
