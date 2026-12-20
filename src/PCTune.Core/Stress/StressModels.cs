using System.Text.Json;
using System.Text.Json.Serialization;

namespace PCTune.Core.Stress;

public enum StressKind { Cpu, Gpu, Ram, Disk }

public enum StressOutcome { Running, Stable, Unstable, StoppedByTemperature, Cancelled, ToolClosed, Inconclusive, Error }

public sealed class StressTool
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public StressKind Kind { get; set; }
    public string Homepage { get; set; } = "";
    public List<string> ExeNames { get; set; } = [];
    public List<string> CommonPaths { get; set; } = [];
    public string Args { get; set; } = "";
    public string? Results { get; set; }
    public bool Bootable { get; set; }
    public string Notes { get; set; } = "";
}

public sealed class TemperatureCutoffs
{
    public float Cpu { get; set; } = 95;
    public float Gpu { get; set; } = 90;
    public float GpuHotspot { get; set; } = 105;
    public float Storage { get; set; } = 75;
}

public sealed class StressCatalog
{
    public int Schema { get; set; } = 1;
    public TemperatureCutoffs Cutoffs { get; set; } = new();
    public List<StressTool> Tools { get; set; } = [];

    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static StressCatalog Parse(string json) => JsonSerializer.Deserialize<StressCatalog>(json, Options) ?? new StressCatalog();

    public static StressCatalog LoadDefault()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "stress-tools.json");
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : new StressCatalog();
    }
}

/// <summary>Temperatura máxima vista de un componente durante la prueba.</summary>
public sealed record PeakTemperature(string Component, string Sensor, float Celsius);

/// <summary>Resultado guardado de una prueba de estrés o benchmark.</summary>
public sealed class StressResult
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Test { get; set; } = "";
    public StressKind Kind { get; set; }
    public bool IsBenchmark { get; set; }
    /// <summary>Etiqueta para comparar: "antes", "después" o vacía.</summary>
    public string Label { get; set; } = "";
    public string? Profile { get; set; }
    public DateTimeOffset Start { get; set; } = DateTimeOffset.Now;
    public TimeSpan Planned { get; set; }
    public TimeSpan Duration { get; set; }
    public StressOutcome Outcome { get; set; } = StressOutcome.Running;
    public string Summary { get; set; } = "";
    public List<PeakTemperature> Peaks { get; set; } = [];
    public bool Throttled { get; set; }
    public List<string> ThrottleDetails { get; set; } = [];
    public int Errors { get; set; }
    public List<string> ErrorDetails { get; set; } = [];
    public int WheaEvents { get; set; }
    /// <summary>Puntuaciones del benchmark (nombre → valor), p. ej. "CPU multinúcleo" → 1234.</summary>
    public Dictionary<string, double> Scores { get; set; } = [];
    public Dictionary<string, string> ScoreUnits { get; set; } = [];
    public bool SensorsAvailable { get; set; }
}
