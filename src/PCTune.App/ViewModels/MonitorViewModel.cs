using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using PCTune.App.Controls;
using PCTune.Core.Models;
using PCTune.Core.Monitoring;
using PCTune.Sensors;

namespace PCTune.App.ViewModels;

public sealed record ChartPanelData(string Title, string Unit, IReadOnlyList<ChartSeries> Series, double? Threshold, string? Note,
    TimeSpan Window, DateTimeOffset End);

/// <summary>Gráfica de un componente. Se actualiza en sitio para no recrear el control cada segundo.</summary>
public sealed class ChartPanel(ChartPanelData data) : INotifyPropertyChanged
{
    public ChartPanelData Data { get; private set; } = data;

    public string Title => Data.Title;
    public string Unit => Data.Unit;
    public IReadOnlyList<ChartSeries> Series => Data.Series;
    public double? Threshold => Data.Threshold;
    public string? Note => Data.Note;
    public TimeSpan Window => Data.Window;
    public DateTimeOffset End => Data.End;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(ChartPanelData data)
    {
        Data = data;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null)); // todas las propiedades
    }
}

public sealed record SensorRow(string Component, string Sensor, string Kind, string Current, string Min, string Max);

public sealed record StatusItem(string Icon, string Label, string Text);

public sealed record WindowOption(string Label, TimeSpan Span, bool FromDisk)
{
    public override string ToString() => Label;
}

/// <summary>Resumen térmico de un componente: valor más alto, estado y umbrales que se aplican.</summary>
public sealed record ThermalCard(string Icon, string Title, string Value, string Tone, string State, string Detail);

public sealed record ProcessRow(string Name, string Cpu, string Memory, double CpuPercent);

/// <summary>
/// Estado térmico según la regla de alerts.json de ESE sensor (CPU, GPU, punto caliente, NVMe, SATA…),
/// nunca con un límite universal. Alta = a partir del umbral de aviso; Elevada = cerca de él.
/// </summary>
public static class Thermal
{
    public static (string Tone, string State, int Rank) Of(float value, AlertRules.Rule? rule)
    {
        if (rule is null) return ("neutral", "Sin umbral", 0);
        if (value >= rule.Warning) return ("bad", "Alta", 3);
        var margin = rule.Warning >= 80 ? 15 : 10;
        return value >= rule.Warning - margin ? ("warn", "Elevada", 2) : ("good", "Normal", 1);
    }
}

/// <summary>Monitor de temperaturas: una lectura por segundo, gráficas por componente, alertas y throttling.</summary>
public sealed class MonitorViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, List<string>> _panelSensors = []; // color estable por entidad
    private TemperatureMonitor? _monitor;
    private bool _ticking;
    private string _source = "Conectando con los sensores…";
    private bool _limited;
    private string _hint = "";
    private WindowOption _window;
    private Dictionary<string, (string Component, string Name, List<TimePoint> Points)>? _disk;
    private DateTimeOffset _diskLoadedAt;
    private readonly Services.SystemMetrics _metrics = new();
    private readonly Services.ProcessSampler _processes = new();
    private readonly List<TimePoint> _cpuUse = [], _gpuUse = [], _ramUse = [], _cpuMHz = [];
    private int _tickCount;

    public MonitorViewModel()
    {
        Windows =
        [
            new("Últimos 5 minutos", TimeSpan.FromMinutes(5), false),
            new("Últimos 30 minutos", TimeSpan.FromMinutes(30), false),
            new("Última hora", TimeSpan.FromHours(1), false),
            new("Últimas 24 horas (histórico)", TimeSpan.FromHours(24), true),
        ];
        _window = Windows[0];
        UsageWindows =
        [
            new("Último minuto", TimeSpan.FromMinutes(1), false),
            new("Últimos 5 minutos", TimeSpan.FromMinutes(5), false),
            new("Últimos 15 minutos", TimeSpan.FromMinutes(15), false),
            new("Última hora", TimeSpan.FromHours(1), false),
        ];
        _usageWindow = UsageWindows[1];
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<WindowOption> Windows { get; }
    public ObservableCollection<ChartPanel> Panels { get; } = [];
    public ObservableCollection<SensorRow> Sensors { get; } = [];
    public ObservableCollection<StatusItem> Status { get; } = [];
    public ObservableCollection<string> AlertLog { get; } = [];
    public ObservableCollection<ThermalCard> Thermals { get; } = [];
    public ObservableCollection<ProcessRow> Processes { get; } = [];

    // ---- Uso del equipo (Inicio y Rendimiento) ----
    private double? _cpuUsage, _gpuUsage, _cpuTempValue, _gpuTempValue;
    private double _ramPercent;
    private string _cpuMHzText = "—", _ramUsedText = "—", _ramTotalText = "—", _ramAvailableText = "—";
    private string _cpuTempTone = "neutral", _cpuTempState = "Sin datos", _gpuTempTone = "neutral", _gpuTempState = "Sin datos";
    private string _gpuUsageSource = "";
    private WindowOption _usageWindow;

    public double? CpuUsage { get => _cpuUsage; private set => Set(ref _cpuUsage, value); }
    public double? GpuUsage { get => _gpuUsage; private set => Set(ref _gpuUsage, value); }
    public string CpuMHzText { get => _cpuMHzText; private set => Set(ref _cpuMHzText, value); }
    public double RamPercent { get => _ramPercent; private set => Set(ref _ramPercent, value); }
    public string RamUsedText { get => _ramUsedText; private set => Set(ref _ramUsedText, value); }
    public string RamTotalText { get => _ramTotalText; private set => Set(ref _ramTotalText, value); }
    public string RamAvailableText { get => _ramAvailableText; private set => Set(ref _ramAvailableText, value); }
    public double? CpuTempValue { get => _cpuTempValue; private set => Set(ref _cpuTempValue, value); }
    public double? GpuTempValue { get => _gpuTempValue; private set => Set(ref _gpuTempValue, value); }
    /// <summary>Tono (good/warn/bad/neutral) y texto del estado térmico de la CPU y la GPU.</summary>
    public string CpuTempTone { get => _cpuTempTone; private set => Set(ref _cpuTempTone, value); }
    public string CpuTempState { get => _cpuTempState; private set => Set(ref _cpuTempState, value); }
    public string GpuTempTone { get => _gpuTempTone; private set => Set(ref _gpuTempTone, value); }
    public string GpuTempState { get => _gpuTempState; private set => Set(ref _gpuTempState, value); }
    /// <summary>De dónde sale el uso de la GPU (sensor del fabricante o contador de Windows).</summary>
    public string GpuUsageSource { get => _gpuUsageSource; private set => Set(ref _gpuUsageSource, value); }

    public IReadOnlyList<WindowOption> UsageWindows { get; }
    public WindowOption UsageWindow { get => _usageWindow; set { if (Set(ref _usageWindow, value)) RenderUsage(); } }
    public ChartPanel UsageChart { get; } = new(new ChartPanelData("Uso", "%", [], null, null, TimeSpan.FromMinutes(5), DateTimeOffset.Now));
    public ChartPanel FrequencyChart { get; } = new(new ChartPanelData("Frecuencia de la CPU", "MHz", [], null, null, TimeSpan.FromMinutes(5), DateTimeOffset.Now));

    /// <summary>Reglas de alerta en uso (umbrales por componente y sensor).</summary>
    public AlertRules? Rules => _monitor?.Alerts.Rules;

    /// <summary>Se lanza tras cada lectura de sensores.</summary>
    public event Action? Ticked;

    /// <summary>Lista de procesos: solo se calcula mientras la página Rendimiento está abierta.</summary>
    public bool ProcessesActive { get => _processesActive; set { _processesActive = value; _tickCount = 0; } }
    private bool _processesActive;

    public string Source { get => _source; private set => Set(ref _source, value); }

    private string _cpuTemp = "—", _gpuTemp = "—";
    private bool _serviceOk;

    /// <summary>Temperatura más alta de la CPU y de la GPU (tarjetas de Inicio).</summary>
    public string CpuTemp { get => _cpuTemp; private set => Set(ref _cpuTemp, value); }
    public string GpuTemp { get => _gpuTemp; private set => Set(ref _gpuTemp, value); }
    public bool ServiceOk { get => _serviceOk; private set { if (Set(ref _serviceOk, value)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ServiceText))); } }
    public string ServiceText => ServiceOk ? "Servicio activo" : "Servicio no disponible";

    /// <summary>Última lectura (la usan las pruebas de estrés para vigilar temperaturas).</summary>
    public MonitorFrame? Latest { get; private set; }
    public bool Limited { get => _limited; private set => Set(ref _limited, value); }
    public string Hint { get => _hint; private set => Set(ref _hint, value); }

    public WindowOption Window
    {
        get => _window;
        set { if (Set(ref _window, value)) { _disk = null; Render(); } }
    }

    public async Task StartAsync()
    {
        try
        {
            _monitor = await Task.Run(() => new TemperatureMonitor(SensorSources.Connect()));
            Source = _monitor.Source.Description;
        }
        catch (Exception e)
        {
            Source = "No se pudieron leer los sensores: " + e.Message;
        }
        _timer.Start();
        await TickAsync();
    }

    private async Task TickAsync()
    {
        if (_ticking) return;
        _ticking = true;
        try
        {
            var sampleProcesses = ProcessesActive && _tickCount++ % 2 == 0;
            var (usage, procs) = await Task.Run(() => (_metrics.Sample(), sampleProcesses ? _processes.Top(8) : null));
            if (_monitor is null) { ApplyUsage(usage, null, procs); return; }
            var frame = await Task.Run(_monitor.Tick);
            ApplyUsage(usage, frame, procs);
            Latest = frame;
            var cpu = frame.Reading.Sensors.Where(s => s.ComponentKind == ComponentKind.Cpu && s.Kind == SensorKind.Temperature && s.Value is not null).Select(s => s.Value!.Value).DefaultIfEmpty(float.NaN).Max();
            var gpu = frame.Reading.Sensors.Where(s => s.ComponentKind == ComponentKind.Gpu && s.Kind == SensorKind.Temperature && s.Value is not null).Select(s => s.Value!.Value).DefaultIfEmpty(float.NaN).Max();
            CpuTemp = float.IsNaN(cpu) ? "—" : $"{cpu:0} °C";
            GpuTemp = float.IsNaN(gpu) ? "—" : $"{gpu:0} °C";
            CpuTempValue = float.IsNaN(cpu) ? null : cpu;
            GpuTempValue = float.IsNaN(gpu) ? null : gpu;
            (CpuTempTone, CpuTempState) = Worst(frame.Reading.Sensors, ComponentKind.Cpu);
            (GpuTempTone, GpuTempState) = Worst(frame.Reading.Sensors, ComponentKind.Gpu);
            ServiceOk = frame.Reading.Source.Contains("Servicio", StringComparison.Ordinal);
            Limited = !frame.Reading.FullAccess;
            Hint = frame.Reading.Hint ?? "";
            Source = frame.Reading.Source;
            ApplyStatus(frame);
            Render();
            Ticked?.Invoke();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            // El servicio se detuvo: volver a conectar (servicio o lectura local).
            var old = _monitor;
            _monitor = await Task.Run(() => new TemperatureMonitor(SensorSources.Connect()));
            old?.Dispose();
            Source = _monitor.Source.Description;
        }
        finally { _ticking = false; }
    }

    private void ApplyStatus(MonitorFrame frame)
    {
        Status.Clear();
        foreach (var (sensor, sev) in _monitor!.Alerts.Active)
            Status.Add(new StatusItem(sev == FindingSeverity.Critical ? "\uEA39" : "\uE7BA",
                sev == FindingSeverity.Critical ? "Crítico" : "Aviso",
                $"{sensor.Component} · {sensor.Name}: {sensor.Value:0} °C"));
        foreach (var t in frame.Throttling)
            Status.Add(new StatusItem(t.Kind == ThrottleKind.Thermal ? "\uE7BA" : "\uE946",
                t.Kind == ThrottleKind.Thermal ? "Throttling térmico" : "Límite de potencia", $"{t.Component}: {t.Detail}"));
        if (Status.Count == 0)
            Status.Add(new StatusItem("\uE73E", "Correcto", "Sin alertas de temperatura ni throttling."));

        foreach (var e in frame.NewAlerts)
            AlertLog.Insert(0, $"{e.Time.ToLocalTime():HH:mm:ss}  {e.Text}");
        while (AlertLog.Count > 50) AlertLog.RemoveAt(AlertLog.Count - 1);
    }

    /// <summary>Peor estado térmico de los sensores de un componente (cada uno con su propia regla).</summary>
    private (string Tone, string State) Worst(List<SensorSample> sensors, ComponentKind kind)
    {
        var states = sensors.Where(s => s.ComponentKind == kind && s.Kind == SensorKind.Temperature && s.Value is not null)
            .Select(s => Thermal.Of(s.Value!.Value, _monitor!.Alerts.Rules.Find(s))).ToList();
        if (states.Count == 0) return ("neutral", "Sin datos");
        var w = states.MaxBy(s => s.Rank);
        return (w.Tone, w.State);
    }

    private void ApplyUsage(Services.UsageSample u, MonitorFrame? frame, List<Services.ProcessUsage>? procs)
    {
        var now = DateTimeOffset.Now;
        // CPU: contador de Windows (igual que el Administrador de tareas). GPU: sensor del fabricante si existe; si no, motor 3D de Windows.
        var gpuSensor = frame?.Reading.Sensors.FirstOrDefault(s => s.ComponentKind == ComponentKind.Gpu && s.Kind == SensorKind.Load && s.Value is not null)?.Value;
        CpuUsage = u.CpuPercent;
        GpuUsage = gpuSensor ?? u.GpuPercent;
        GpuUsageSource = gpuSensor is not null ? "Sensor de la GPU" : u.GpuPercent is not null ? "Motor 3D (Windows)" : "";
        CpuMHzText = u.CpuMHz is { } mhz ? $"{mhz / 1000:0.00} GHz" : "—";
        RamPercent = u.RamPercent;
        RamUsedText = Gb(u.RamUsed);
        RamTotalText = Gb(u.RamTotal);
        RamAvailableText = Gb(u.RamAvailable);

        Push(_cpuUse, now, CpuUsage);
        Push(_gpuUse, now, GpuUsage);
        Push(_ramUse, now, u.RamTotal == 0 ? null : u.RamPercent);
        Push(_cpuMHz, now, u.CpuMHz);
        RenderUsage();

        if (procs is not null)
        {
            Processes.Clear();
            foreach (var p in procs)
                Processes.Add(new ProcessRow(p.Name, $"{p.CpuPercent:0.0} %", $"{p.MemoryBytes / 1048576.0:N0} MB", p.CpuPercent));
        }

        static string Gb(ulong bytes) => $"{bytes / 1073741824.0:0.0} GB";
        static void Push(List<TimePoint> list, DateTimeOffset t, double? v)
        {
            if (v is { } x) list.Add(new TimePoint(t, (float)x));
            if (list.Count > 3600) list.RemoveRange(0, list.Count - 3600);
        }
    }

    private void RenderUsage()
    {
        var now = DateTimeOffset.Now;
        var from = now - UsageWindow.Span;
        List<TimePoint> Last(List<TimePoint> l) => l.Where(p => p.Time >= from).ToList();
        // Mismo eje (%) para las tres series; la frecuencia va en su propia gráfica (nunca dos ejes Y).
        var series = new List<ChartSeries>();
        if (_cpuUse.Count > 0) series.Add(new ChartSeries("CPU", 0, Last(_cpuUse)));
        if (_gpuUse.Count > 0) series.Add(new ChartSeries("GPU", 1, Last(_gpuUse)));
        if (_ramUse.Count > 0) series.Add(new ChartSeries("RAM", 2, Last(_ramUse)));
        UsageChart.Update(new ChartPanelData("Uso", "%", series, null, null, UsageWindow.Span, now));
        FrequencyChart.Update(new ChartPanelData("Frecuencia de la CPU", "MHz",
            _cpuMHz.Count > 0 ? [new ChartSeries("CPU", 0, Last(_cpuMHz))] : [], null,
            "Frecuencia efectiva media de todos los núcleos (contador de Windows).", UsageWindow.Span, now));
    }

    private void Render()
    {
        if (_monitor is null) return;
        var now = DateTimeOffset.Now;
        var all = _monitor.History.All();
        RenderThermals(all);

        // Tabla (vista alternativa a las gráficas, con todos los sensores)
        Sensors.Clear();
        foreach (var s in all.OrderBy(s => s.Meta.ComponentKind).ThenBy(s => s.Meta.Component).ThenBy(s => s.Meta.Kind).ThenBy(s => s.Meta.Name))
        {
            var u = UnitOf(s.Meta.Kind);
            Sensors.Add(new SensorRow(s.Meta.Component, s.Meta.Name, KindText(s.Meta.Kind),
                Fmt(s.Last, u), Fmt(s.Min, u), Fmt(s.Max, u)));
        }

        if (Window.FromDisk && (_disk is null || now - _diskLoadedAt > TimeSpan.FromMinutes(1)))
        {
            _disk = _monitor.Store.Load(now - Window.Span);
            _diskLoadedAt = now;
        }

        List<TimePoint> PointsOf(string id) =>
            Window.FromDisk && _disk is not null && _disk.TryGetValue(id, out var d) ? d.Points : _monitor.History.Points(id, Window.Span, now);

        // Una gráfica por componente con temperaturas; discos juntos; ventiladores aparte (nunca dos ejes Y).
        var temps = all.Where(s => s.Meta.Kind == SensorKind.Temperature && s.Max is not null).ToList();
        var groups = temps.GroupBy(s => s.Meta.ComponentKind == ComponentKind.Storage ? "Discos" : s.Meta.Component)
            .OrderBy(g => g.First().Meta.ComponentKind).ToList();

        var panels = new List<ChartPanelData>();
        foreach (var g in groups)
        {
            var isDisks = g.Key == "Discos";
            var chosen = Choose(g.Key, g.ToList());
            var series = chosen.Select((s, i) => new ChartSeries(isDisks ? s.Meta.Component : s.Meta.Name, i, PointsOf(s.Meta.Id))).ToList();
            var rule = _monitor.Alerts.Rules.Find(chosen[0].Meta);
            var extra = g.Count() - chosen.Count;
            panels.Add(new ChartPanelData(g.Key, "°C", series, rule?.Warning,
                extra > 0 ? $"Se muestran {chosen.Count} de {g.Count()} sensores; el resto está en la tabla." : null, Window.Span, now));
        }

        var fans = all.Where(s => s.Meta.Kind == SensorKind.Fan && s.Max is > 0).ToList();
        if (fans.Count > 0)
        {
            var chosen = Choose("Ventiladores", fans);
            panels.Add(new ChartPanelData("Ventiladores", "RPM",
                chosen.Select((s, i) => new ChartSeries(s.Meta.Name, i, PointsOf(s.Meta.Id))).ToList(), null,
                fans.Count > chosen.Count ? $"Se muestran {chosen.Count} de {fans.Count} ventiladores; el resto está en la tabla." : null,
                Window.Span, now));
        }

        // Actualizar en sitio para no recrear las gráficas en cada segundo.
        for (int i = 0; i < panels.Count; i++)
        {
            if (i < Panels.Count && Panels[i].Title == panels[i].Title) Panels[i].Update(panels[i]);
            else if (i < Panels.Count) Panels[i] = new ChartPanel(panels[i]);
            else Panels.Add(new ChartPanel(panels[i]));
        }
        while (Panels.Count > panels.Count) Panels.RemoveAt(Panels.Count - 1);
    }

    /// <summary>Tarjetas por componente: temperatura más alta, estado según su regla y umbrales aplicados.</summary>
    private void RenderThermals(List<SensorHistory.Series> all)
    {
        var temps = all.Where(s => s.Meta.Kind == SensorKind.Temperature && s.Last is not null).ToList();
        var cards = temps.GroupBy(s => s.Meta.ComponentKind == ComponentKind.Storage ? "Discos" : s.Meta.Component)
            .OrderBy(g => g.First().Meta.ComponentKind)
            .Select(g =>
            {
                var rated = g.Select(s => (s, rule: _monitor!.Alerts.Rules.Find(s.Meta), st: Thermal.Of(s.Last!.Value, _monitor.Alerts.Rules.Find(s.Meta)))).ToList();
                var hottest = rated.MaxBy(r => r.s.Last!.Value);
                // El peor estado; a igualdad, el sensor más caliente (así el nombre y el umbral mostrados son del mismo sensor).
                var worst = rated.OrderByDescending(r => r.st.Rank).ThenByDescending(r => r.s.Last!.Value).First();
                var kind = g.First().Meta.ComponentKind;
                var icon = kind switch { ComponentKind.Cpu => "\uE950", ComponentKind.Gpu => "\uE7F4", ComponentKind.Storage => "\uEDA2", ComponentKind.Memory => "\uEEA0", _ => "\uE9CA" };
                var where = g.Key == "Discos" ? worst.s.Meta.Component : worst.s.Meta.Name;
                var limits = worst.rule is { } r ? $"Aviso a {r.Warning:0} °C · crítico a {r.Critical:0} °C" : "Sin umbral para este sensor";
                return new ThermalCard(icon, g.Key, $"{worst.s.Last:0} °C", worst.st.Tone, worst.st.State, $"{where} · {limits}");
            }).ToList();

        for (int i = 0; i < cards.Count; i++)
        {
            if (i < Thermals.Count) { if (Thermals[i] != cards[i]) Thermals[i] = cards[i]; }
            else Thermals.Add(cards[i]);
        }
        while (Thermals.Count > cards.Count) Thermals.RemoveAt(Thermals.Count - 1);
    }

    /// <summary>
    /// Elige hasta 4 sensores por gráfica (paquete/Tctl primero, luego los más calientes) y los fija
    /// la primera vez, para que cada sensor conserve siempre su color.
    /// </summary>
    private List<SensorHistory.Series> Choose(string key, List<SensorHistory.Series> candidates)
    {
        if (!_panelSensors.TryGetValue(key, out var ids) || ids.Count < Math.Min(ChartTheme.MaxSeries, candidates.Count))
        {
            ids = candidates
                .OrderByDescending(s => s.Meta.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) || s.Meta.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(s => s.Max)
                .Take(ChartTheme.MaxSeries)
                .Select(s => s.Meta.Id)
                .ToList();
            _panelSensors[key] = ids;
        }
        return ids.Select(id => candidates.FirstOrDefault(c => c.Meta.Id == id)).OfType<SensorHistory.Series>().ToList();
    }

    private static string UnitOf(SensorKind k) => k switch
    {
        SensorKind.Temperature => "°C",
        SensorKind.Fan => "RPM",
        SensorKind.Load => "%",
        SensorKind.Power => "W",
        _ => "",
    };

    private static string KindText(SensorKind k) => k switch
    {
        SensorKind.Temperature => "Temperatura",
        SensorKind.Fan => "Ventilador",
        SensorKind.Load => "Carga",
        SensorKind.Power => "Consumo",
        _ => "",
    };

    private static string Fmt(float? v, string unit) => v is { } x ? $"{x:0.#} {unit}" : "—";

    public void Dispose()
    {
        _timer.Stop();
        _monitor?.Dispose();
        _metrics.Dispose();
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
