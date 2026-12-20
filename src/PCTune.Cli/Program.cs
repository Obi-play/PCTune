using System.Text;
using PCTune.Core.Models;
using PCTune.Core.Reporting;
using PCTune.Core.Scanning;

Console.OutputEncoding = Encoding.UTF8;
bool json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);

var report = new HardwareScanner().Scan(json ? null : new SyncProgress(m => Console.Error.WriteLine(m)));

if (json)
{
    Console.WriteLine(ReportSerializer.ToJson(report));
    return;
}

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
    var tag = f.Severity switch { FindingSeverity.Critical => "[CRÍTICO]", FindingSeverity.Warning => "[AVISO]  ", _ => "[INFO]   " };
    Console.WriteLine($"  {tag} {f.Title}");
    Console.WriteLine($"            {f.Detail}");
}

if (report.Issues.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine("== Secciones con errores ==");
    foreach (var i in report.Issues)
        Console.WriteLine($"  {i.Section}: {i.Message}");
}

/// <summary>IProgress síncrono para consola (Progress&lt;T&gt; publicaría en el ThreadPool y desordenaría la salida).</summary>
file sealed class SyncProgress(Action<string> action) : IProgress<string>
{
    public void Report(string value) => action(value);
}
