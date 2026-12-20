using System.ComponentModel;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Runtime.InteropServices;
using PCTune.Core.Models;
using PCTune.Core.Monitoring;

namespace PCTune.Core.Health;

/// <summary>Escaneo de salud: discos (SMART por el servicio si está), baterías y visor de eventos. Solo lectura.</summary>
public sealed class HealthScanner
{
    public Task<HealthReport> ScanAsync(IProgress<string>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => Scan(progress, ct), ct);

    public HealthReport Scan(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var r = new HealthReport();

        void Step(string section, Action action)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Escaneando: {section}…");
            try { action(); }
            catch (Exception e) when (e is ManagementException or COMException or Win32Exception or EventLogException
                                          or UnauthorizedAccessException or IOException or InvalidOperationException)
            {
                r.Issues.Add(new ScanIssue(section, e.Message));
            }
        }

        Step("Discos", () => (r.Disks, r.DiskSource, r.SmartAvailable) = ReadDisks());
        Step("Batería", () => r.Batteries = BatteryReader.Read());
        Step("Visor de eventos", () => r.Events = EventLogScanner.Scan(EventRules.LoadDefault(r.Issues), HealthReport.EventDays));

        r.Findings = HealthAnalyzer.Analyze(r);
        progress?.Report("Escaneo de salud completado");
        return r;
    }

    /// <summary>Servicio → proceso elevado → solo el estado general de Windows.</summary>
    public static (List<DiskHealthInfo> Disks, string Source, bool Smart) ReadDisks()
    {
        if (ServiceClient.TryRequest<List<DiskHealthInfo>>(SensorPipe.HealthCommand) is { } fromService)
            return (fromService, "Servicio PCTune (SMART y registro de salud NVMe)", true);
        if (DiskHealthReader.IsElevated)
            return (DiskHealthReader.Full(), "Lectura directa con privilegios", true);
        return (DiskHealthReader.Basic(), "Sin el servicio: solo el estado general de Windows", false);
    }
}
