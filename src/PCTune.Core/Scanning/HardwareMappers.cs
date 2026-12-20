using System.Globalization;
using PCTune.Core.Models;

namespace PCTune.Core.Scanning;

/// <summary>Traducción de códigos WMI/SMBIOS a modelos. Funciones puras (testeables sin hardware).</summary>
public static class HardwareMappers
{
    public static CpuVendor CpuVendorFrom(string? manufacturer, string? name)
    {
        var s = $"{manufacturer} {name}";
        if (s.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return CpuVendor.Intel;
        if (s.Contains("AMD", StringComparison.OrdinalIgnoreCase)) return CpuVendor.Amd;
        return string.IsNullOrWhiteSpace(s) ? CpuVendor.Unknown : CpuVendor.Other;
    }

    /// <summary>Usa el Vendor ID PCI del PnP ID (más fiable que el nombre) y, si falta, el texto del fabricante.</summary>
    public static GpuVendor GpuVendorFrom(string? pnpDeviceId, string? adapterCompatibility)
    {
        var id = pnpDeviceId?.ToUpperInvariant() ?? "";
        if (id.Contains("VEN_10DE")) return GpuVendor.Nvidia;
        if (id.Contains("VEN_1002") || id.Contains("VEN_1022")) return GpuVendor.Amd;
        if (id.Contains("VEN_8086")) return GpuVendor.Intel;
        if (id.Contains("VEN_1414")) return GpuVendor.Microsoft;

        var c = adapterCompatibility ?? "";
        if (c.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Nvidia;
        if (c.Contains("AMD", StringComparison.OrdinalIgnoreCase) || c.Contains("Advanced Micro", StringComparison.OrdinalIgnoreCase) || c.Contains("ATI", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Amd;
        if (c.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Intel;
        if (c.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Microsoft;
        return string.IsNullOrWhiteSpace(c) && id.Length == 0 ? GpuVendor.Unknown : GpuVendor.Other;
    }

    /// <summary>Tipo de memoria según SMBIOS (tabla 17, campo Memory Type).</summary>
    public static MemoryType MemoryTypeFromSmbios(uint? code) => code switch
    {
        24 => MemoryType.DDR3,
        26 => MemoryType.DDR4,
        34 => MemoryType.DDR5,
        29 => MemoryType.LPDDR3,
        30 => MemoryType.LPDDR4,
        35 => MemoryType.LPDDR5,
        null or 0 or 2 => MemoryType.Unknown,
        _ => MemoryType.Other,
    };

    public static string? MemoryFormFactor(ushort? code) => code switch
    {
        8 => "DIMM",
        12 => "SO-DIMM",
        null or 0 => null,
        _ => $"Tipo {code}",
    };

    public static DiskMediaType DiskMediaFromMsft(ushort? code) => code switch
    {
        3 => DiskMediaType.Hdd,
        4 => DiskMediaType.Ssd,
        5 => DiskMediaType.Scm,
        _ => DiskMediaType.Unknown,
    };

    public static DiskBusType DiskBusFromMsft(ushort? code) => code switch
    {
        11 => DiskBusType.Sata,
        17 => DiskBusType.Nvme,
        7 => DiskBusType.Usb,
        10 => DiskBusType.Sas,
        1 => DiskBusType.Scsi,
        3 => DiskBusType.Ata,
        8 => DiskBusType.Raid,
        12 => DiskBusType.Sd,
        15 or 16 => DiskBusType.Virtual,
        null or 0 => DiskBusType.Unknown,
        _ => DiskBusType.Other,
    };

    public static DiskBusType DiskBusFromInterfaceType(string? interfaceType) => interfaceType?.ToUpperInvariant() switch
    {
        "IDE" => DiskBusType.Ata,
        "SCSI" => DiskBusType.Scsi,
        "USB" => DiskBusType.Usb,
        null => DiskBusType.Unknown,
        _ => DiskBusType.Other,
    };

    public static DiskHealth DiskHealthFromMsft(ushort? code) => code switch
    {
        0 => DiskHealth.Healthy,
        1 => DiskHealth.Warning,
        2 => DiskHealth.Unhealthy,
        _ => DiskHealth.Unknown,
    };

    /// <summary>Tipos de chasis SMBIOS que corresponden a portátiles, tabletas y convertibles.</summary>
    public static bool IsLaptopChassis(IEnumerable<ushort> chassisTypes) =>
        chassisTypes.Any(t => t is 8 or 9 or 10 or 11 or 14 or 30 or 31 or 32);

    /// <summary>Descripción del código de error del Administrador de dispositivos.</summary>
    public static string ProblemCodeDescription(uint code) => code switch
    {
        1 => "El dispositivo no está configurado correctamente (código 1).",
        3 => "El driver está dañado o el sistema tiene poca memoria (código 3).",
        10 => "El dispositivo no puede iniciarse (código 10).",
        12 => "No hay recursos libres suficientes (código 12).",
        14 => "Requiere reiniciar el equipo (código 14).",
        18 => "Hay que reinstalar los drivers (código 18).",
        19 => "Configuración del registro dañada (código 19).",
        21 => "Windows está quitando el dispositivo (código 21).",
        22 => "El dispositivo está deshabilitado (código 22).",
        24 => "Dispositivo no presente o drivers incompletos (código 24).",
        28 => "Los drivers no están instalados (código 28).",
        31 => "Windows no puede cargar los drivers (código 31).",
        39 => "Driver dañado o ausente (código 39).",
        43 => "Windows detuvo el dispositivo porque informó de problemas (código 43).",
        52 => "No se pudo verificar la firma digital del driver (código 52).",
        _ => $"Error del Administrador de dispositivos (código {code}).",
    };

    /// <summary>Tamaño legible. <paramref name="binary"/> = potencias de 1024 (RAM/VRAM); si no, 1000 (discos).</summary>
    public static string FormatSize(ulong bytes, bool binary)
    {
        double unit = binary ? 1024 : 1000;
        string[] names = ["B", "KB", "MB", "GB", "TB", "PB"];
        double v = bytes;
        int i = 0;
        while (v >= unit && i < names.Length - 1) { v /= unit; i++; }
        var fmt = v >= 100 || i == 0 ? "0" : v >= 10 ? "0.#" : "0.##";
        return v.ToString(fmt, CultureInfo.CurrentCulture) + " " + names[i];
    }
}
