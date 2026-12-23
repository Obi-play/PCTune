using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using PCTune.Core.Health;
using PCTune.Core.Models;
using PCTune.Core.Reporting;

namespace PCTune.App.ViewModels;

public sealed record DiskHealthRow(string Name, string Type, string Status, string Wear, string Spare, string Hours,
    string Temperature, string Reallocated, string Pending, string Errors, string Crc, string Written, string Tone = "neutral");

public sealed record BatteryRow(string Name, string Capacity, string Health, string Cycles);

public sealed record EventRow(string Icon, string Title, string Count, string Last, string Sample, string Recommendation);

public sealed record HealthFindingItem(string Icon, string Subject, string Title, string Detail, string Recommendation, string Tone = "info");

public sealed class HealthViewModel : INotifyPropertyChanged
{
    private readonly HealthScanner _scanner = new();
    private string _status = "Sin escanear";
    private string _source = "";
    private bool _isBusy;

    public HealthViewModel()
    {
        ScanCommand = new RelayCommand(ScanAsync, () => !IsBusy);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand ScanCommand { get; }
    public ObservableCollection<DiskHealthRow> Disks { get; } = [];
    public ObservableCollection<BatteryRow> Batteries { get; } = [];
    public ObservableCollection<EventRow> Events { get; } = [];
    public ObservableCollection<HealthFindingItem> Findings { get; } = [];
    public ObservableCollection<ScanIssue> Issues { get; } = [];

    public string Status { get => _status; private set => Set(ref _status, value); }

    private string _summary = "Analizando…";
    /// <summary>Resumen para la tarjeta de Inicio.</summary>
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public string Source { get => _source; private set => Set(ref _source, value); }
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }

    private async Task ScanAsync()
    {
        IsBusy = true;
        try
        {
            var r = await _scanner.ScanAsync(new Progress<string>(s => Status = s));
            Apply(r);
            Status = $"Escaneo a las {r.ScannedAt:HH:mm:ss}.";
        }
        catch (Exception e)
        {
            Status = "Error en el escaneo: " + e.Message;
        }
        finally { IsBusy = false; }
    }

    private void Apply(HealthReport r)
    {
        Source = $"Discos: {r.DiskSource}";
        Reset(Disks, r.Disks.Select(d => new DiskHealthRow(
            d.Name,
            $"{ReportSections.Text(d.Bus)} {ReportSections.Text(d.Media)}",
            d.PredictFailure == true ? "Predice fallo" : ReportSections.Text(d.WindowsHealth),
            V(d.WearPercent, " %"),
            V(d.AvailableSparePercent, " %"),
            d.PowerOnHours is { } h ? h.ToString("N0", CultureInfo.CurrentCulture) : "—",
            V(d.TemperatureC, " °C"),
            V(d.Reallocated),
            V(d.Pending),
            V<ulong>(d.Uncorrectable is null && d.MediaErrors is null ? null : (d.Uncorrectable ?? 0) + (d.MediaErrors ?? 0)),
            V(d.CrcErrors),
            d.TerabytesWrittenTimes100 is { } tb ? $"{tb / 100.0:0.00} TB" : "—",
            d.PredictFailure == true || d.WindowsHealth == DiskHealth.Unhealthy ? "bad"
                : d.WindowsHealth == DiskHealth.Warning || d.Reallocated > 0 || d.Pending > 0 ? "warn"
                : d.WindowsHealth == DiskHealth.Healthy ? "good" : "neutral")));

        Reset(Batteries, r.Batteries.Select(b => new BatteryRow(
            b.Name,
            $"{b.FullChargeCapacityMWh / 1000.0:0.#} Wh de {b.DesignedCapacityMWh / 1000.0:0.#} Wh",
            b.HealthPercent is { } p ? $"{p:0} %" : "—",
            V(b.CycleCount))));

        Reset(Events, r.Events.Select(e => new EventRow(Icon(e.Severity), e.Title, e.Count.ToString(CultureInfo.CurrentCulture),
            e.Last.ToString("g", CultureInfo.CurrentCulture), e.Sample, e.Recommendation)));

        Reset(Findings, r.Findings.Select(f => new HealthFindingItem(Icon(f.Severity), f.Subject, f.Title, f.Detail, f.Recommendation, Tone(f.Severity))));
        Reset(Issues, r.Issues);
        WarningCount = r.Findings.Count(f => f.Severity == FindingSeverity.Warning);
        CriticalCount = r.Findings.Count(f => f.Severity == FindingSeverity.Critical);
        EventCount = r.Events.Sum(e => e.Count);
        var warnings = WarningCount + CriticalCount;
        Summary = warnings == 0 ? "Sin problemas" : $"{warnings} aviso(s)";
        Scanned = true;
    }

    private int _warningCount, _criticalCount, _eventCount;
    private bool _scanned;
    /// <summary>Hallazgos de salud por gravedad (tarjeta de Inicio y resumen de Salud).</summary>
    public int WarningCount { get => _warningCount; private set => Set(ref _warningCount, value); }
    public int CriticalCount { get => _criticalCount; private set => Set(ref _criticalCount, value); }
    /// <summary>Errores registrados por Windows en el visor de eventos (30 días).</summary>
    public int EventCount { get => _eventCount; private set => Set(ref _eventCount, value); }
    public bool Scanned { get => _scanned; private set => Set(ref _scanned, value); }

    internal static string Tone(FindingSeverity s) => s switch
    {
        FindingSeverity.Critical => "bad",
        FindingSeverity.Warning => "warn",
        _ => "info",
    };

    private static string Icon(FindingSeverity s) => s switch
    {
        FindingSeverity.Critical => "\uEA39",
        FindingSeverity.Warning => "\uE7BA",
        _ => "\uE946",
    };

    private static string V<T>(T? v, string unit = "") where T : struct => v is null ? "—" : $"{v}{unit}";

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
