using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace PCTune.Core.Monitoring;

/// <summary>
/// Detecta throttling sin privilegios:
/// - CPU: contador "% Performance Limit" de Windows (&lt; 100 = el firmware limita el rendimiento) + temperatura.
/// - GPU NVIDIA: motivos de reducción de reloj de nvidia-smi (térmico o por potencia).
/// </summary>
public sealed class ThrottleDetector : IDisposable
{
    /// <summary>Por encima de esta temperatura de CPU, una limitación se considera térmica.</summary>
    public const float CpuThermalHint = 85;

    private readonly PerformanceCounter? _cpuLimit;
    private readonly NvidiaClockReasons _nvidia = new();

    public ThrottleDetector()
    {
        try
        {
            _cpuLimit = new PerformanceCounter("Processor Information", "% Performance Limit", "_Total", readOnly: true);
            _cpuLimit.NextValue(); // la primera lectura siempre es 0
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            _cpuLimit = null;
        }
    }

    public List<ThrottleState> Read(IReadOnlyList<SensorSample> sensors)
    {
        var result = new List<ThrottleState>();

        if (_cpuLimit is not null)
        {
            float limit;
            try { limit = _cpuLimit.NextValue(); }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception) { limit = 100; }
            var cpuTemp = sensors.Where(s => s.ComponentKind == ComponentKind.Cpu && s.Kind == SensorKind.Temperature && s.Value is not null)
                .Select(s => s.Value!.Value).DefaultIfEmpty(float.NaN).Max();
            result.AddRange(EvaluateCpu(limit, float.IsNaN(cpuTemp) ? null : cpuTemp));
        }

        foreach (var g in _nvidia.Latest())
        {
            if (g.Thermal)
                result.Add(new ThrottleState(g.Name, ThrottleKind.Thermal, $"La GPU baja frecuencias por temperatura ({g.Temperature:0} °C). Revisa la ventilación y la curva de ventiladores."));
            else if (g.PowerBrake)
                result.Add(new ThrottleState(g.Name, ThrottleKind.Power, "Freno de potencia por hardware: la fuente o los cables de alimentación de la GPU podrían no dar suficiente energía."));
            else if (g.PowerCap)
                result.Add(new ThrottleState(g.Name, ThrottleKind.Power, "Limitada por su límite de potencia. Es normal en carga máxima."));
        }
        return result;
    }

    /// <summary>Lógica de CPU separada para poder probarla.</summary>
    internal static IEnumerable<ThrottleState> EvaluateCpu(float performanceLimit, float? cpuTemp)
    {
        if (performanceLimit >= 99) yield break;
        if (cpuTemp is { } t && t >= CpuThermalHint)
            yield return new ThrottleState("CPU", ThrottleKind.Thermal,
                $"Rendimiento limitado al {performanceLimit:0} % con la CPU a {t:0} °C: throttling térmico. Revisa el disipador, la pasta térmica y la curva de ventiladores.");
        else
            yield return new ThrottleState("CPU", ThrottleKind.Power,
                $"Rendimiento limitado al {performanceLimit:0} % por el firmware sin temperatura alta: límite de potencia o corriente, o plan de energía.");
    }

    public void Dispose()
    {
        _cpuLimit?.Dispose();
        _nvidia.Dispose();
    }
}

/// <summary>Proceso nvidia-smi de larga duración que emite una línea cada 2 s (evita lanzar un proceso por lectura).</summary>
internal sealed class NvidiaClockReasons : IDisposable
{
    public sealed record Gpu(int Index, string Name, float Temperature, bool Thermal, bool PowerCap, bool PowerBrake);

    private const string Fields = "index,name,temperature.gpu,clocks_event_reasons.hw_thermal_slowdown,clocks_event_reasons.sw_thermal_slowdown,clocks_event_reasons.sw_power_cap,clocks_event_reasons.hw_power_brake_slowdown";
    private readonly Dictionary<int, (Gpu Gpu, DateTime At)> _latest = [];
    private readonly object _lock = new();
    private Process? _process;

    public NvidiaClockReasons()
    {
        var exe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(exe)) return;
        try
        {
            _process = new Process
            {
                StartInfo = new ProcessStartInfo(exe, $"--query-gpu={Fields} --format=csv,noheader,nounits -lms 2000")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            _process.OutputDataReceived += (_, e) => { if (Parse(e.Data) is { } g) lock (_lock) _latest[g.Index] = (g, DateTime.UtcNow); };
            _process.Start();
            ChildProcessJob.Add(_process);
            _process.BeginOutputReadLine();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            _process = null;
        }
    }

    public List<Gpu> Latest()
    {
        lock (_lock)
            return _latest.Values.Where(v => DateTime.UtcNow - v.At < TimeSpan.FromSeconds(10)).Select(v => v.Gpu).ToList();
    }

    internal static Gpu? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var f = line.Split(',', StringSplitOptions.TrimEntries);
        if (f.Length < 7 || !int.TryParse(f[0], out var index)) return null;
        float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var temp);
        static bool Active(string s) => s.Equals("Active", StringComparison.OrdinalIgnoreCase);
        return new Gpu(index, f[1], temp, Active(f[3]) || Active(f[4]), Active(f[5]), Active(f[6]));
    }

    public void Dispose()
    {
        try { if (_process is { HasExited: false }) _process.Kill(); }
        catch (InvalidOperationException) { }
        _process?.Dispose();
    }
}
