using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using PCTune.Core.Models;
using PCTune.Core.Monitoring;
using PCTune.Core.Reporting;
using PCTune.Core.Scanning;

namespace PCTune.App.ViewModels;

/// <summary>Dato compacto de «Información del equipo». Tone vacío = sin indicador de estado.</summary>
public sealed record SystemTile(string Icon, string Label, string Value, string Detail, string Tone = "");

/// <summary>Aviso de «Qué revisar» con acceso directo al apartado donde se soluciona.</summary>
public sealed record ReviewItem(string Icon, string Tone, string Severity, string Title, string Detail, string? Recommendation, string Action, ICommand Go);

/// <summary>Tarjeta de un componente en Hardware. La temperatura se actualiza con cada lectura de sensores.</summary>
public sealed class ComponentCard(string icon, string title, string name, string? maker, IReadOnlyList<ReportRow> rows,
    string status, string statusTone, ComponentKind? sensorKind = null, string? sensorMatch = null) : INotifyPropertyChanged
{
    public string Icon => icon;
    public string Title => title;
    public string Name => name;
    public string? Maker => maker;
    public IReadOnlyList<ReportRow> Rows => rows;
    public string Status { get; private set; } = status;
    public string StatusTone { get; private set; } = statusTone;
    public string? Temperature { get; private set; }
    public string TemperatureTone { get; private set; } = "neutral";
    internal ComponentKind? SensorKind => sensorKind;
    internal string? SensorMatch => sensorMatch;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetTemperature(float? value, string tone, string state)
    {
        var text = value is { } v ? $"{v:0} °C" : null;
        if (text == Temperature && tone == TemperatureTone) return;
        Temperature = text;
        TemperatureTone = tone;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

/// <summary>Construye los datos de Inicio y Hardware a partir del escaneo. Solo usa lo que Windows informa.</summary>
internal static class HomeData
{
    public static List<SystemTile> Tiles(HardwareReport r)
    {
        var tiles = new List<SystemTile>();
        var b = r.Board;
        tiles.Add(new("\uE964", "Placa base", Join(" ", b?.Manufacturer, b?.Product) ?? "No disponible", b?.Revision is { } rev ? $"Revisión {rev}" : ""));
        var cpu = r.Cpus.FirstOrDefault();
        tiles.Add(new("\uE950", "Procesador", cpu?.Name ?? "No disponible", cpu is null ? "" : $"{cpu.Cores} núcleos · {cpu.LogicalProcessors} hilos"));
        var gpus = r.Gpus.Where(g => g.Vendor != GpuVendor.Microsoft).ToList();
        tiles.Add(new("\uE7F4", "Tarjeta gráfica", gpus.Count == 0 ? "No disponible" : string.Join(" · ", gpus.Select(g => g.Name)),
            gpus.FirstOrDefault()?.DedicatedMemoryBytes is { } vram ? $"{HardwareMappers.FormatSize(vram, true)} de memoria dedicada" : ""));
        if (r.Memory is { } mem)
        {
            var m = mem.Modules.FirstOrDefault();
            var type = m is null || m.Type == MemoryType.Unknown ? null : m.Type.ToString();
            var speed = m?.ConfiguredSpeedMTs is { } s ? $"{s} MT/s" : null;
            tiles.Add(new("\uEEA0", "Memoria RAM", Join(" · ", HardwareMappers.FormatSize(mem.TotalBytes, true), type, speed)!,
                mem.TotalSlots is { } slots ? $"{mem.Modules.Count} de {slots} ranuras ocupadas" : $"{mem.Modules.Count} módulo(s)"));
        }
        else tiles.Add(new("\uEEA0", "Memoria RAM", "No disponible", ""));
        var total = r.Disks.Aggregate(0UL, (a, d) => a + d.SizeBytes);
        tiles.Add(new("\uEDA2", "Almacenamiento", r.Disks.Count == 0 ? "No disponible" : $"{r.Disks.Count} disco(s) · {HardwareMappers.FormatSize(total, false)}",
            string.Join(", ", r.Disks.Select(d => $"{ReportSections.Text(d.BusType)} {ReportSections.Text(d.MediaType)}").Distinct())));
        tiles.Add(new("\uE7EF", "BIOS", Join(" ", b?.BiosVendor, b?.BiosVersion) ?? "No disponible",
            b?.BiosDate is { } date ? $"Fecha {date.ToString("d", CultureInfo.CurrentCulture)}" : ""));
        tiles.Add(new("\uE7F8", "Windows", r.Os?.Caption ?? "No disponible", r.Os is { } os ? $"{os.DisplayVersion} · build {os.Build}" : ""));
        if (r.Firmware is { } fw)
        {
            tiles.Add(new("\uEA18", "Secure Boot", ReportSections.Text(fw.SecureBoot), $"Arranque {ReportSections.Text(fw.BootMode)}",
                fw.SecureBoot switch { SecureBootState.Enabled => "good", SecureBootState.Unknown => "neutral", _ => "warn" }));
            tiles.Add(new("\uE8D7", "TPM", ReportSections.Text(fw.Tpm), "Windows 11 requiere TPM 2.0",
                fw.Tpm.Present switch { true when fw.Tpm.Version == "2.0" => "good", null => "neutral", _ => "warn" }));
            tiles.Add(new("\uEBC6", "Virtualización", ReportSections.Text(fw.Virtualization), "Necesaria para WSL2, Docker y máquinas virtuales",
                fw.Virtualization switch { VirtualizationState.Disabled => "info", VirtualizationState.Unknown => "neutral", _ => "good" }));
        }
        return tiles;
    }

    /// <summary>Hallazgos del escaneo y de salud, de más a menos grave, con el apartado donde se resuelven.</summary>
    public static List<ReviewItem> Review(HardwareReport? r, IEnumerable<HealthFindingItem> health, Action<int> go)
    {
        var items = new List<(int Rank, ReviewItem Item)>();
        if (r is not null)
        {
            foreach (var f in r.Findings)
            {
                var (page, action) = PageFor(f.Title);
                items.Add((Rank(f.Severity), new ReviewItem(Icon(f.Severity), HealthViewModel.Tone(f.Severity), SeverityText(f.Severity),
                    f.Title, f.Detail, null, action, Nav(go, page))));
            }
            if (r.ProblemDevices.Count > 0)
                items.Add((2, new ReviewItem("\uE7BA", "warn", "Aviso", $"{r.ProblemDevices.Count} dispositivo(s) con problemas",
                    string.Join(" · ", r.ProblemDevices.Take(3).Select(d => d.Name)),
                    "Revisa el driver o vuelve a conectar el dispositivo.", "Ver dispositivos", Nav(go, Pages.Hardware))));
        }
        foreach (var h in health)
        {
            var rank = h.Tone switch { "bad" => 3, "warn" => 2, _ => 1 };
            items.Add((rank, new ReviewItem(h.Icon, h.Tone, rank == 3 ? "Crítico" : rank == 2 ? "Aviso" : "Información",
                $"{h.Subject}: {h.Title}", h.Detail, h.Recommendation, "Ver salud", Nav(go, Pages.Salud))));
        }
        return items.OrderByDescending(i => i.Rank).Select(i => i.Item).ToList();
    }

    private static (int Page, string Action) PageFor(string title)
    {
        string[] bios = ["Legacy", "CSM", "Secure Boot", "TPM", "Virtualización", "RAM", "módulo"];
        if (bios.Any(k => title.Contains(k, StringComparison.OrdinalIgnoreCase))) return (Pages.Perfiles, "Ver ajustes de BIOS");
        return (Pages.Hardware, "Ver hardware");
    }

    public static List<ComponentCard> Components(HardwareReport r)
    {
        var cards = new List<ComponentCard>();
        foreach (var c in r.Cpus)
            cards.Add(new("\uE950", "Procesador", c.Name, Vendor(c.Vendor.ToString()), Rows(
                ("Núcleos / hilos", $"{c.Cores} / {c.LogicalProcessors}"),
                ("Frecuencia base", c.BaseClockMHz > 0 ? $"{c.BaseClockMHz / 1000.0:0.00} GHz" : null),
                ("Zócalo", c.Socket),
                ("Caché L2", c.L2CacheKB is > 0 ? HardwareMappers.FormatSize(c.L2CacheKB.Value * 1024UL, true) : null),
                ("Caché L3", c.L3CacheKB is > 0 ? HardwareMappers.FormatSize(c.L3CacheKB.Value * 1024UL, true) : null),
                ("Virtualización", c.VirtualizationFirmwareEnabled is { } v ? v ? "Activada en el firmware" : "Desactivada en el firmware" : null)),
                "Detectado", "neutral", ComponentKind.Cpu));

        foreach (var g in r.Gpus)
            cards.Add(new("\uE7F4", "Tarjeta gráfica", g.Name, Vendor(g.Vendor.ToString()), Rows(
                ("Memoria dedicada", g.DedicatedMemoryBytes is { } m ? HardwareMappers.FormatSize(m, true) : null),
                ("Driver", Join(" · ", g.DriverVersion, g.DriverDate?.ToString("d", CultureInfo.CurrentCulture))),
                ("Pantalla", Join(" @ ", g.Resolution, g.RefreshRateHz is { } hz ? $"{hz} Hz" : null))),
                g.Vendor == GpuVendor.Microsoft ? "Adaptador básico" : "Detectada", g.Vendor == GpuVendor.Microsoft ? "warn" : "neutral",
                ComponentKind.Gpu, g.Name));

        if (r.Memory is { } mem)
        {
            var slow = mem.Modules.Any(m => m.RatedSpeedMTs is { } rs && m.ConfiguredSpeedMTs is { } cs && cs < rs);
            var rows = new List<(string, string?)>
            {
                ("Total", HardwareMappers.FormatSize(mem.TotalBytes, true)),
                ("Ranuras ocupadas", mem.TotalSlots is { } s ? $"{mem.Modules.Count} de {s}" : mem.Modules.Count.ToString(CultureInfo.CurrentCulture)),
            };
            foreach (var m in mem.Modules)
            {
                var speed = m.ConfiguredSpeedMTs is { } c ? (m.RatedSpeedMTs is { } rs && rs != c ? $"{c} MT/s (nominal {rs})" : $"{c} MT/s") : null;
                var maker = m.Manufacturer is null || m.Manufacturer.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? null : m.Manufacturer;
                rows.Add((Join(" / ", m.Bank, m.Slot) ?? "Módulo", Join(" · ", HardwareMappers.FormatSize(m.CapacityBytes, true),
                    m.Type == MemoryType.Unknown ? null : m.Type.ToString(), speed, Join(" ", maker, m.PartNumber))));
            }
            var first = mem.Modules.FirstOrDefault();
            cards.Add(new("\uEEA0", "Memoria RAM", HardwareMappers.FormatSize(mem.TotalBytes, true) + (first is { Type: not MemoryType.Unknown } ? $" {first.Type}" : ""),
                first?.Manufacturer is { } mk && !mk.Equals("Unknown", StringComparison.OrdinalIgnoreCase) ? mk : null, Rows([.. rows]),
                slow ? "Por debajo de su velocidad nominal" : "Velocidad nominal", slow ? "warn" : "good", ComponentKind.Memory));
        }

        if (r.Board is { } b)
        {
            cards.Add(new("\uE964", "Placa base", Join(" ", b.Product) ?? "No disponible", b.Manufacturer, Rows(
                ("Fabricante", b.Manufacturer), ("Modelo", b.Product), ("Revisión", b.Revision)),
                "Detectada", "neutral", ComponentKind.Motherboard));
            cards.Add(new("\uE7EF", "BIOS", b.BiosVersion ?? "No disponible", b.BiosVendor, Rows(
                ("Versión", b.BiosVersion), ("Fecha", b.BiosDate?.ToString("d", CultureInfo.CurrentCulture)), ("SMBIOS", b.SmbiosVersion),
                ("Arranque", r.Firmware is { } fw ? ReportSections.Text(fw.BootMode) : null)),
                "Solo lectura: PC Tune no escribe en la BIOS", "info"));
        }

        foreach (var d in r.Disks)
            cards.Add(new("\uEDA2", "Disco", d.Name, d.Model is { } model && model != d.Name ? model : null, Rows(
                ("Tipo", $"{ReportSections.Text(d.BusType)} {ReportSections.Text(d.MediaType)}"),
                ("Capacidad", HardwareMappers.FormatSize(d.SizeBytes, false)),
                ("Firmware", d.Firmware)),
                $"Salud: {ReportSections.Text(d.Health)}",
                d.Health switch { DiskHealth.Healthy => "good", DiskHealth.Warning => "warn", DiskHealth.Unhealthy => "bad", _ => "neutral" },
                ComponentKind.Storage, d.Model ?? d.Name));
        return cards;
    }

    /// <summary>Asigna a cada tarjeta la temperatura más alta de su componente (estado según su propia regla).</summary>
    public static void UpdateTemperatures(IEnumerable<ComponentCard> cards, MonitorFrame? frame, AlertRules? rules)
    {
        if (frame is null || rules is null) return;
        var temps = frame.Reading.Sensors.Where(s => s.Kind == SensorKind.Temperature && s.Value is not null).ToList();
        var list = cards.ToList();
        foreach (var card in list)
        {
            if (card.SensorKind is not { } kind) continue;
            var mine = temps.Where(s => s.ComponentKind == kind).ToList();
            if (card.SensorMatch is { } match && kind is ComponentKind.Gpu or ComponentKind.Storage)
            {
                var named = mine.Where(s => Similar(s.Component, match)).ToList();
                // Con un único componente de ese tipo no hace falta que coincida el nombre.
                mine = named.Count > 0 ? named : list.Count(c => c.SensorKind == kind) == 1 ? mine : [];
            }
            if (mine.Count == 0) { card.SetTemperature(null, "neutral", ""); continue; }
            var hottest = mine.MaxBy(s => s.Value!.Value)!;
            var worst = mine.Select(s => Thermal.Of(s.Value!.Value, rules.Find(s))).MaxBy(t => t.Rank);
            card.SetTemperature(hottest.Value, worst.Tone, worst.State);
        }
    }

    private static bool Similar(string a, string b) =>
        a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase);

    private static ICommand Nav(Action<int> go, int page) => new RelayCommand(() => { go(page); return Task.CompletedTask; });

    private static IReadOnlyList<ReportRow> Rows(params (string Label, string? Value)[] rows) =>
        rows.Where(r => !string.IsNullOrWhiteSpace(r.Value)).Select(r => new ReportRow(r.Label, r.Value!)).ToList();

    private static string? Vendor(string v) => v is "Unknown" or "Other" ? null : v;

    private static string? Join(string sep, params string?[] parts)
    {
        var p = parts.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        return p.Count == 0 ? null : string.Join(sep, p);
    }

    private static int Rank(FindingSeverity s) => s switch { FindingSeverity.Critical => 3, FindingSeverity.Warning => 2, _ => 1 };
    private static string Icon(FindingSeverity s) => s switch { FindingSeverity.Critical => "\uEA39", FindingSeverity.Warning => "\uE7BA", _ => "\uE946" };
    private static string SeverityText(FindingSeverity s) => s switch { FindingSeverity.Critical => "Crítico", FindingSeverity.Warning => "Aviso", _ => "Información" };
}

/// <summary>Índices de las páginas de la barra lateral.</summary>
public static class Pages
{
    public const int Inicio = 0, Hardware = 1, Rendimiento = 2, Temperaturas = 3, Perfiles = 4, Optimizaciones = 5,
        Pruebas = 6, Salud = 7, Conexiones = 8, Drivers = 9, Configuracion = 10;
}
