using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.Json;
using PCTune.Core.Monitoring;

namespace PCTune.Core.Stress;

public sealed record StressProgress(TimeSpan Elapsed, TimeSpan Planned, string Status, float? CpuTemp, float? GpuTemp);

/// <summary>
/// Vigilante de pruebas: lee los sensores cada segundo, corta la prueba si se supera una temperatura límite,
/// registra máximos y throttling, y al terminar busca errores WHEA ocurridos durante la prueba.
/// </summary>
public sealed class StressRunner(Func<MonitorFrame?> sample, TemperatureCutoffs cutoffs)
{
    /// <summary>
    /// ¿Hay sensor de temperatura para cortar esta prueba? Sin él no se ejecuta (CPU y RAM necesitan la
    /// temperatura de la CPU; GPU la de la GPU). Los benchmarks de disco son cortos y se permiten.
    /// </summary>
    public static string? MissingSensor(StressKind kind, MonitorFrame? frame)
    {
        bool Has(ComponentKind c) => frame?.Reading.Sensors.Any(s => s.ComponentKind == c && s.Kind == SensorKind.Temperature && s.Value is not null) == true;
        return kind switch
        {
            StressKind.Cpu or StressKind.Ram when !Has(ComponentKind.Cpu) =>
                "No hay lectura de la temperatura de la CPU, así que no se puede cortar la prueba si se calienta. Inicia el servicio de PCTune (y PawnIO) y vuelve a intentarlo.",
            StressKind.Gpu when !Has(ComponentKind.Gpu) =>
                "No hay lectura de la temperatura de la GPU, así que no se puede cortar la prueba si se calienta.",
            _ => null,
        };
    }

    public async Task<StressResult> RunAsync(IStressWorkload workload, TimeSpan duration, IProgress<StressProgress>? progress = null,
        CancellationToken cancel = default, bool isBenchmark = false, string label = "", string? profile = null)
    {
        var result = new StressResult
        {
            Test = workload.Name,
            Kind = workload.Kind,
            IsBenchmark = isBenchmark,
            Label = label,
            Profile = profile,
            Planned = duration,
            Start = DateTimeOffset.Now,
        };
        var peaks = new Dictionary<string, PeakTemperature>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var task = workload.RunAsync(stop.Token);
        string? cutoffReason = null;

        while (!task.IsCompleted && DateTimeOffset.Now - result.Start < duration)
        {
            try { await Task.WhenAny(task, Task.Delay(1000, cancel)); }
            catch (OperationCanceledException) { }
            if (cancel.IsCancellationRequested) break;

            var frame = sample();
            if (frame is not null)
            {
                result.SensorsAvailable = true;
                foreach (var s in frame.Reading.Sensors.Where(s => s.Kind == SensorKind.Temperature && s.Value is not null))
                {
                    var key = $"{s.Component}|{s.Name}";
                    if (!peaks.TryGetValue(key, out var p) || s.Value > p.Celsius) peaks[key] = new PeakTemperature(s.Component, s.Name, s.Value!.Value);
                }
                foreach (var t in frame.Throttling)
                {
                    if (t.Kind == ThrottleKind.Thermal) result.Throttled = true;
                    var text = $"{t.Component}: {t.Detail}";
                    if (!result.ThrottleDetails.Contains(text) && result.ThrottleDetails.Count < 10) result.ThrottleDetails.Add(text);
                }
                cutoffReason ??= CheckCutoff(frame.Reading.Sensors, workload.Kind, cutoffs);
                if (cutoffReason is not null) break;
            }

            var cpu = frame?.Reading.Sensors.Where(s => s.ComponentKind == ComponentKind.Cpu && s.Kind == SensorKind.Temperature).Max(s => s.Value);
            var gpu = frame?.Reading.Sensors.Where(s => s.ComponentKind == ComponentKind.Gpu && s.Kind == SensorKind.Temperature).Max(s => s.Value);
            progress?.Report(new StressProgress(DateTimeOffset.Now - result.Start, duration, workload.Name, cpu, gpu));
        }

        var finishedByItself = task.IsCompleted;
        stop.Cancel();
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            result.Outcome = StressOutcome.Error;
            result.Summary = e.Message;
        }

        result.Duration = DateTimeOffset.Now - result.Start;
        result.Peaks = peaks.Values.OrderByDescending(p => p.Celsius).ToList();
        result.Errors = workload.Errors;
        result.ErrorDetails = workload.ErrorDetails;
        result.Scores = workload.Scores;
        result.ScoreUnits = workload.ScoreUnits;
        result.WheaEvents = CountWhea(result.Start, DateTimeOffset.Now);

        if (result.Outcome != StressOutcome.Error)
            (result.Outcome, result.Summary) = Verdict(result, workload, cutoffReason, cancel.IsCancellationRequested,
                finishedByItself && workload is ExternalToolWorkload { ExitedEarly: true });
        return result;
    }

    /// <summary>Límite superado en algún sensor relevante, o null.</summary>
    internal static string? CheckCutoff(IEnumerable<SensorSample> sensors, StressKind kind, TemperatureCutoffs c)
    {
        foreach (var s in sensors.Where(s => s.Kind == SensorKind.Temperature && s.Value is not null))
        {
            var v = s.Value!.Value;
            var hot = s.ComponentKind switch
            {
                ComponentKind.Cpu => v >= c.Cpu ? c.Cpu : (float?)null,
                ComponentKind.Gpu when IsHotspot(s.Name) => v >= c.GpuHotspot ? c.GpuHotspot : null,
                ComponentKind.Gpu => v >= c.Gpu ? c.Gpu : null,
                ComponentKind.Storage when kind == StressKind.Disk => v >= c.Storage ? c.Storage : null,
                _ => null,
            };
            if (hot is { } limit)
                return $"{s.Component} · {s.Name} llegó a {v:0} °C (límite {limit:0} °C).";
        }
        return null;
    }

    private static bool IsHotspot(string name) =>
        name.Contains("Hot", StringComparison.OrdinalIgnoreCase) || name.Contains("Junction", StringComparison.OrdinalIgnoreCase) || name.Contains("Memory", StringComparison.OrdinalIgnoreCase);

    internal static (StressOutcome, string) Verdict(StressResult r, IStressWorkload w, string? cutoff, bool cancelled, bool toolClosedEarly)
    {
        if (cutoff is not null)
            return (StressOutcome.StoppedByTemperature, "Prueba cortada por temperatura: " + cutoff + " Mejora la refrigeración antes de repetirla.");
        if (cancelled) return (StressOutcome.Cancelled, "Prueba cancelada por el usuario.");
        if (toolClosedEarly) return (StressOutcome.ToolClosed, "La herramienta se cerró antes de tiempo (¿la cerraste tú o falló?). Resultado no concluyente.");
        if (r.Errors > 0 || r.WheaEvents > 0)
            return (StressOutcome.Unstable,
                $"Inestable: {r.Errors} error(es) de cálculo y {r.WheaEvents} error(es) de hardware WHEA. Desactiva XMP/EXPO u overclock y repite la prueba.");
        if (r.IsBenchmark) return (StressOutcome.Stable, "Benchmark completado." + (r.Throttled ? " Hubo throttling térmico: la puntuación puede ser menor de lo normal." : ""));
        if (!w.ReportsErrors)
            return (StressOutcome.Inconclusive, "Completada sin cortes ni errores WHEA. PCTune no lee el informe de esta herramienta: comprueba en su ventana si mostró errores.");
        return (StressOutcome.Stable, "Estable: sin errores de cálculo ni errores WHEA." + (r.Throttled ? " Ojo: hubo throttling térmico." : ""));
    }

    /// <summary>Errores de hardware (WHEA) registrados entre el inicio y el fin de la prueba.</summary>
    private static int CountWhea(DateTimeOffset from, DateTimeOffset to)
    {
        try
        {
            var f = from.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            var t = to.UtcDateTime.AddSeconds(5).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            var query = new EventLogQuery("System", PathType.LogName,
                $"*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and TimeCreated[@SystemTime>='{f}' and @SystemTime<='{t}']]]");
            using var reader = new EventLogReader(query);
            int n = 0;
            for (var e = reader.ReadEvent(); e is not null && n < 1000; e = reader.ReadEvent())
                using (e) n++;
            return n;
        }
        catch (EventLogException) { return 0; }
    }
}

/// <summary>Resultados guardados en %LOCALAPPDATA%\PCTune\pruebas.json.</summary>
public sealed class StressResultStore(string? path = null)
{
    private readonly string _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCTune", "pruebas.json");

    public List<StressResult> Load()
    {
        try { return File.Exists(_path) ? JsonSerializer.Deserialize<List<StressResult>>(File.ReadAllText(_path), StressCatalog.Options) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException) { return []; }
    }

    public void Add(StressResult r)
    {
        var all = Load();
        all.Insert(0, r);
        if (all.Count > 200) all.RemoveRange(200, all.Count - 200);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(all, StressCatalog.Options));
    }
}

public sealed record ScoreComparison(string Score, string Unit, double Before, double After)
{
    public double DeltaPercent => Before == 0 ? 0 : (After - Before) / Before * 100;
}

public static class BenchmarkComparer
{
    /// <summary>Compara el último benchmark «antes» con el último «después» (mismas puntuaciones).</summary>
    public static List<ScoreComparison> Compare(StressResult before, StressResult after) =>
        before.Scores.Keys.Intersect(after.Scores.Keys)
            .Select(k => new ScoreComparison(k, before.ScoreUnits.GetValueOrDefault(k, ""), before.Scores[k], after.Scores[k]))
            .ToList();
}
