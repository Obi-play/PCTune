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
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<WindowOption> Windows { get; }
    public ObservableCollection<ChartPanel> Panels { get; } = [];
    public ObservableCollection<SensorRow> Sensors { get; } = [];
    public ObservableCollection<StatusItem> Status { get; } = [];
    public ObservableCollection<string> AlertLog { get; } = [];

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
            _timer.Start();
            await TickAsync();
        }
        catch (Exception e)
        {
            Source = "No se pudieron leer los sensores: " + e.Message;
        }
    }

    private async Task TickAsync()
    {
        if (_monitor is null || _ticking) return;
        _ticking = true;
        try
        {
            var frame = await Task.Run(_monitor.Tick);
            Latest = frame;
            var cpu = frame.Reading.Sensors.Where(s => s.ComponentKind == ComponentKind.Cpu && s.Kind == SensorKind.Temperature && s.Value is not null).Select(s => s.Value!.Value).DefaultIfEmpty(float.NaN).Max();
            var gpu = frame.Reading.Sensors.Where(s => s.ComponentKind == ComponentKind.Gpu && s.Kind == SensorKind.Temperature && s.Value is not null).Select(s => s.Value!.Value).DefaultIfEmpty(float.NaN).Max();
            CpuTemp = float.IsNaN(cpu) ? "—" : $"{cpu:0} °C";
            GpuTemp = float.IsNaN(gpu) ? "—" : $"{gpu:0} °C";
            ServiceOk = frame.Reading.Source.Contains("Servicio", StringComparison.Ordinal);
            Limited = !frame.Reading.FullAccess;
            Hint = frame.Reading.Hint ?? "";
            Source = frame.Reading.Source;
            ApplyStatus(frame);
            Render();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            // El servicio se detuvo: volver a conectar (servicio o lectura local).
            var old = _monitor;
            _monitor = await Task.Run(() => new TemperatureMonitor(SensorSources.Connect()));
            old.Dispose();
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

    private void Render()
    {
        if (_monitor is null) return;
        var now = DateTimeOffset.Now;
        var all = _monitor.History.All();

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
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
