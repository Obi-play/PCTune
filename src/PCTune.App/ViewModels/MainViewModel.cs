using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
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
        Profiles = new ProfilesViewModel(() => _report);
        Stress = new StressViewModel(Monitor);
        DriversTools = new DriversViewModel(() => _report, () => Profiles.ReloadHistory());
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand ScanCommand { get; }
    public ICommand ExportCommand { get; }

    public TopologyViewModel Topology { get; } = new();

    private int _page;
    /// <summary>Página seleccionada en la navegación lateral.</summary>
    public int Page { get => _page; set => Set(ref _page, value); }

    /// <summary>Accesos rápidos de Inicio: el parámetro es el índice de la página.</summary>
    public ICommand NavigateCommand => new NavCommand(i => Page = i);

    public string Version => "Versión " + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "");

    public string FindingsCount => Findings.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public MonitorViewModel Monitor { get; } = new();

    public HealthViewModel Health { get; } = new();

    public ProfilesViewModel Profiles { get; }

    public StressViewModel Stress { get; }

    public DriversViewModel DriversTools { get; }

    public ObservableCollection<ReportGroup> Groups { get; } = [];
    public ObservableCollection<FindingItem> Findings { get; } = [];
    public ObservableCollection<ScanIssue> Issues { get; } = [];
    public ObservableCollection<ProblemDevice> ProblemDevices { get; } = [];
    public ICollectionView DriversView { get; }

    public ReportGroup? Summary { get => _summary; private set => Set(ref _summary, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }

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
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FindingsCount)));
        Reset(ProblemDevices, r.ProblemDevices);
        Reset(_drivers, r.Drivers);
        _ = Profiles.RefreshAsync(); // la vista previa usa CPU, RAM y firmware detectados
        _ = DriversTools.RefreshAsync();
    }

    private async Task ExportAsync()
    {
        if (_report is null) return;
        var dlg = new SaveFileDialog
        {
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
