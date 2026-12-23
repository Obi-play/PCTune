using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using PCTune.App.Services;
using PCTune.Core.Models;
using PCTune.Core.Reporting;
using PCTune.Core.Scanning;

namespace PCTune.App.ViewModels;

public sealed record FindingItem(string Icon, string Title, string Detail);

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly HardwareScanner _scanner = new();
    private readonly ObservableCollection<DriverInfo> _drivers = [];
    private HardwareReport? _report;
    private ReportGroup? _summary;
    private string _status = "Listo";
    private bool _isBusy;
    private string _driverFilter = "";
    private bool _onlyUnsigned;

    public MainViewModel()
    {
        DriversView = CollectionViewSource.GetDefaultView(_drivers);
        DriversView.Filter = FilterDriver;
        ScanCommand = new RelayCommand(ScanAsync, () => !IsBusy);
        ExportCommand = new RelayCommand(ExportAsync, () => !IsBusy && _report is not null);
        NavigateCommand = new NavCommand(i => Page = i);
        OpenDataFolderCommand = new RelayCommand(() => { Directory.CreateDirectory(AppSettings.DataFolder); Open(AppSettings.DataFolder); return Task.CompletedTask; });
        OpenRepositoryCommand = new RelayCommand(() => { Open("https://github.com/Obi-play/PCTune"); return Task.CompletedTask; });
        OpenProtectionCommand = new RelayCommand(() => { Open("SystemPropertiesProtection"); return Task.CompletedTask; });
        AboutCommand = new RelayCommand(() => { new AboutWindow { Owner = Application.Current.MainWindow }.ShowDialog(); return Task.CompletedTask; });
        Profiles = new ProfilesViewModel(() => _report);
        Optimizations = new OptimizationsViewModel(Profiles);
        Stress = new StressViewModel(Monitor);
        DriversTools = new DriversViewModel(() => _report, () => Profiles.ReloadHistory());
        Health.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(HealthViewModel.Scanned) or nameof(HealthViewModel.Summary)) RefreshReview(); };
        Monitor.Ticked += () => HomeData.UpdateTemperatures(Components, Monitor.Latest, Monitor.Rules);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand ScanCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand NavigateCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    public ICommand OpenRepositoryCommand { get; }
    public ICommand OpenProtectionCommand { get; }
    public ICommand AboutCommand { get; }

    public TopologyViewModel Topology { get; } = new();
    public MonitorViewModel Monitor { get; } = new();
    public HealthViewModel Health { get; } = new();
    public ProfilesViewModel Profiles { get; }
    public OptimizationsViewModel Optimizations { get; }
    public StressViewModel Stress { get; }
    public DriversViewModel DriversTools { get; }
    public AppSettings Settings => AppSettings.Current;

    private int _page;
    /// <summary>Página seleccionada en la barra lateral (ver <see cref="Pages"/>).</summary>
    public int Page
    {
        get => _page;
        set
        {
            if (!Set(ref _page, value)) return;
            Monitor.ProcessesActive = value == Pages.Rendimiento;
            // Al abrir una sección con ajustes de Windows se vuelve a leer su estado real.
            if (value == Pages.Optimizaciones) _ = Optimizations.RefreshAsync();
            if (value == Pages.Perfiles) _ = Profiles.RefreshAsync();
        }
    }

    public string Version => "Versión " + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "");
    public string FindingsCount => Findings.Count.ToString(CultureInfo.CurrentCulture);

    public ObservableCollection<ReportGroup> Groups { get; } = [];
    public ObservableCollection<FindingItem> Findings { get; } = [];
    public ObservableCollection<ScanIssue> Issues { get; } = [];
    public ObservableCollection<ProblemDevice> ProblemDevices { get; } = [];
    public ObservableCollection<SystemTile> Tiles { get; } = [];
    public ObservableCollection<ReviewItem> Review { get; } = [];
    public ObservableCollection<ComponentCard> Components { get; } = [];
    public ICollectionView DriversView { get; }

    public ReportGroup? Summary { get => _summary; private set => Set(ref _summary, value); }
    public string Status { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HeaderText)); } }
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) { CommandManager.InvalidateRequerySuggested(); Raise(nameof(HeaderText)); } } }

    /// <summary>Subtítulo de Inicio: progreso del escaneo o fecha y hora del último.</summary>
    public string HeaderText => IsBusy || _report is null ? Status
        : $"Último escaneo: {_report.ScannedAt.LocalDateTime.ToString("dddd d 'de' MMMM, HH:mm", CultureInfo.CurrentCulture)}";

    public string CpuName => _report?.Cpus.FirstOrDefault()?.Name ?? "Detectando…";
    public string GpuName => _report?.Gpus.FirstOrDefault(g => g.Vendor != GpuVendor.Microsoft)?.Name ?? _report?.Gpus.FirstOrDefault()?.Name ?? "Detectando…";

    // ---- Salud del sistema (tarjeta de Inicio): escaneo de hardware + salud de discos y eventos ----
    private int _warningCount, _problemCount;
    private string _healthState = "Analizando…", _healthTone = "neutral";
    public int WarningCount { get => _warningCount; private set => Set(ref _warningCount, value); }
    public int ProblemCount { get => _problemCount; private set => Set(ref _problemCount, value); }
    public string HealthState { get => _healthState; private set => Set(ref _healthState, value); }
    public string HealthTone { get => _healthTone; private set => Set(ref _healthTone, value); }

    public string DriverFilter
    {
        get => _driverFilter;
        set { if (Set(ref _driverFilter, value)) DriversView.Refresh(); }
    }

    public bool OnlyUnsigned
    {
        get => _onlyUnsigned;
        set { if (Set(ref _onlyUnsigned, value)) DriversView.Refresh(); }
    }

    private async Task ScanAsync()
    {
        IsBusy = true;
        try
        {
            var progress = new Progress<string>(s => Status = s);
            var report = await _scanner.ScanAsync(progress);
            Apply(report);
            var warnings = report.Findings.Count(f => f.Severity >= FindingSeverity.Warning);
            Status = $"Escaneo completado a las {report.ScannedAt:HH:mm:ss} · {report.Drivers.Count} drivers · {warnings} aviso(s)";
        }
        catch (Exception e)
        {
            Status = "Error en el escaneo: " + e.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Apply(HardwareReport r)
    {
        _report = r;
        Summary = ReportSections.Summary(r);
        Reset(Groups, ReportSections.Details(r));
        Reset(Findings, r.Findings.Select(f => new FindingItem(
            // Glifos de Segoe Fluent Icons / MDL2: Error, Warning, Info
            f.Severity switch { FindingSeverity.Critical => "\uEA39", FindingSeverity.Warning => "\uE7BA", _ => "\uE946" }, f.Title, f.Detail)));
        Reset(Issues, r.Issues);
        Reset(ProblemDevices, r.ProblemDevices);
        Reset(_drivers, r.Drivers);
        Reset(Tiles, HomeData.Tiles(r));
        Reset(Components, HomeData.Components(r));
        HomeData.UpdateTemperatures(Components, Monitor.Latest, Monitor.Rules);
        Raise(nameof(FindingsCount));
        Raise(nameof(CpuName));
        Raise(nameof(GpuName));
        RefreshReview();
        _ = Profiles.RefreshAsync(); // la vista previa usa CPU, RAM y firmware detectados
        _ = DriversTools.RefreshAsync();
    }

    private void RefreshReview()
    {
        Reset(Review, HomeData.Review(_report, Health.Findings, p => Page = p));
        var scanWarnings = _report?.Findings.Count(f => f.Severity == FindingSeverity.Warning) ?? 0;
        var scanCritical = _report?.Findings.Count(f => f.Severity == FindingSeverity.Critical) ?? 0;
        WarningCount = scanWarnings + Health.WarningCount;
        ProblemCount = scanCritical + Health.CriticalCount + (_report?.ProblemDevices.Count ?? 0);
        (HealthState, HealthTone) = _report is null || !Health.Scanned ? ("Analizando…", "neutral")
            : ProblemCount > 0 ? ("Requiere atención", "bad")
            : WarningCount > 0 ? ("Revisar avisos", "warn")
            : ("Correcto", "good");
    }

    private async Task ExportAsync()
    {
        if (_report is null) return;
        var dlg = new SaveFileDialog
        {
            Title = "Guardar el informe",
            Filter = "Informe JSON (*.json)|*.json",
            FileName = $"pctune-{_report.MachineName}-{_report.ScannedAt:yyyyMMdd-HHmm}.json",
        };
        if (dlg.ShowDialog() != true) return;
        await File.WriteAllTextAsync(dlg.FileName, ReportSerializer.ToJson(_report));
        Status = "Informe guardado en " + dlg.FileName;
    }

    private bool FilterDriver(object o)
    {
        if (o is not DriverInfo d) return false;
        if (OnlyUnsigned && (d.IsSigned || d.InfName is null)) return false;
        if (string.IsNullOrWhiteSpace(DriverFilter)) return true;
        var q = DriverFilter.Trim();
        return Contains(d.DeviceName) || Contains(d.DeviceClass) || Contains(d.Provider) || Contains(d.Manufacturer) || Contains(d.HardwareId) || Contains(d.InfName);
        bool Contains(string? s) => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
    }

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show($"No se pudo abrir {target}: {e.Message}", "PC Tune", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void Reset<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
