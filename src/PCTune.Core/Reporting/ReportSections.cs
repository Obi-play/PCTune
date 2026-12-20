using System.Globalization;
using PCTune.Core.Models;
using PCTune.Core.Scanning;

namespace PCTune.Core.Reporting;

public sealed record ReportRow(string Label, string Value);

public sealed record ReportGroup(string Title, IReadOnlyList<ReportRow> Rows);

/// <summary>Convierte un <see cref="HardwareReport"/> en grupos de filas legibles (los usan la UI y la CLI).</summary>
public static class ReportSections
{
    private const string NotAvailable = "No disponible";

    public static ReportGroup Summary(HardwareReport r)
    {
        var rows = new List<ReportRow>();
        var pc = r.Computer;
        Add(rows, "Equipo", Join(" ", pc?.Manufacturer, pc?.Model) + (pc?.IsLaptop == true ? " (portátil)" : ""), always: true);
        Add(rows, "Windows", r.Os is { } os ? $"{os.Caption} {os.DisplayVersion} (build {os.Build})" : null, always: true);
        Add(rows, "Procesador", string.Join(" + ", r.Cpus.Select(c => c.Name)), always: true);
        Add(rows, "Gráfica", string.Join(" · ", r.Gpus.Select(g => g.Name)), always: true);
        Add(rows, "Placa base", Join(" ", r.Board?.Manufacturer, r.Board?.Product), always: true);
        Add(rows, "BIOS", BiosText(r.Board), always: true);
        Add(rows, "Memoria", MemorySummary(r.Memory), always: true);
        Add(rows, "Discos", string.Join(" · ", r.Disks.Select(d => $"{d.Name} ({HardwareMappers.FormatSize(d.SizeBytes, false)})")), always: true);
        if (r.Firmware is { } fw)
        {
            Add(rows, "Modo de arranque", Text(fw.BootMode));
            Add(rows, "Secure Boot", Text(fw.SecureBoot));
            Add(rows, "TPM", Text(fw.Tpm));
            Add(rows, "Virtualización", Text(fw.Virtualization));
        }
        return new ReportGroup("Resumen", rows);
    }

    public static IReadOnlyList<ReportGroup> Details(HardwareReport r)
    {
        var groups = new List<ReportGroup>();

        var sys = new List<ReportRow>();
        Add(sys, "Fabricante", r.Computer?.Manufacturer);
        Add(sys, "Modelo", r.Computer?.Model);
        Add(sys, "Tipo", r.Computer is null ? null : r.Computer.IsLaptop ? "Portátil" : "Sobremesa");
        Add(sys, "Windows", r.Os?.Caption);
        Add(sys, "Edición (EditionID)", r.Os?.Edition);
        Add(sys, "Versión", r.Os?.DisplayVersion);
        Add(sys, "Build", r.Os?.Build);
        Add(sys, "Arquitectura", r.Os?.Architecture);
        Add(sys, "Hipervisor activo", r.Computer is null ? null : r.Computer.HypervisorPresent ? "Sí (Hyper-V / VBS / WSL2)" : "No");
        groups.Add(new ReportGroup("Equipo y Windows", sys));

        foreach (var (c, i) in r.Cpus.Select((c, i) => (c, i)))
        {
            var rows = new List<ReportRow>();
            Add(rows, "Modelo", c.Name);
            Add(rows, "Fabricante", c.Vendor.ToString());
            Add(rows, "Núcleos / hilos", $"{c.Cores} / {c.LogicalProcessors}");
            Add(rows, "Frecuencia base", c.BaseClockMHz > 0 ? $"{c.BaseClockMHz / 1000.0:0.00} GHz" : null);
            Add(rows, "Zócalo", c.Socket);
            Add(rows, "Caché L2", c.L2CacheKB is > 0 ? HardwareMappers.FormatSize(c.L2CacheKB.Value * 1024UL, true) : null);
            Add(rows, "Caché L3", c.L3CacheKB is > 0 ? HardwareMappers.FormatSize(c.L3CacheKB.Value * 1024UL, true) : null);
            groups.Add(new ReportGroup(r.Cpus.Count > 1 ? $"Procesador {i + 1}" : "Procesador", rows));
        }

        foreach (var (g, i) in r.Gpus.Select((g, i) => (g, i)))
        {
            var rows = new List<ReportRow>();
            Add(rows, "Modelo", g.Name);
            Add(rows, "Fabricante", g.Vendor.ToString());
            Add(rows, "Memoria dedicada", g.DedicatedMemoryBytes is { } m ? HardwareMappers.FormatSize(m, true) : null);
            Add(rows, "Driver", Join(" · ", g.DriverVersion, g.DriverDate?.ToString("d", CultureInfo.CurrentCulture)));
            Add(rows, "Pantalla", Join(" @ ", g.Resolution, g.RefreshRateHz is { } hz ? $"{hz} Hz" : null));
            Add(rows, "ID de hardware", g.PnpDeviceId);
            groups.Add(new ReportGroup(r.Gpus.Count > 1 ? $"Tarjeta gráfica {i + 1}" : "Tarjeta gráfica", rows));
        }

        if (r.Board is { } b)
        {
            var rows = new List<ReportRow>();
            Add(rows, "Fabricante", b.Manufacturer);
            Add(rows, "Modelo", b.Product);
            Add(rows, "Revisión", b.Revision);
            Add(rows, "BIOS (fabricante)", b.BiosVendor);
            Add(rows, "BIOS (versión)", b.BiosVersion);
            Add(rows, "BIOS (fecha)", b.BiosDate?.ToString("d", CultureInfo.CurrentCulture));
            Add(rows, "SMBIOS", b.SmbiosVersion);
            groups.Add(new ReportGroup("Placa base y BIOS", rows));
        }

        if (r.Memory is { } mem)
        {
            var rows = new List<ReportRow>();
            Add(rows, "Total", HardwareMappers.FormatSize(mem.TotalBytes, true));
            Add(rows, "Ranuras ocupadas", mem.TotalSlots is { } s ? $"{mem.Modules.Count} de {s}" : mem.Modules.Count.ToString(CultureInfo.CurrentCulture));
            foreach (var m in mem.Modules)
            {
                var speed = m.ConfiguredSpeedMTs is { } c
                    ? (m.RatedSpeedMTs is { } rs && rs != c ? $"{c} MT/s (nominal {rs})" : $"{c} MT/s")
                    : m.RatedSpeedMTs is { } r2 ? $"{r2} MT/s" : null;
                var maker = m.Manufacturer is null || m.Manufacturer.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? null : m.Manufacturer;
                Add(rows, Join(" / ", m.Bank, m.Slot) ?? "Módulo",
                    Join(" · ", HardwareMappers.FormatSize(m.CapacityBytes, true), m.Type == MemoryType.Unknown ? null : m.Type.ToString(),
                        speed, m.FormFactor, Join(" ", maker, m.PartNumber)));
            }
            groups.Add(new ReportGroup("Memoria RAM", rows));
        }

        if (r.Disks.Count > 0)
        {
            var rows = r.Disks.Select(d => new ReportRow(d.Name,
                Join(" · ", Text(d.BusType), Text(d.MediaType), HardwareMappers.FormatSize(d.SizeBytes, false),
                    $"Salud: {Text(d.Health)}", d.Firmware is null ? null : $"FW {d.Firmware}") ?? NotAvailable)).ToList();
            groups.Add(new ReportGroup("Discos", rows));
        }

        if (r.Firmware is { } fw)
        {
            var rows = new List<ReportRow>();
            Add(rows, "Modo de arranque", Text(fw.BootMode));
            Add(rows, "Secure Boot", Text(fw.SecureBoot));
            Add(rows, "TPM", Text(fw.Tpm));
            Add(rows, "Virtualización (VT-x / SVM)", Text(fw.Virtualization));
            groups.Add(new ReportGroup("Arranque y seguridad", rows));
        }

        return groups;
    }

    public static string Text(BootMode m) => m switch
    {
        BootMode.Uefi => "UEFI",
        BootMode.Legacy => "Legacy (BIOS / CSM)",
        _ => "Desconocido",
    };

    public static string Text(SecureBootState s) => s switch
    {
        SecureBootState.Enabled => "Activado",
        SecureBootState.Disabled => "Desactivado",
        SecureBootState.UnavailableLegacy => "No disponible (requiere arranque UEFI)",
        _ => "Desconocido",
    };

    public static string Text(TpmState t) => t.Present switch
    {
        true => t.Version is null ? "Presente" : $"TPM {t.Version}",
        false => "No detectado",
        null => "Desconocido",
    };

    public static string Text(VirtualizationState v) => v switch
    {
        VirtualizationState.Enabled => "Activada",
        VirtualizationState.EnabledHypervisorRunning => "Activada (hipervisor en ejecución)",
        VirtualizationState.Disabled => "Desactivada en el firmware",
        _ => "Desconocido",
    };

    public static string Text(DiskBusType b) => b switch
    {
        DiskBusType.Nvme => "NVMe",
        DiskBusType.Sata => "SATA",
        DiskBusType.Usb => "USB",
        DiskBusType.Sas => "SAS",
        DiskBusType.Scsi => "SCSI",
        DiskBusType.Ata => "ATA",
        DiskBusType.Raid => "RAID",
        DiskBusType.Sd => "SD",
        DiskBusType.Virtual => "Virtual",
        DiskBusType.Other => "Otro",
        _ => "Bus desconocido",
    };

    public static string Text(DiskMediaType m) => m switch
    {
        DiskMediaType.Ssd => "SSD",
        DiskMediaType.Hdd => "HDD",
        DiskMediaType.Scm => "SCM",
        _ => "Tipo desconocido",
    };

    public static string Text(DiskHealth h) => h switch
    {
        DiskHealth.Healthy => "Correcta",
        DiskHealth.Warning => "Aviso",
        DiskHealth.Unhealthy => "Mala",
        _ => "Desconocida",
    };

    private static string? BiosText(BoardInfo? b)
    {
        if (b?.BiosVersion is null) return null;
        return b.BiosDate is { } d ? $"{b.BiosVersion} ({d.ToString("d", CultureInfo.CurrentCulture)})" : b.BiosVersion;
    }

    private static string? MemorySummary(MemoryInfo? m)
    {
        if (m is null || m.Modules.Count == 0) return null;
        var types = m.Modules.Select(x => x.Type).Where(t => t != MemoryType.Unknown).Distinct().Select(t => t.ToString());
        var speed = m.Modules.Select(x => x.ConfiguredSpeedMTs ?? x.RatedSpeedMTs).Where(s => s is not null).DefaultIfEmpty().Min();
        return Join(" · ",
            HardwareMappers.FormatSize(m.TotalBytes, true),
            $"{m.Modules.Count} módulo(s)" + (m.TotalSlots is { } s ? $" de {s} ranuras" : ""),
            string.Join("/", types),
            speed is { } v ? $"{v} MT/s" : null);
    }

    private static string? Join(string sep, params string?[] parts)
    {
        var s = string.Join(sep, parts.Where(p => !string.IsNullOrWhiteSpace(p)));
        return s.Length == 0 ? null : s;
    }

    private static void Add(List<ReportRow> rows, string label, string? value, bool always = false)
    {
        if (!string.IsNullOrWhiteSpace(value)) rows.Add(new ReportRow(label, value.Trim()));
        else if (always) rows.Add(new ReportRow(label, NotAvailable));
    }
}
