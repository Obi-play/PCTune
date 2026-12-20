using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using PCTune.Core.Models;

namespace PCTune.Core.Topology;

/// <summary>Escaneo de topología PCIe/USB/SATA y medición bajo carga. Solo lectura y sin privilegios.</summary>
public sealed class TopologyScanner(ChipsetDatabase? database = null)
{
    public Task<TopologyReport> ScanAsync(IProgress<string>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => Scan(progress, ct), ct);

    public TopologyReport Scan(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var r = new TopologyReport();
        var db = database ?? ChipsetDatabase.LoadDefault(r.Issues);
        PciScan? pci = null;

        void Step(string section, Action action)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Escaneando: {section}…");
            try { action(); }
            catch (Exception e) when (e is Win32Exception or ManagementException or COMException or UnauthorizedAccessException or IOException or InvalidOperationException)
            {
                r.Issues.Add(new ScanIssue(section, e.Message));
            }
        }

        Step("Enlaces PCIe", () =>
        {
            pci = PciTopology.Scan(db);
            r.Pcie = pci.Devices;
            r.Uplink = pci.Uplink;
            r.Chipset = pci.ChipsetName;
        });
        Step("Puertos USB", () => r.Usb = UsbTopology.Scan(pci?.Attachments ?? []));
        Step("Errores CRC SATA", () => r.Sata = SataCrc.Read());

        r.Findings = TopologyAnalyzer.Analyze(r);
        progress?.Report("Escaneo de topología completado");
        return r;
    }

    /// <summary>
    /// Lee los enlaces cada segundo durante <paramref name="duration"/> y se queda con el máximo observado.
    /// El usuario debe tener abierto un juego, benchmark o copia de archivos para que los enlaces suban.
    /// </summary>
    public async Task MeasureUnderLoadAsync(TopologyReport report, TimeSpan duration, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var targets = report.Pcie.Where(d => !d.IsInternal).ToList();
        var end = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < end)
        {
            ct.ThrowIfCancellationRequested();
            var links = await Task.Run(() => PciTopology.ReadCurrentLinks(targets), ct);
            foreach (var d in targets)
                if (links.TryGetValue(d.InstanceId, out var l) && l.IsKnown)
                    d.UnderLoad = d.UnderLoad is null ? l : PcieLink.Best(d.UnderLoad, l);

            var left = (int)Math.Ceiling((end - DateTime.UtcNow).TotalSeconds);
            progress?.Report($"Midiendo bajo carga… quedan {Math.Max(left, 0)} s");
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
        report.MeasuredUnderLoad = true;
        report.Findings = TopologyAnalyzer.Analyze(report);
        progress?.Report("Medición bajo carga completada");
    }
}
