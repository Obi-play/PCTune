using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using PCTune.Core.Monitoring;
using PCTune.Core.Stress;

namespace PCTune.App.ViewModels;

public sealed record DurationOption(string Label, TimeSpan Span)
{
    public override string ToString() => Label;
}

public sealed record StressTestRow(string Name, string Kind, string Status, string Signature, string Notes,
    ICommand? RunCommand, ICommand? LocateCommand, ICommand? HomepageCommand);

public sealed record StressResultRow(string Icon, string Title, string When, string Outcome, string Summary, string Details, string Tone = "neutral");

/// <summary>Grupo de pruebas de un componente (CPU, GPU, RAM, almacenamiento).</summary>
public sealed record StressCategory(string Icon, string Title, string Description, IReadOnlyList<StressTestRow> Tests);

public sealed record ComparisonRow(string Score, string Before, string After, string Delta);

/// <summary>Pruebas de estrés y benchmarks con corte por temperatura, resultados guardados y comparación antes/después.</summary>
public sealed class StressViewModel : INotifyPropertyChanged
{
    private readonly MonitorViewModel _monitor;
    private readonly StressCatalog _catalog = StressCatalog.LoadDefault();
    private readonly ToolLocator _locator = new();
    private readonly StressResultStore _store = new();
    private CancellationTokenSource? _cts;
    private string _status = "Elige una prueba. Antes de empezar se mostrará un aviso.";
    private bool _isBusy;
    private bool _benchDisk;
    private bool _benchGpu = true;

    public StressViewModel(MonitorViewModel monitor)
    {
        _monitor = monitor;
        Durations = [new("1 minuto", TimeSpan.FromMinutes(1)), new("5 minutos", TimeSpan.FromMinutes(5)), new("15 minutos", TimeSpan.FromMinutes(15)),
                     new("30 minutos", TimeSpan.FromMinutes(30)), new("1 hora", TimeSpan.FromHours(1))];
        Duration = Durations[2];
        Labels = ["Antes de aplicar un perfil", "Después de aplicar un perfil", "Sin etiqueta"];
        Label = Labels[0];
        CancelCommand = new RelayCommand(() => { _cts?.Cancel(); return Task.CompletedTask; }, () => IsBusy);
        BenchmarkCommand = new RelayCommand(BenchmarkAsync, () => !IsBusy);
        RefreshTests();
        RefreshResults();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<DurationOption> Durations { get; }
    public DurationOption Duration { get; set; }
    public IReadOnlyList<string> Labels { get; }
    public string Label { get; set; }
    public bool BenchDisk { get => _benchDisk; set => Set(ref _benchDisk, value); }
    public bool BenchGpu { get => _benchGpu; set => Set(ref _benchGpu, value); }
    public ICommand CancelCommand { get; }
    public ICommand BenchmarkCommand { get; }
    public ObservableCollection<StressTestRow> Tests { get; } = [];
    public ObservableCollection<StressCategory> Categories { get; } = [];

    private double _progress;
    private string _running = "", _elapsedText = "", _liveTemps = "";
    /// <summary>Progreso real de la prueba en curso: tiempo transcurrido / duración planificada.</summary>
    public double ProgressValue { get => _progress; private set => Set(ref _progress, value); }
    public string Running { get => _running; private set => Set(ref _running, value); }
    public string ElapsedText { get => _elapsedText; private set => Set(ref _elapsedText, value); }
    public string LiveTemps { get => _liveTemps; private set => Set(ref _liveTemps, value); }
    public ObservableCollection<StressResultRow> Results { get; } = [];
    public ObservableCollection<ComparisonRow> Comparison { get; } = [];
    public string Cutoffs => $"Corte automático: CPU {_catalog.Cutoffs.Cpu:0} °C · GPU {_catalog.Cutoffs.Gpu:0} °C (punto caliente/memoria {_catalog.Cutoffs.GpuHotspot:0} °C) · discos {_catalog.Cutoffs.Storage:0} °C";

    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) { CommandManager.InvalidateRequerySuggested(); ProgressValue = 0; ElapsedText = value ? "Preparando…" : ""; LiveTemps = ""; Running = value ? "Preparando la prueba" : ""; } } }

    private void RefreshTests()
    {
        var rows = new List<StressTestRow>
        {
            new("Estrés de CPU (PCTune)", "CPU", "Integrada: no hay que instalar nada", "—",
                "Carga todos los núcleos y comprueba cada cálculo: un resultado distinto indica inestabilidad.",
                new RelayCommand(() => RunAsync(new CpuStressWorkload(), "Estrés de CPU (PCTune)", StressKind.Cpu, Duration.Span), () => !IsBusy), null, null),
        };
        foreach (var tool in _catalog.Tools)
        {
            var exe = tool.Bootable ? null : _locator.Find(tool);
            var sig = exe is null ? "—" : SignatureVerifier.Check(exe).Text;
            var status = tool.Bootable ? "Se arranca desde un USB (fuera de Windows)" : exe ?? "No encontrado";
            rows.Add(new StressTestRow(tool.Name, KindText(tool.Kind), status, sig, tool.Notes,
                exe is null ? null : new RelayCommand(() => RunToolAsync(tool, exe), () => !IsBusy),
                tool.Bootable ? null : new RelayCommand(() => { Locate(tool); return Task.CompletedTask; }, () => !IsBusy),
                new RelayCommand(() => { Open(tool.Homepage); return Task.CompletedTask; })));
        }
        Reset(Tests, rows);
        Reset(Categories,
        [
            new("\uE950", "Procesador", "Estabilidad de la CPU con cálculo verificado. Si falla, revisa los ajustes de BIOS (XMP/EXPO, límites de potencia).", rows.Where(r => r.Kind == "CPU").ToList()),
            new("\uE7F4", "Tarjeta gráfica", "Carga extrema de la GPU vigilando temperatura y punto caliente.", rows.Where(r => r.Kind == "GPU").ToList()),
            new("\uE964", "Memoria RAM", "Detecta errores de memoria (habituales tras activar XMP/EXPO).", rows.Where(r => r.Kind == "RAM").ToList()),
            new("\uEDA2", "Almacenamiento", "Velocidad y estabilidad de los discos. Para la salud SMART, ve a Salud.", rows.Where(r => r.Kind == "Disco").ToList()),
        ]);
    }

    private void Locate(StressTool tool)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Localizar {tool.Name}",
            Filter = $"{tool.Name}|{string.Join(";", tool.ExeNames)}",
        };
        if (dlg.ShowDialog() != true) return;
        if (!_locator.Remember(tool, dlg.FileName))
            MessageBox.Show($"El archivo debe llamarse {string.Join(" o ", tool.ExeNames)}.", "PCTune", MessageBoxButton.OK, MessageBoxImage.Warning);
        RefreshTests();
    }

    private Task RunToolAsync(StressTool tool, string exe)
    {
        var sig = SignatureVerifier.Check(exe);
        if (!sig.Valid)
        {
            var ask = $"{tool.Name}: {sig.Text}.\n\n{exe}\n\nEjecútala solo si la descargaste de su web oficial ({tool.Homepage}). ¿Continuar?";
            if (MessageBox.Show(ask, "Herramienta sin firma válida", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return Task.CompletedTask;
        }
        return RunAsync(new ExternalToolWorkload(tool, exe, Duration.Span), tool.Name, tool.Kind, Duration.Span);
    }

    private bool Confirm(string name, StressKind kind, TimeSpan duration)
    {
        if (StressRunner.MissingSensor(kind, _monitor.Latest) is { } missing)
        {
            MessageBox.Show(missing, "No se puede vigilar la temperatura", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        var text = $"Vas a ejecutar «{name}» durante {Format(duration)}.\n\n" +
                   "Carga el componente al 100 %: subirán la temperatura, el ruido y el consumo.\n" +
                   "• Guarda tu trabajo y cierra lo que no necesites.\n" +
                   "• Si es un portátil, enchúfalo.\n" +
                   $"• {Cutoffs}.\n" +
                   "• Puedes cancelar en cualquier momento.\n\n¿Empezar?";
        return MessageBox.Show(text, "Antes de la prueba", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private async Task RunAsync(IStressWorkload workload, string name, StressKind kind, TimeSpan duration)
    {
        if (!Confirm(name, kind, duration)) return;
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            var runner = new StressRunner(() => _monitor.Latest, _catalog.Cutoffs);
            var result = await runner.RunAsync(workload, duration, Progress(), _cts.Token);
            _store.Add(result);
            Status = $"{OutcomeText(result.Outcome)}: {result.Summary}";
            RefreshResults();
        }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    /// <summary>Benchmark para comparar antes y después de un perfil: CPU (30 s) y, si se eligen, disco y GPU (FurMark, 60 s).</summary>
    private async Task BenchmarkAsync()
    {
        string? folder = null;
        if (BenchDisk)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Carpeta para el archivo temporal del benchmark de disco (1 GB, se borra al terminar)" };
            if (dlg.ShowDialog() != true) return;
            folder = dlg.FolderName;
        }
        var furmark = _catalog.Tools.FirstOrDefault(t => t.Id == "furmark");
        var furmarkExe = BenchGpu && furmark is not null ? _locator.Find(furmark) : null;

        var total = TimeSpan.FromSeconds(30 + (folder is null ? 0 : 60) + (furmarkExe is null ? 0 : 60));
        if (!Confirm("Benchmark", StressKind.Cpu, total)) return;

        IsBusy = true;
        _cts = new CancellationTokenSource();
        var label = Label.StartsWith("Antes", StringComparison.Ordinal) ? "antes" : Label.StartsWith("Después", StringComparison.Ordinal) ? "después" : "";
        try
        {
            var runner = new StressRunner(() => _monitor.Latest, _catalog.Cutoffs);
            var merged = new StressResult { Test = "Benchmark", Kind = StressKind.Cpu, IsBenchmark = true, Label = label, Planned = total };
            var parts = new List<StressResult>
            {
                await runner.RunAsync(new CpuStressWorkload(benchmark: true, singleThreadPart: TimeSpan.FromSeconds(10)), TimeSpan.FromSeconds(30), Progress(), _cts.Token, true, label),
            };
            if (folder is not null && !_cts.IsCancellationRequested)
                parts.Add(await runner.RunAsync(new DiskBenchmarkWorkload(folder), TimeSpan.FromSeconds(120), Progress(), _cts.Token, true, label));
            if (furmarkExe is not null && !_cts.IsCancellationRequested)
                parts.Add(await runner.RunAsync(new ExternalToolWorkload(furmark!, furmarkExe, TimeSpan.FromSeconds(60)), TimeSpan.FromSeconds(60), Progress(), _cts.Token, true, label));

            foreach (var p in parts)
            {
                foreach (var (k, v) in p.Scores) { merged.Scores[k] = v; merged.ScoreUnits[k] = p.ScoreUnits.GetValueOrDefault(k, ""); }
                merged.Peaks.AddRange(p.Peaks);
                merged.Throttled |= p.Throttled;
                merged.ThrottleDetails.AddRange(p.ThrottleDetails);
                merged.Errors += p.Errors;
                merged.WheaEvents += p.WheaEvents;
                merged.Duration += p.Duration;
            }
            merged.Peaks = merged.Peaks.GroupBy(p => (p.Component, p.Sensor)).Select(g => g.MaxBy(p => p.Celsius)!).OrderByDescending(p => p.Celsius).ToList();
            var worst = parts.FirstOrDefault(p => p.Outcome is not StressOutcome.Stable) ?? parts[^1];
            (merged.Outcome, merged.Summary) = (worst.Outcome, worst.Summary);
            _store.Add(merged);
            Status = $"{OutcomeText(merged.Outcome)}: " + string.Join(" · ", merged.Scores.Select(s => $"{s.Key} {s.Value:N1} {merged.ScoreUnits[s.Key]}"));
            RefreshResults();
        }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private IProgress<StressProgress> Progress() => new Progress<StressProgress>(p =>
    {
        Status = $"{p.Status}: {Format(p.Elapsed)} de {Format(p.Planned)}" +
                 (p.CpuTemp is { } c ? $" · CPU {c:0} °C" : "") + (p.GpuTemp is { } g ? $" · GPU {g:0} °C" : "") + "  (Cancelar para detener)";
        Running = p.Status;
        ProgressValue = p.Planned > TimeSpan.Zero ? Math.Clamp(p.Elapsed / p.Planned * 100, 0, 100) : 0;
        ElapsedText = $"{Format(p.Elapsed)} de {Format(p.Planned)}";
        LiveTemps = string.Join(" · ", new[] { p.CpuTemp is { } t1 ? $"CPU {t1:0} °C" : null, p.GpuTemp is { } t2 ? $"GPU {t2:0} °C" : null }.OfType<string>());
    });

    private void RefreshResults()
    {
        var all = _store.Load();
        Reset(Results, all.Take(30).Select(r => new StressResultRow(
            r.Outcome switch { StressOutcome.Stable => "\uE73E", StressOutcome.Unstable or StressOutcome.StoppedByTemperature => "\uE7BA", _ => "\uE946" },
            r.Test + (r.Label.Length > 0 ? $" ({r.Label})" : ""),
            r.Start.LocalDateTime.ToString("g", CultureInfo.CurrentCulture),
            OutcomeText(r.Outcome),
            r.Summary,
            Details(r),
            r.Outcome switch
            {
                StressOutcome.Stable => "good",
                StressOutcome.Unstable or StressOutcome.Error => "bad",
                StressOutcome.StoppedByTemperature or StressOutcome.Inconclusive => "warn",
                _ => "neutral",
            })));

        var before = all.FirstOrDefault(r => r.IsBenchmark && r.Label == "antes");
        var after = all.FirstOrDefault(r => r.IsBenchmark && r.Label == "después");
        Reset(Comparison, before is null || after is null ? [] : BenchmarkComparer.Compare(before, after).Select(c => new ComparisonRow(
            c.Score, $"{c.Before:N1} {c.Unit}", $"{c.After:N1} {c.Unit}", $"{(c.DeltaPercent >= 0 ? "+" : "")}{c.DeltaPercent:0.0} %")));
    }

    private static string Details(StressResult r)
    {
        var parts = new List<string> { $"Duración {Format(r.Duration)}" };
        if (r.Peaks.Count > 0) parts.Add("Máximas: " + string.Join(", ", r.Peaks.Take(3).Select(p => $"{p.Component} {p.Sensor} {p.Celsius:0} °C")));
        else if (!r.SensorsAvailable) parts.Add("Sin sensores de temperatura");
        if (r.Throttled) parts.Add("Throttling térmico");
        if (r.Errors > 0) parts.Add($"{r.Errors} error(es) de cálculo");
        if (r.WheaEvents > 0) parts.Add($"{r.WheaEvents} error(es) WHEA");
        if (r.Scores.Count > 0) parts.Add(string.Join(" · ", r.Scores.Select(s => $"{s.Key}: {s.Value:N1} {r.ScoreUnits.GetValueOrDefault(s.Key, "")}")));
        return string.Join(" · ", parts);
    }

    private static string OutcomeText(StressOutcome o) => o switch
    {
        StressOutcome.Stable => "Estable",
        StressOutcome.Unstable => "Inestable",
        StressOutcome.StoppedByTemperature => "Cortada por temperatura",
        StressOutcome.Cancelled => "Cancelada",
        StressOutcome.ToolClosed => "Herramienta cerrada",
        StressOutcome.Inconclusive => "Sin cortes (revisar la herramienta)",
        StressOutcome.Error => "Error",
        _ => "En curso",
    };

    private static string KindText(StressKind k) => k switch { StressKind.Cpu => "CPU", StressKind.Gpu => "GPU", StressKind.Ram => "RAM", _ => "Disco" };

    private static string Format(TimeSpan t) => t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s" : $"{t.Seconds} s";

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static void Reset<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
