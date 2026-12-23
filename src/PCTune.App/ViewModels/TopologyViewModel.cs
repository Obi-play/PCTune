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

/// <summary>Adaptador de red (solo lectura: nombre, tipo, velocidad negociada, estado y direcciones IPv4).</summary>
public sealed record NetworkRow(string Name, string Description, string Type, string Speed, string Status, string Address, string Tone);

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
    public ObservableCollection<NetworkRow> Network { get; } = [];

    private void ReadNetwork()
    {
        var rows = new List<NetworkRow>();
        try
        {
            foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
                var up = n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up;
                var ipv4 = up ? string.Join(", ", n.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(a => a.Address.ToString())) : "";
                var type = n.NetworkInterfaceType switch
                {
                    System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                    System.Net.NetworkInformation.NetworkInterfaceType.Ethernet or System.Net.NetworkInformation.NetworkInterfaceType.GigabitEthernet
                        or System.Net.NetworkInformation.NetworkInterfaceType.FastEthernetT or System.Net.NetworkInformation.NetworkInterfaceType.FastEthernetFx => "Ethernet",
                    _ => n.NetworkInterfaceType.ToString(),
                };
                var speed = up && n.Speed > 0 ? n.Speed >= 1_000_000_000 ? $"{n.Speed / 1e9:0.#} Gbit/s" : $"{n.Speed / 1e6:0} Mbit/s" : "—";
                rows.Add(new NetworkRow(n.Name, n.Description, type, speed, up ? "Conectado" : "Desconectado", ipv4.Length == 0 ? "—" : ipv4, up ? "good" : "neutral"));
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { }
        Reset(Network, rows.OrderBy(r => r.Tone == "good" ? 0 : 1).ThenBy(r => r.Name));
    }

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
            ReadNetwork();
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
