using System.Text;
using PCTune.Core.Models;
using PCTune.Core.Reporting;
using PCTune.Core.Scanning;
using PCTune.Core.Topology;

// Uso:
//   pctune-cli                         informe de hardware
//   pctune-cli topologia [--carga 30]  enlaces PCIe/USB y errores CRC SATA (opcional: medir bajo carga N s)
//   pctune-cli pci-raw                 árbol PCI en bruto (para ampliar data/chipsets.json)
//   --json                             salida en JSON
Console.OutputEncoding = Encoding.UTF8;
bool json = Has("--json");
var progress = json ? null : new SyncProgress(m => Console.Error.WriteLine(m));

if (Has("pci-raw"))
{
    Console.WriteLine(RawDump.Pci());
    return;
}

// Drivers y periféricos (solo lectura: los cambios se hacen en la app, con confirmación).
if (Has("drivers"))
{
    var hw = new HardwareScanner().Scan(progress);
    Console.WriteLine("== Dónde actualizar (fuentes oficiales) ==");
    foreach (var s in PCTune.Core.Drivers.DriverUpdates.Sources(hw, PCTune.Core.Drivers.DriverLinks.LoadDefault()))
        Console.WriteLine($"  {s.Category}: {s.Device} · {s.InstalledVersion} ({s.InstalledDate:d}) → {s.Vendor}: {s.Url}");
    if (Has("--windows-update"))
    {
        Console.WriteLine("== Windows Update ==");
        var wu = PCTune.Core.Drivers.DriverUpdates.SearchWindowsUpdate();
        foreach (var u in wu) Console.WriteLine($"  {u.Title} ({u.Class}, {u.Date:d})");
        if (wu.Count == 0) Console.WriteLine("  Sin drivers pendientes.");
    }
    var store = PCTune.Core.Drivers.DriverStore.Analyze();
    Console.WriteLine($"== Almacén de drivers: {store.Count} paquetes de terceros ==");
    foreach (var g in store.GroupBy(s => s.Reason).OrderByDescending(g => g.Key))
    {
        Console.WriteLine($"  {g.Key}: {g.Count()}");
        if (g.Key != PCTune.Core.Drivers.CleanupReason.None)
            foreach (var s in g.Take(15))
                Console.WriteLine($"     {s.Package.PublishedName,-11} {s.Package.OriginalName,-28} {s.Package.Provider,-30} {s.Package.Class,-12} {s.Package.Date:d} · {s.Explanation}");
    }
    return;
}

if (Has("perifericos"))
{
    var hw = new HardwareScanner().Scan();
    foreach (var i in PCTune.Core.Peripherals.PeripheralsPlanner.Build(hw))
        Console.WriteLine($"  [{(i.AlreadyApplied ? "ok" : i.Unavailable is null ? "cambia" : "no disp.")}] {i.Name}: {i.CurrentText} → {i.TargetText}");
    Console.WriteLine("Salidas de audio:");
    foreach (var o in PCTune.Core.Peripherals.AudioDevices.Outputs())
        Console.WriteLine($"  {(o.IsDefault ? "*" : " ")} {o.Name}: {o.SampleRate} Hz · {o.BitsPerSample} bits · {o.Channels} canales");
    return;
}

// Prueba de estrés o benchmark de CPU integrados, con el mismo vigilante de temperatura que la app.
//   pctune-cli estres --segundos 60      pctune-cli benchmark [--etiqueta antes|después]
if (Has("estres") || Has("benchmark"))
{
    var bench = Has("benchmark");
    var seconds = int.TryParse(Option("--segundos"), out var s2) && s2 > 0 ? s2 : bench ? 30 : 60;
    using var monitor = new PCTune.Core.Monitoring.TemperatureMonitor(PCTune.Sensors.SensorSources.Connect());
    var catalog = PCTune.Core.Stress.StressCatalog.LoadDefault();
    var first = monitor.Tick();
    if (PCTune.Core.Stress.StressRunner.MissingSensor(PCTune.Core.Stress.StressKind.Cpu, first) is { } missing)
    {
        Console.WriteLine(missing);
        return;
    }
    Console.WriteLine($"{(bench ? "Benchmark" : "Prueba de estrés")} de CPU durante {seconds} s. Corte a {catalog.Cutoffs.Cpu:0} °C. Ctrl+C para cancelar.");
    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
    var runner = new PCTune.Core.Stress.StressRunner(monitor.Tick, catalog.Cutoffs);
    var workload = new PCTune.Core.Stress.CpuStressWorkload(benchmark: bench, singleThreadPart: bench ? TimeSpan.FromSeconds(10) : null);
    var prog = new SyncProgress2(p => Console.Error.Write($"\r  {p.Elapsed:mm\\:ss} / {p.Planned:mm\\:ss}  CPU {p.CpuTemp:0} °C   "));
    var label = Option("--etiqueta") ?? "";
    if (Has("--gpu"))
    {
        var furmark = catalog.Tools.First(t => t.Id == "furmark");
        if (new PCTune.Core.Stress.ToolLocator().Find(furmark) is not { } furmarkExe) { Console.WriteLine("FurMark no está instalado."); return; }
        Console.WriteLine($"GPU con FurMark durante {seconds} s ({PCTune.Core.Stress.SignatureVerifier.Check(furmarkExe).Text}). Corte a {catalog.Cutoffs.Gpu:0} °C.");
        var gpuProg = new SyncProgress2(p => Console.Error.Write($"\r  {p.Elapsed:mm\\:ss} / {p.Planned:mm\\:ss}  GPU {p.GpuTemp:0} °C   "));
        var gpu = await runner.RunAsync(new PCTune.Core.Stress.ExternalToolWorkload(furmark, furmarkExe, TimeSpan.FromSeconds(seconds)),
            TimeSpan.FromSeconds(seconds), gpuProg, cts.Token, bench, label);
        new PCTune.Core.Stress.StressResultStore().Add(gpu);
        Console.Error.WriteLine();
        Console.WriteLine($"Resultado: {gpu.Outcome} — {gpu.Summary}");
        foreach (var p in gpu.Peaks.Where(p => p.Component.Contains("NVIDIA") || p.Component.Contains("Radeon") || p.Component.Contains("Arc")).Take(3))
            Console.WriteLine($"  Máx. {p.Component} · {p.Sensor}: {p.Celsius:0.0} °C");
        foreach (var t in gpu.ThrottleDetails) Console.WriteLine($"  Throttling: {t}");
        foreach (var (k, v) in gpu.Scores) Console.WriteLine($"  {k}: {v:N1} {gpu.ScoreUnits[k]}");
        return;
    }
    var result = await runner.RunAsync(workload, TimeSpan.FromSeconds(seconds), prog, cts.Token, bench, label);
    new PCTune.Core.Stress.StressResultStore().Add(result);
    Console.Error.WriteLine();
    if (json) { Console.WriteLine(ReportSerializer.ToJson(result)); return; }
    Console.WriteLine($"Resultado: {result.Outcome} — {result.Summary}");
    Console.WriteLine($"Iteraciones verificadas: {workload.Iterations:N0} · errores de cálculo: {result.Errors} · WHEA: {result.WheaEvents} · throttling térmico: {(result.Throttled ? "sí" : "no")}");
    foreach (var p in result.Peaks.Take(5)) Console.WriteLine($"  Máx. {p.Component} · {p.Sensor}: {p.Celsius:0.0} °C");
    foreach (var (k, v) in result.Scores) Console.WriteLine($"  {k}: {v:N1} {result.ScoreUnits[k]}");
    return;
}

// Guía de BIOS en PDF. La ruta de salida es obligatoria: PCTune nunca guarda archivos sin que el usuario elija dónde.
if (Has("bios-pdf"))
{
    var catalog = PCTune.Core.Profiles.ProfileCatalog.LoadDefault();
    var profile = catalog.Profiles.FirstOrDefault(p => p.Id == Option("bios-pdf"));
    var output = Option("--salida");
    if (profile is null || string.IsNullOrWhiteSpace(output))
    {
        Console.WriteLine("Uso: pctune-cli bios-pdf <perfil> --salida <archivo.pdf>");
        Console.WriteLine("Perfiles: " + string.Join(", ", catalog.Profiles.Select(p => p.Id)));
        return;
    }
    var hw = new HardwareScanner().Scan(progress);
    var guide = PCTune.Core.Bios.BiosGuideBuilder.Build(profile, catalog, hw,
        PCTune.Core.Bios.BoardDatabase.Load(), PCTune.Core.Topology.NvidiaSmi.Bar1TotalMiB());
    PCTune.Pdf.BiosGuidePdf.Generate(guide, Path.GetFullPath(output));
    Console.WriteLine($"Guía guardada en {Path.GetFullPath(output)}");
    Console.WriteLine($"Placa: {guide.Board} ({(guide.BoardKnown ? guide.Vendor.Vendor : "guía genérica")})");
    foreach (var i in guide.Todo) Console.WriteLine($"  [{(i.Status == PCTune.Core.Bios.BiosStatus.Missing ? "falta" : "comprobar")}] {i.Name}: {i.Evidence}");
    foreach (var i in guide.Done) Console.WriteLine($"  [ok] {i.Name}: {i.Evidence}");
    return;
}

// Vista previa de un perfil (solo lectura: la CLI no aplica cambios; eso se hace en la app con confirmación).
if (Has("perfil") || Has("profile"))
{
    var catalog = PCTune.Core.Profiles.ProfileCatalog.LoadDefault();
    var id = Option("perfil") ?? Option("profile");
    var profile = catalog.Profiles.FirstOrDefault(p => p.Id == id);
    if (profile is null)
    {
        Console.WriteLine("Perfiles: " + string.Join(", ", catalog.Profiles.Select(p => p.Id)));
        return;
    }
    var hw = new HardwareScanner().Scan();
    var plan = PCTune.Core.Profiles.ProfilePlanner.Build(profile, catalog, hw);
    Console.WriteLine($"== {profile.Name} == {profile.Description}");
    Console.WriteLine("Cambios en Windows:");
    foreach (var w in plan.Windows)
        Console.WriteLine($"  [{(w.AlreadyApplied ? "ya" : w.Unavailable is null ? "cambia" : "no disponible")}] {w.Name}: {w.CurrentText} → {w.TargetText}" +
                          (w.RequiresReboot ? " (requiere reinicio)" : "") + (w.Optional ? " (opcional)" : "") + (w.Unavailable is { } u ? $" — {u}" : ""));
    Console.WriteLine("BIOS (solo guía):");
    foreach (var b in plan.Bios) Console.WriteLine($"  - {b.Name}");
    Console.WriteLine("Comprobaciones:");
    foreach (var c in plan.Checks) Console.WriteLine($"  {Tag(c.Severity)} {c.Title}: {c.Detail}");
    Console.WriteLine("Cambios guiados (los haces tú):");
    foreach (var g in plan.Guided) Console.WriteLine($"  - {g.Title}" + (g.Warning is { } wn ? $" ⚠ {wn}" : ""));
    return;
}

if (Has("salud") || Has("health"))
{
    var health = new PCTune.Core.Health.HealthScanner().Scan(progress);
    if (json)
    {
        Console.WriteLine(ReportSerializer.ToJson(health));
        return;
    }
    Console.WriteLine();
    Console.WriteLine($"== Discos ==  fuente: {health.DiskSource}");
    foreach (var d in health.Disks)
    {
        Console.WriteLine($"  {d.Name} [{d.Bus} {d.Media}] salud Windows: {d.WindowsHealth}");
        Console.WriteLine($"      desgaste {V(d.WearPercent, "%")} · reserva {V(d.AvailableSparePercent, "%")} · horas {V(d.PowerOnHours)} · temp {V(d.TemperatureC, "°C")}" +
                          $" · reasignados {V(d.Reallocated)} · pendientes {V(d.Pending)} · no corregibles {V(d.Uncorrectable)} · CRC {V(d.CrcErrors)}" +
                          $" · errores NVMe {V(d.MediaErrors)} · apagados bruscos {V(d.UnsafeShutdowns)}" +
                          (d.TerabytesWrittenTimes100 is { } tbw ? $" · escritos {tbw / 100.0:0.00} TB" : ""));
    }
    Console.WriteLine();
    Console.WriteLine("== Batería ==");
    foreach (var b in health.Batteries)
        Console.WriteLine($"  {b.Name}: {b.FullChargeCapacityMWh / 1000.0:0.#} Wh de {b.DesignedCapacityMWh / 1000.0:0.#} Wh ({b.HealthPercent:0} %) · ciclos {V(b.CycleCount)}");
    if (health.Batteries.Count == 0) Console.WriteLine("  No hay batería");
    Console.WriteLine();
    Console.WriteLine($"== Visor de eventos (últimos {PCTune.Core.Health.HealthReport.EventDays} días) ==");
    foreach (var e in health.Events) Console.WriteLine($"  {Tag(e.Severity)} {e.Title}: {e.Count} (último {e.Last:g})");
    if (health.Events.Count == 0) Console.WriteLine("  Sin eventos relevantes");
    Console.WriteLine();
    Console.WriteLine("== Hallazgos ==");
    foreach (var f in health.Findings)
    {
        Console.WriteLine($"  {Tag(f.Severity)} {f.Subject}: {f.Title}");
        Console.WriteLine($"            {f.Detail}");
        Console.WriteLine($"            Recomendación: {f.Recommendation}");
    }
    PrintIssues(health.Issues);
    return;

    static string V<T>(T? v, string unit = "") where T : struct => v is null ? "—" : $"{v}{(unit.Length > 0 ? " " + unit : "")}";
}

if (Has("sensores") || Has("sensors"))
{
    var seconds = int.TryParse(Option("--segundos"), out var n) && n > 0 ? n : 3;
    using var monitor = new PCTune.Core.Monitoring.TemperatureMonitor(PCTune.Sensors.SensorSources.Connect());
    PCTune.Core.Monitoring.MonitorFrame? frame = null;
    for (int i = 0; i < seconds; i++)
    {
        frame = monitor.Tick();
        if (i < seconds - 1) await Task.Delay(1000);
    }
    if (json)
    {
        Console.WriteLine(ReportSerializer.ToJson(frame));
        return;
    }
    Console.WriteLine($"Fuente: {frame!.Reading.Source}");
    if (frame.Reading.Hint is { } hint) Console.WriteLine($"Aviso: {hint}");
    foreach (var g in frame!.Reading.Sensors.GroupBy(s => s.Component))
    {
        Console.WriteLine($"== {g.Key} ==");
        foreach (var s in g)
        {
            var series = monitor.History.All().First(x => x.Meta.Id == s.Id);
            var unit = s.Kind switch
            {
                PCTune.Core.Monitoring.SensorKind.Temperature => "°C",
                PCTune.Core.Monitoring.SensorKind.Fan => "RPM",
                PCTune.Core.Monitoring.SensorKind.Load => "%",
                _ => "W",
            };
            Console.WriteLine($"  {s.Name,-28} {s.Value,8:0.0} {unit,-4} (mín {series.Min:0.0} · máx {series.Max:0.0})");
        }
    }
    Console.WriteLine("== Throttling ==");
    foreach (var t in frame.Throttling) Console.WriteLine($"  {t.Component}: {t.Detail}");
    if (frame.Throttling.Count == 0) Console.WriteLine("  No detectado");
    foreach (var a in monitor.AlertLog) Console.WriteLine($"  ALERTA {a.Text}");
    return;
}

if (Has("topologia") || Has("topology"))
{
    var scanner = new TopologyScanner();
    var topo = scanner.Scan(progress);
    if (Option("--carga") is { } secs && int.TryParse(secs, out var s) && s > 0)
    {
        Console.Error.WriteLine($"Abre un juego o benchmark ahora: se medirán los enlaces durante {s} s.");
        await scanner.MeasureUnderLoadAsync(topo, TimeSpan.FromSeconds(s), progress);
    }
    if (json) Console.WriteLine(ReportSerializer.ToJson(topo));
    else PrintTopology(topo);
    return;
}

var report = new HardwareScanner().Scan(progress);
if (json)
{
    Console.WriteLine(ReportSerializer.ToJson(report));
    return;
}
PrintHardware(report);

bool Has(string arg) => args.Contains(arg, StringComparer.OrdinalIgnoreCase);

string? Option(string name)
{
    var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

static void PrintHardware(HardwareReport report)
{
    Console.WriteLine();
    foreach (var group in new[] { ReportSections.Summary(report) }.Concat(ReportSections.Details(report)))
    {
        Console.WriteLine($"== {group.Title} ==");
        var width = group.Rows.Count == 0 ? 0 : group.Rows.Max(r => r.Label.Length);
        foreach (var row in group.Rows)
            Console.WriteLine($"  {row.Label.PadRight(width)}  {row.Value}");
        Console.WriteLine();
    }

    Console.WriteLine($"== Drivers: {report.Drivers.Count} ({report.Drivers.Count(d => !d.IsSigned && d.InfName is not null)} sin firma) ==");
    Console.WriteLine($"== Dispositivos con problemas: {report.ProblemDevices.Count} ==");
    foreach (var p in report.ProblemDevices)
        Console.WriteLine($"  {p.Name}: {p.Description}");
    Console.WriteLine();

    Console.WriteLine("== Hallazgos ==");
    foreach (var f in report.Findings)
    {
        Console.WriteLine($"  {Tag(f.Severity)} {f.Title}");
        Console.WriteLine($"            {f.Detail}");
    }
    PrintIssues(report.Issues);
}

static void PrintTopology(TopologyReport t)
{
    Console.WriteLine();
    Console.WriteLine($"== PCIe ==  chipset: {t.Chipset ?? "no detectado"}" +
        (t.Uplink is null ? "" : $" · enlace CPU ↔ chipset: {t.Uplink.Link}") +
        (t.MeasuredUnderLoad ? " · medido bajo carga" : ""));
    foreach (var d in t.Pcie.Where(d => !d.IsInternal))
    {
        Console.WriteLine($"  {d.Name}  [{TopologyText.Kind(d.Kind)}]");
        Console.WriteLine($"      conectado a: {TopologyText.Attachment(d.Attachment, d.AttachmentCertainty)} — {d.AttachmentReason}");
        Console.WriteLine($"      actual: {d.Current}" + (d.UnderLoad is null ? "" : $" · bajo carga: {d.UnderLoad}") +
                          $" · máx. dispositivo: {d.DeviceMax} · máx. slot: {TopologyText.SlotMax(d)} · estado: {TopologyText.Status(d.Status)}");
    }
    var internalCount = t.Pcie.Count(d => d.IsInternal);
    if (internalCount > 0) Console.WriteLine($"  (+{internalCount} funciones integradas en CPU/chipset)");
    Console.WriteLine();

    Console.WriteLine("== USB ==");
    foreach (var u in t.Usb.Where(u => !u.IsHub))
        Console.WriteLine($"  {u.Name}: {TopologyText.Speed(u.Speed)} · admite {TopologyText.Capability(u)} · puerto {TopologyText.Connector(u.ConnectorSupportsUsb3)} · {u.Controller} ({TopologyText.Attachment(u.ControllerAttachment, u.ControllerCertainty)})");
    Console.WriteLine();

    Console.WriteLine("== Errores CRC SATA (SMART 199) ==");
    foreach (var s in t.Sata)
        Console.WriteLine($"  {s.Disk}: {TopologyText.Sata(s)}");
    Console.WriteLine();

    Console.WriteLine("== Hallazgos ==");
    foreach (var f in t.Findings)
    {
        Console.WriteLine($"  {Tag(f.Severity)} {f.Device}: {f.Title}");
        Console.WriteLine($"            Causa probable: {f.Cause}");
        Console.WriteLine($"            Recomendación: {f.Recommendation}");
    }
    PrintIssues(t.Issues);
}

static string Tag(FindingSeverity s) => s switch
{
    FindingSeverity.Critical => "[CRÍTICO]",
    FindingSeverity.Warning => "[AVISO]  ",
    _ => "[INFO]   ",
};

static void PrintIssues(List<ScanIssue> issues)
{
    if (issues.Count == 0) return;
    Console.WriteLine();
    Console.WriteLine("== Secciones con errores ==");
    foreach (var i in issues)
        Console.WriteLine($"  {i.Section}: {i.Message}");
}

/// <summary>IProgress síncrono para consola (Progress&lt;T&gt; publicaría en el ThreadPool y desordenaría la salida).</summary>
file sealed class SyncProgress(Action<string> action) : IProgress<string>
{
    public void Report(string value) => action(value);
}

file sealed class SyncProgress2(Action<PCTune.Core.Stress.StressProgress> action) : IProgress<PCTune.Core.Stress.StressProgress>
{
    public void Report(PCTune.Core.Stress.StressProgress value) => action(value);
}
