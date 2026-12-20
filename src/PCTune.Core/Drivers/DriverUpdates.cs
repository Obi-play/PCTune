using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using PCTune.Core.Models;

namespace PCTune.Core.Drivers;

/// <summary>Driver que ofrece Windows Update para un dispositivo de este equipo.</summary>
public sealed record WindowsUpdateDriver(string Title, string? Provider, string? Class, DateTime? Date, string? HardwareId);

/// <summary>Dónde actualizar el driver de un componente: siempre una fuente oficial.</summary>
public sealed record DriverSource(string Device, string Category, string? InstalledVersion, DateTime? InstalledDate, string Vendor, string Url, string? Hint);

public sealed class DriverLinks
{
    public sealed class Board { public string Match { get; set; } = ""; public string Name { get; set; } = ""; public string Url { get; set; } = ""; }
    public sealed class Vendor { public string Name { get; set; } = ""; public List<string> VendorIds { get; set; } = []; public string Url { get; set; } = ""; public string? Tool { get; set; } }

    public int Schema { get; set; } = 1;
    public List<Board> Boards { get; set; } = [];
    public List<Vendor> Vendors { get; set; } = [];

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static DriverLinks Parse(string json) => JsonSerializer.Deserialize<DriverLinks>(json, Options) ?? new DriverLinks();

    public static DriverLinks LoadDefault()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "drivers.json");
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : new DriverLinks();
    }
}

public static partial class DriverUpdates
{
    /// <summary>
    /// Busca drivers pendientes en Windows Update (Windows Update Agent, sin privilegios). Para instalarlos se abre
    /// Configuración > Windows Update > Actualizaciones opcionales: los instala Windows, firmados por Microsoft.
    /// </summary>
    public static List<WindowsUpdateDriver> SearchWindowsUpdate()
    {
        var type = Type.GetTypeFromProgID("Microsoft.Update.Session") ?? throw new InvalidOperationException("Windows Update Agent no está disponible.");
        dynamic session = Activator.CreateInstance(type)!;
        try
        {
            dynamic searcher = session.CreateUpdateSearcher();
            dynamic result = searcher.Search("IsInstalled=0 and Type='Driver'");
            var list = new List<WindowsUpdateDriver>();
            int count = result.Updates.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic u = result.Updates.Item(i);
                object? rawDate = u.DriverVerDate;
                list.Add(new WindowsUpdateDriver(Convert.ToString(u.Title) ?? "", Convert.ToString(u.DriverProvider), Convert.ToString(u.DriverClass),
                    rawDate is DateTime dt ? dt : (DateTime?)null, Convert.ToString(u.DriverHardwareID)));
            }
            return list;
        }
        catch (COMException e)
        {
            throw new InvalidOperationException($"No se pudo consultar Windows Update (0x{e.HResult:X8}). Comprueba la conexión a internet.", e);
        }
        finally
        {
            Marshal.FinalReleaseComObject(session);
        }
    }


    /// <summary>Fuentes oficiales para los componentes principales: placa, gráfica, red, audio y periféricos USB.</summary>
    public static List<DriverSource> Sources(HardwareReport hw, DriverLinks links)
    {
        var result = new List<DriverSource>();
        if (hw.Board is { } b && links.Boards.FirstOrDefault(x => Safe(b.Manufacturer ?? "", x.Match)) is { } board)
        {
            var model = BoardModel(b.Product);
            var url = board.Url.Replace("{model-dashes}", Uri.EscapeDataString(model.Replace(' ', '-'))).Replace("{model}", Uri.EscapeDataString(model));
            result.Add(new DriverSource($"{board.Name} {model}", "Placa base (chipset, audio, red, BIOS)", b.BiosVersion is null ? null : $"BIOS {b.BiosVersion}", b.BiosDate,
                board.Name, url, "La web de la placa tiene los drivers probados para tu modelo. Las BIOS se actualizan con la herramienta del fabricante, nunca desde PCTune."));
        }

        var wanted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Display"] = "Gráfica", ["Net"] = "Red", ["MEDIA"] = "Audio", ["Bluetooth"] = "Bluetooth",
            ["Mouse"] = "Ratón", ["Keyboard"] = "Teclado", ["HIDClass"] = "Periférico",
        };
        foreach (var d in hw.Drivers.Where(d => d.DeviceClass is not null && wanted.ContainsKey(d.DeviceClass) && d.HardwareId is not null))
        {
            var vid = VendorId(d.HardwareId!);
            if (vid is null || links.Vendors.FirstOrDefault(v => v.VendorIds.Contains(vid, StringComparer.OrdinalIgnoreCase)) is not { } vendor) continue;
            if (result.Any(r => r.Device == d.DeviceName)) continue;
            // Periféricos (ratón, teclado, auriculares…): una sola entrada por fabricante, que enlaza a su software.
            if (d.DeviceClass!.ToUpperInvariant() is "HIDCLASS" or "MOUSE" or "KEYBOARD")
            {
                var existing = result.FindIndex(r => r.Category == "Periféricos" && r.Vendor == vendor.Name);
                if (existing >= 0) continue;
                result.Add(new DriverSource($"Periféricos {vendor.Name}", "Periféricos", null, null, vendor.Name, vendor.Url,
                    vendor.Tool ?? $"Software oficial de {vendor.Name} para tus periféricos (firmware, perfiles y drivers)."));
                continue;
            }
            // Audio y red de Microsoft genéricos o virtuales no interesan.
            if (d.Provider?.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) == true && d.DeviceClass!.ToUpperInvariant() is "NET" or "MEDIA" && vid is not ("10EC" or "8086")) continue;
            result.Add(new DriverSource(d.DeviceName, wanted[d.DeviceClass!], d.Version, d.Date, vendor.Name, vendor.Url, vendor.Tool));
        }
        return result;
    }

    /// <summary>"B450-A PRO MAX (MS-7B86)" → "B450-A PRO MAX".</summary>
    internal static string BoardModel(string? product) =>
        string.IsNullOrWhiteSpace(product) ? "" : ParenRegex().Replace(product, "").Trim();

    /// <summary>VEN_10DE / VID_046D del identificador de hardware.</summary>
    internal static string? VendorId(string hardwareId)
    {
        var m = VendorRegex().Match(hardwareId);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    private static bool Safe(string input, string pattern)
    {
        try { return Regex.IsMatch(input, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)); }
        catch (ArgumentException) { return false; }
    }

    [GeneratedRegex(@"\s*\([^)]*\)")]
    private static partial Regex ParenRegex();

    [GeneratedRegex(@"(?:VEN|VID)_([0-9A-Fa-f]{4})")]
    private static partial Regex VendorRegex();
}
