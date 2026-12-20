using System.Text.Json;
using System.Text.RegularExpressions;

namespace PCTune.Core.Topology;

/// <summary>
/// Base de datos editable (data/chipsets.json) para estimar si un dispositivo cuelga de la CPU o del chipset,
/// la generación máxima de los slots y las GPUs que tienen menos carriles de los que anuncian.
/// </summary>
public sealed class ChipsetDatabase
{
    public int Schema { get; set; } = 1;
    public AmdSection Amd { get; set; } = new();
    public IntelSection Intel { get; set; } = new();
    public List<NarrowGpu> NarrowGpus { get; set; } = [];

    public sealed class AmdSection
    {
        /// <summary>Vendor IDs de los conmutadores PCIe que actúan como chipset (Promontory).</summary>
        public List<string> ChipsetSwitchVendors { get; set; } = ["1022"];
        public List<AmdChipset> Chipsets { get; set; } = [];
    }

    public sealed class AmdChipset
    {
        public string Name { get; set; } = "";
        public List<string> UpstreamDeviceIds { get; set; } = [];
        public int? DownstreamMaxGen { get; set; }
        public int? CpuSlotsMaxGen { get; set; }
        public bool Verified { get; set; }
        public string? Notes { get; set; }
    }

    public sealed class IntelSection
    {
        public List<IntelCpuPort> CpuRootPorts { get; set; } = [];
    }

    public sealed class IntelCpuPort
    {
        public string DeviceId { get; set; } = "";
        public string Name { get; set; } = "";
        public int? MaxGen { get; set; }
        public bool Verified { get; set; }
    }

    public sealed class NarrowGpu
    {
        public string Pattern { get; set; } = "";
        public int Lanes { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static ChipsetDatabase Parse(string json) =>
        JsonSerializer.Deserialize<ChipsetDatabase>(json, Options) ?? new ChipsetDatabase();

    /// <summary>Carga data/chipsets.json junto al ejecutable. Si no existe, base vacía (todo será "probablemente").</summary>
    public static ChipsetDatabase LoadDefault(ICollection<Models.ScanIssue>? issues = null)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "chipsets.json");
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : new ChipsetDatabase();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            issues?.Add(new Models.ScanIssue("Base de datos de chipsets", e.Message));
            return new ChipsetDatabase();
        }
    }

    public bool IsAmdChipsetSwitchVendor(string? vendor) =>
        vendor is not null && Amd.ChipsetSwitchVendors.Contains(vendor, StringComparer.OrdinalIgnoreCase);

    public AmdChipset? FindAmdChipset(string? deviceId) =>
        deviceId is null ? null : Amd.Chipsets.FirstOrDefault(c => c.UpstreamDeviceIds.Contains(deviceId, StringComparer.OrdinalIgnoreCase));

    public IntelCpuPort? FindIntelCpuPort(string? deviceId) =>
        deviceId is null ? null : Intel.CpuRootPorts.FirstOrDefault(p => p.DeviceId.Equals(deviceId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Carriles reales de una GPU que anuncia más de los que tiene cableados (p. ej. RTX 5060 Ti: x8).</summary>
    public int? GpuLanes(string name)
    {
        foreach (var g in NarrowGpus)
        {
            try
            {
                if (Regex.IsMatch(name, g.Pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100))) return g.Lanes;
            }
            catch (ArgumentException) { } // patrón inválido en el JSON: se ignora
        }
        return null;
    }
}
