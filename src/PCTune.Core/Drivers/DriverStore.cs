using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PCTune.Core.Topology.Interop;

namespace PCTune.Core.Drivers;

/// <summary>Un paquete de driver de terceros del almacén de Windows (oemN.inf).</summary>
public sealed record DriverPackage(
    string PublishedName,
    string OriginalName,
    string Provider,
    string Class,
    DateTime? Date,
    string? Version);

public enum CleanupReason { None, OldVersion, DeviceGone, Unused }

/// <summary>Paquete con su uso por dispositivos y, si procede, por qué se podría quitar.</summary>
public sealed record DriverPackageStatus(
    DriverPackage Package,
    int PresentDevices,
    int AbsentDevices,
    DateTime? LastSeen,
    CleanupReason Reason,
    string Explanation,
    List<string> Devices);

/// <summary>
/// Lee el almacén de drivers sin privilegios: los INF de C:\Windows\INF\oem*.inf, el nombre original desde
/// HKLM\SYSTEM\DriverDatabase y qué dispositivos (conectados o no) usan cada paquete.
/// </summary>
public static partial class DriverStore
{
    public static List<DriverPackage> Packages()
    {
        var infDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");
        var list = new List<DriverPackage>();
        foreach (var file in Directory.EnumerateFiles(infDir, "oem*.inf"))
        {
            var name = Path.GetFileName(file).ToLowerInvariant();
            if (!OemName().IsMatch(name)) continue;
            try { list.Add(ParseInf(name, File.ReadAllLines(file), OriginalName(name))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list.OrderBy(p => p.Class).ThenBy(p => p.OriginalName).ThenBy(p => p.Date).ToList();
    }

    /// <summary>Estado de cada paquete: en uso, solo por dispositivos desconectados, versión antigua o sin uso.</summary>
    public static List<DriverPackageStatus> Analyze(int goneDays = 180) =>
        DriverCleanup.Analyze(Packages(), DeviceTree.EnumerateDriverUse(), DateTime.Now, goneDays);

    internal static DriverPackage ParseInf(string publishedName, IEnumerable<string> lines, string? original)
    {
        var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var version = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? section = null;
        foreach (var raw in lines)
        {
            var line = raw.Split(';')[0].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1].Trim(); continue; }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim().Trim('"');
            if (section?.Equals("Version", StringComparison.OrdinalIgnoreCase) == true) version[key] = value;
            else if (section?.Equals("Strings", StringComparison.OrdinalIgnoreCase) == true) strings.TryAdd(key, value);
        }

        string Resolve(string? v) => v is null ? "" : TokenRegex().Replace(v, m => strings.TryGetValue(m.Groups[1].Value, out var s) ? s : m.Value);

        DateTime? date = null;
        string? ver = null;
        if (version.TryGetValue("DriverVer", out var dv))
        {
            var parts = dv.Split(',', StringSplitOptions.TrimEntries);
            if (DateTime.TryParseExact(parts[0], ["MM/dd/yyyy", "M/d/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) date = d;
            if (parts.Length > 1) ver = parts[1];
        }
        // Si Windows no tiene registrado el nombre original, se usa el catálogo del INF (p. ej. nvhda.cat → nvhda.inf).
        var catalog = version.FirstOrDefault(kv => kv.Key.StartsWith("CatalogFile", StringComparison.OrdinalIgnoreCase)).Value;
        var fallback = string.IsNullOrWhiteSpace(catalog) ? publishedName : Path.ChangeExtension(Resolve(catalog), ".inf").ToLowerInvariant();
        return new DriverPackage(publishedName, original ?? fallback, Resolve(version.GetValueOrDefault("Provider")),
            Resolve(version.GetValueOrDefault("Class")), date, ver);
    }

    /// <summary>"oem12.inf" → "nvhda.inf" (de la carpeta del almacén "nvhda.inf_amd64_…").</summary>
    private static string? OriginalName(string published)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\DriverDatabase\DriverInfFiles\{published}");
            var folder = (key?.GetValue(null) as string[])?.FirstOrDefault() ?? key?.GetValue(null) as string;
            if (folder is null) return null;
            var i = folder.IndexOf(".inf_", StringComparison.OrdinalIgnoreCase);
            return i > 0 ? folder[..(i + 4)].ToLowerInvariant() : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { return null; }
    }

    public static bool IsValidPublishedName(string name) => OemName().IsMatch(name);

    [GeneratedRegex(@"^oem\d{1,5}\.inf$", RegexOptions.IgnoreCase)]
    private static partial Regex OemName();

    [GeneratedRegex(@"%([^%]+)%")]
    private static partial Regex TokenRegex();
}

/// <summary>Reglas de limpieza (funciones puras). Nunca se propone quitar un paquete que use un dispositivo conectado.</summary>
public static class DriverCleanup
{
    /// <summary>Clases que nunca se proponen: arranque, almacenamiento, firmware y componentes del sistema.</summary>
    public static readonly HashSet<string> ProtectedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "HDC", "SCSIAdapter", "DiskDrive", "Volume", "VolumeSnapshot", "Processor", "Firmware", "Computer",
        "SoftwareComponent", "Extension", "SecurityDevices", "Battery",
    };

    /// <summary>
    /// Clases de periféricos que se conectan y desconectan. Un paquete «sin uso» solo se propone si es de una de
    /// estas: los de otras clases (servicios de red, filtros, componentes de audio…) pueden usarlos programas sin
    /// que haya un dispositivo, y quitarlos los rompería (p. ej. la red de VirtualBox).
    /// </summary>
    public static readonly HashSet<string> PeripheralClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "HIDClass", "Camera", "Image", "MEDIA", "Modem", "Ports", "USB", "USBDevice", "WPD", "Printer", "Monitor",
        "SmartCardReader", "Biometric", "Sensor", "Mouse", "Keyboard", "XnaComposite", "AndroidUsbDeviceClass",
    };

    internal static List<DriverPackageStatus> Analyze(List<DriverPackage> packages, List<DeviceTree.DriverUse> devices, DateTime now, int goneDays)
    {
        var byInf = devices.Where(d => d.InfPath is not null)
            .GroupBy(d => d.InfPath!.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.ToList());

        // Versión más reciente de cada driver original (mismo nombre y proveedor).
        var newest = packages.GroupBy(p => (p.OriginalName.ToLowerInvariant(), p.Provider.ToLowerInvariant()))
            .ToDictionary(g => g.Key, g => g.Max(p => p.Date ?? DateTime.MinValue));

        var result = new List<DriverPackageStatus>();
        foreach (var p in packages)
        {
            var users = byInf.GetValueOrDefault(p.PublishedName.ToLowerInvariant()) ?? [];
            var present = users.Count(d => d.IsPresent);
            var absent = users.Count - present;
            var lastSeen = users.Where(d => !d.IsPresent).Select(d => d.LastRemoval ?? d.LastArrival).Where(d => d is not null).DefaultIfEmpty(null).Max();
            var names = users.Select(d => d.Name).Distinct().Take(5).ToList();

            CleanupReason reason;
            string why;
            if (present > 0)
                (reason, why) = (CleanupReason.None, "En uso por un dispositivo conectado.");
            else if (ProtectedClasses.Contains(p.Class))
                (reason, why) = (CleanupReason.None, "Clase del sistema: PCTune no propone quitarlo.");
            else if (absent > 0)
            {
                var days = lastSeen is { } ls ? (now - ls).TotalDays : double.MaxValue;
                (reason, why) = days >= goneDays
                    ? (CleanupReason.DeviceGone, lastSeen is { } l ? $"Solo lo usa un dispositivo desconectado desde el {l:d} ({(int)days} días)." : "Solo lo usa un dispositivo desconectado (fecha desconocida).")
                    : (CleanupReason.None, $"Su dispositivo se conectó hace {(int)days} días.");
            }
            else if ((p.Date ?? DateTime.MinValue) < newest[(p.OriginalName.ToLowerInvariant(), p.Provider.ToLowerInvariant())])
                (reason, why) = (CleanupReason.OldVersion, "Versión antigua: hay una versión más reciente del mismo driver en el almacén y ningún dispositivo usa esta.");
            else if (PeripheralClasses.Contains(p.Class))
                (reason, why) = (CleanupReason.Unused, "Ningún dispositivo lo usa. Puede ser de un periférico que conectas de vez en cuando.");
            else
                (reason, why) = (CleanupReason.None, "Sin dispositivo, pero puede usarlo un programa o servicio: PCTune no lo propone.");

            result.Add(new DriverPackageStatus(p, present, absent, lastSeen, reason, why, names));
        }
        return result;
    }
}
