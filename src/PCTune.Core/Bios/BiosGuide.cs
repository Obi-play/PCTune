using System.Text.RegularExpressions;
using PCTune.Core.Models;
using PCTune.Core.Profiles;

namespace PCTune.Core.Bios;

public enum BiosStatus { Missing, Unknown, Done }

public sealed record BiosCheck(BiosStatus Status, string Evidence);

public sealed record GuideItem(string Id, string Name, string Why, BiosStatus Status, string Evidence, List<BiosStep> Steps, string? Warning);

public sealed record BiosGuide(
    string ProfileName,
    string Board,
    string BiosVersion,
    string Cpu,
    BoardGuide Vendor,
    bool BoardKnown,
    List<GuideItem> Todo,
    List<GuideItem> Done,
    DateTimeOffset Created);

/// <summary>
/// Decide qué ajustes de BIOS ya están bien mirando lo que Windows deja ver. Si no se puede saber,
/// el ajuste aparece como "comprobar". PCTune nunca lee ni escribe la BIOS directamente.
/// </summary>
public static partial class BiosStatusDetector
{
    public static BiosCheck Detect(string id, HardwareReport hw, int? bar1MiB)
    {
        var fw = hw.Firmware;
        switch (id)
        {
            case "xmp":
                return Xmp(hw.Memory);

            case "above4g":
            case "rebar":
                return bar1MiB switch
                {
                    >= 1024 => new(BiosStatus.Done, $"La GPU expone {bar1MiB / 1024.0:0.#} GB de BAR1: Resizable BAR está activo."),
                    > 0 => new(BiosStatus.Missing, $"La GPU expone solo {bar1MiB} MB de BAR1: Resizable BAR está desactivado."),
                    _ => new(BiosStatus.Unknown, "No se puede comprobar desde Windows en esta GPU."),
                };

            case "csm-off":
                return fw?.BootMode switch
                {
                    BootMode.Legacy => new(BiosStatus.Missing, "Windows arranca en modo Legacy (CSM activo)."),
                    BootMode.Uefi when fw.SecureBoot == SecureBootState.Enabled || bar1MiB >= 1024 =>
                        new(BiosStatus.Done, "Arranque UEFI con Secure Boot o Resizable BAR activos: CSM está desactivado."),
                    BootMode.Uefi => new(BiosStatus.Unknown, "Windows arranca en UEFI; CSM puede seguir activado."),
                    _ => new(BiosStatus.Unknown, "No se pudo leer el modo de arranque."),
                };

            case "secure-boot-tpm":
                if (fw is null) return new(BiosStatus.Unknown, "No se pudo leer el estado del firmware.");
                var sb = fw.SecureBoot == SecureBootState.Enabled;
                var tpm = fw.Tpm.Present == true && fw.Tpm.Version == "2.0";
                return sb && tpm
                    ? new(BiosStatus.Done, "Secure Boot activo y TPM 2.0 presente.")
                    : new(BiosStatus.Missing, $"Secure Boot: {(sb ? "activo" : "no activo")}. TPM 2.0: {(tpm ? "presente" : "no detectado")}.");

            case "virtualization":
                return fw?.Virtualization switch
                {
                    VirtualizationState.Enabled or VirtualizationState.EnabledHypervisorRunning => new(BiosStatus.Done, "La virtualización está activada."),
                    VirtualizationState.Disabled => new(BiosStatus.Missing, "La virtualización está desactivada en el firmware."),
                    _ => new(BiosStatus.Unknown, "No se pudo leer el estado de la virtualización."),
                };

            case "ahci":
                var sata = hw.Drivers.Where(d => string.Equals(d.DeviceClass, "HDC", StringComparison.OrdinalIgnoreCase)).Select(d => d.DeviceName).ToList();
                if (sata.Any(n => n.Contains("RAID", StringComparison.OrdinalIgnoreCase)))
                    return new(BiosStatus.Missing, "El controlador SATA funciona en modo RAID. ¡Cuidado! Lee el aviso antes de cambiarlo.");
                return sata.Any(n => n.Contains("AHCI", StringComparison.OrdinalIgnoreCase))
                    ? new(BiosStatus.Done, "El controlador SATA funciona en modo AHCI.")
                    : new(BiosStatus.Unknown, "No se pudo identificar el modo del controlador SATA.");

            default:
                return new(BiosStatus.Unknown, "No se puede comprobar desde Windows: revísalo en la BIOS.");
        }
    }

    /// <summary>
    /// Velocidad del kit deducida del número de pieza (p. ej. KHX3200C16 → 3200) frente a la velocidad configurada.
    /// Es una estimación: algunos números de pieza no incluyen la velocidad.
    /// </summary>
    internal static BiosCheck Xmp(MemoryInfo? memory)
    {
        if (memory is not { Modules.Count: > 0 }) return new(BiosStatus.Unknown, "No se pudo leer la memoria.");
        var rated = memory.Modules.Select(m => RatedFromPart(m.PartNumber)).Where(r => r is not null).Select(r => r!.Value).DefaultIfEmpty(0).Min();
        var configured = memory.Modules.Select(m => m.ConfiguredSpeedMTs ?? m.RatedSpeedMTs ?? 0).DefaultIfEmpty(0u).Min();
        if (rated == 0 || configured == 0)
            return new(BiosStatus.Unknown, "No se pudo deducir la velocidad anunciada del kit: comprueba XMP/EXPO en la BIOS.");
        if (configured >= rated - 100)
            return new(BiosStatus.Done, $"La RAM funciona a {configured} MT/s y el kit anuncia {rated} MT/s: XMP/EXPO probablemente activo.");
        return new(BiosStatus.Missing, $"La RAM funciona a {configured} MT/s pero el kit anuncia {rated} MT/s: XMP/EXPO probablemente desactivado.");
    }

    internal static int? RatedFromPart(string? part)
    {
        if (part is null) return null;
        foreach (Match m in SpeedInPart().Matches(part))
            if (int.TryParse(m.Value, out var v) && v is >= 1600 and <= 9600) return v;
        return null;
    }

    [GeneratedRegex(@"(?<!\d)\d{4}(?!\d)")]
    private static partial Regex SpeedInPart();
}

/// <summary>Monta la guía: solo los ajustes del perfil que faltan o que no se pueden comprobar, en un orden seguro.</summary>
public static class BiosGuideBuilder
{
    /// <summary>Orden recomendado: primero modo de arranque, luego lo que depende de él, y al final la memoria (XMP), que puede requerir pruebas.</summary>
    private static readonly string[] Order =
    [
        "csm-off", "secure-boot-tpm", "above4g", "rebar", "virtualization", "ahci",
        "amd-cppc", "intel-defaults", "cpu-power-default", "amd-eco", "ac-power-loss", "wol", "fan-curve", "fan-silent", "xmp",
    ];

    public static BiosGuide Build(ProfileDefinition profile, ProfileCatalog catalog, HardwareReport hw, BoardDatabase db, int? bar1MiB)
    {
        var plan = ProfilePlanner.Build(profile, catalog, hw, _ => NoTweak.Instance);
        var (vendorGuide, known) = db.Resolve(hw.Board, hw.Computer);
        var cpu = hw.Cpus.FirstOrDefault();
        var vendor = cpu?.Vendor ?? CpuVendor.Unknown;

        var items = plan.Bios
            .OrderBy(b => Array.IndexOf(Order, b.Id) is var i && i >= 0 ? i : 99)
            .Select(b =>
            {
                var check = BiosStatusDetector.Detect(b.Id, hw, bar1MiB);
                var steps = db.StepsFor(vendorGuide, hw.Board?.Product, b.Id, vendor);
                return new GuideItem(b.Id, b.Name, b.Detail, check.Status, check.Evidence, steps, WarningFor(b.Id, hw));
            })
            .ToList();

        return new BiosGuide(
            profile.Name,
            $"{hw.Board?.Manufacturer} {hw.Board?.Product}".Trim(),
            hw.Board?.BiosVersion ?? "desconocida",
            cpu?.Name ?? "desconocida",
            vendorGuide,
            known,
            items.Where(i => i.Status != BiosStatus.Done).ToList(),
            items.Where(i => i.Status == BiosStatus.Done).ToList(),
            DateTimeOffset.Now);
    }

    private static string? WarningFor(string id, HardwareReport hw) => id switch
    {
        "csm-off" when hw.Firmware?.BootMode == BootMode.Legacy =>
            "Windows está instalado en modo Legacy (disco MBR). Si desactivas CSM sin más, NO arrancará. Antes convierte el disco con la herramienta MBR2GPT de Microsoft y haz copia de seguridad.",
        "ahci" => "Si Windows ya está instalado en modo RAID o IDE, cambiar a AHCI puede impedir el arranque. Antes, arranca Windows una vez en modo seguro (bcdedit /set {current} safeboot minimal), cambia a AHCI y quita el modo seguro.",
        "xmp" when hw.Memory?.Modules.Count >= 4 =>
            "Tienes 4 módulos: XMP/EXPO es menos estable. Si hay fallos, baja un escalón la velocidad. Haz una prueba de estrés de RAM después.",
        "xmp" => "XMP/EXPO cuenta como overclock de memoria. Haz una prueba de estrés de RAM después.",
        "rebar" => "Necesita Above 4G Decoding activado y CSM desactivado. Si la opción no aparece, actualiza la BIOS con la herramienta del fabricante.",
        "intel-defaults" => "Actualiza antes la BIOS con la herramienta oficial del fabricante: las versiones recientes incluyen el microcódigo que corrige la degradación de 13.ª y 14.ª generación.",
        "secure-boot-tpm" => "Secure Boot requiere CSM desactivado. Si Secure Boot no se activa, elige «Restore Factory Keys» / «Install default keys» en el mismo menú.",
        _ => null,
    };

    /// <summary>Ajuste ficticio: la guía no necesita leer el estado de Windows.</summary>
    private sealed class NoTweak : ITweak
    {
        public static readonly NoTweak Instance = new();
        public TweakId Id => TweakId.PowerPlan;
        public TweakScope Scope => TweakScope.User;
        public string Name => "";
        public bool RequiresReboot => false;
        public IReadOnlyCollection<string> AllowedTargets => [];
        public string? ReadRaw() => null;
        public string? ToRaw(string target) => null;
        public bool Matches(string? raw, string target) => false;
        public string Display(string? raw) => "";
        public string DisplayTarget(string target) => "";
        public string? Unavailable(string target) => null;
        public bool IsValidRaw(string? raw) => false;
        public void WriteRaw(string? raw) { }
    }
}
