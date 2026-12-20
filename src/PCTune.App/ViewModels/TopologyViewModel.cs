using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using PCTune.Core.Models;
using PCTune.Core.Topology;

namespace PCTune.App.ViewModels;

public sealed record PcieRow(string Name, string Kind, string Attachment, string AttachmentReason,
    string Current, string UnderLoad, string DeviceMax, string SlotMax, string SlotSource, string Status);

public sealed record UsbRow(string Name, string Speed, string Capability, string Connector, string Controller, string Attachment);

public sealed record SataRow(string Disk, string CrcErrors);

public sealed record TopologyFindingItem(string Icon, string Device, string Title, string Cause, string Recommendation);

public sealed class TopologyViewModel : INotifyPropertyChanged
{
    private static readonly TimeSpan LoadDuration = TimeSpan.FromSeconds(30);
    private readonly TopologyScanner _scanner = new();
    private TopologyReport? _report;
    private CancellationTokenSource? _cts;
    private string _status = "Sin escanear";
    private string _platform = "";
    private bool _isBusy;
    private bool _isMeasuring;

    public TopologyViewModel()
    {
        ScanCommand = new RelayCommand(ScanAsync, () => !IsBusy);
        MeasureCommand = new RelayCommand(MeasureAsync, () => !IsBusy && _report is not null);
        CancelCommand = new RelayCommand(() => { _cts?.Cancel(); return Task.CompletedTask; }, () => _isMeasuring);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand ScanCommand { get; }
    public ICommand MeasureCommand { get; }
    public ICommand CancelCommand { get; }

    public ObservableCollection<PcieRow> Pcie { get; } = [];
    public ObservableCollection<UsbRow> Usb { get; } = [];
    public ObservableCollection<SataRow> Sata { get; } = [];
    public ObservableCollection<TopologyFindingItem> Findings { get; } = [];
    public ObservableCollection<ScanIssue> Issues { get; } = [];

    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Platform { get => _platform; private set => Set(ref _platform, value); }
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }

    private async Task ScanAsync()
    {
        IsBusy = true;
        try
        {
            _report = await _scanner.ScanAsync(new Progress<string>(s => Status = s));
            Apply(_report);
            Status = $"Escaneo a las {_report.ScannedAt:HH:mm:ss}. En reposo algunos enlaces bajan para ahorrar energía: usa «Medir bajo carga».";
        }
        catch (Exception e)
        {
            Status = "Error en el escaneo: " + e.Message;
        }
        finally { IsBusy = false; }
    }

    private async Task MeasureAsync()
    {
        if (_report is null) return;
        IsBusy = true;
        _isMeasuring = true;
        _cts = new CancellationTokenSource();
        try
        {
            await _scanner.MeasureUnderLoadAsync(_report, LoadDuration, new Progress<string>(s => Status = s), _cts.Token);
            Apply(_report);
            Status = "Medición bajo carga completada: se muestra el mejor enlace observado.";
        }
        catch (OperationCanceledException)
        {
            Status = "Medición cancelada.";
        }
        finally
        {
            _isMeasuring = false;
            _cts.Dispose();
            _cts = null;
            IsBusy = false;
        }
    }

    private void Apply(TopologyReport r)
    {
        Platform = (r.Chipset is null ? "Chipset no detectado" : $"Chipset: {r.Chipset}") +
                   (r.Uplink is null ? "" : $" · Enlace CPU ↔ chipset: {r.Uplink.Link}");

        Reset(Pcie, r.Pcie.Where(d => !d.IsInternal).Select(d => new PcieRow(
            d.Name,
            TopologyText.Kind(d.Kind),
            TopologyText.Attachment(d.Attachment, d.AttachmentCertainty),
            d.AttachmentReason,
            d.Current.ToString(),
            d.UnderLoad?.ToString() ?? "—",
            d.DeviceMax.ToString(),
            TopologyText.SlotMax(d),
            d.SlotMaxSource ?? "Sin datos del slot",
            TopologyText.Status(d.Status))));

        Reset(Usb, r.Usb.Where(u => !u.IsHub).Select(u => new UsbRow(
            u.Name,
            TopologyText.Speed(u.Speed),
            TopologyText.Capability(u),
            TopologyText.Connector(u.ConnectorSupportsUsb3),
            u.Controller ?? "—",
            TopologyText.Attachment(u.ControllerAttachment, u.ControllerCertainty))));

        Reset(Sata, r.Sata.Select(s => new SataRow(s.Disk, TopologyText.Sata(s))));

        Reset(Findings, r.Findings.Select(f => new TopologyFindingItem(
            f.Severity switch { FindingSeverity.Critical => "\uEA39", FindingSeverity.Warning => "\uE7BA", _ => "\uE946" },
            f.Device, f.Title, f.Cause, f.Recommendation)));

        Reset(Issues, r.Issues);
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
