using System.Text.RegularExpressions;
using PCTune.Core.Models;

namespace PCTune.Core.Profiles;

/// <summary>
/// Construye lo que se enseña antes de aplicar un perfil: qué cambia en Windows (de → a), qué ajustes de BIOS
/// faltan revisar, comprobaciones automáticas y cambios guiados. Solo lee; no cambia nada.
/// </summary>
public static partial class ProfilePlanner
{
    public static ProfilePlan Build(ProfileDefinition profile, ProfileCatalog catalog, HardwareReport? hw, Func<TweakId, ITweak>? tweakFactory = null)
    {
        var factory = tweakFactory ?? (id => Tweaks.Create(id));
        var windows = new List<PlanItem>();
        foreach (var w in profile.Windows)
        {
            var tweak = factory(w.Tweak);
            string? raw = null, unavailable;
            try
            {
                unavailable = tweak.Unavailable(w.Target);
                raw = tweak.ReadRaw();
            }
            catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException)
            {
                unavailable = "No se pudo leer el estado actual: " + e.Message;
            }
            windows.Add(new PlanItem(w.Tweak, tweak.Name, tweak.Scope, w.Target, raw, tweak.Display(raw), tweak.DisplayTarget(w.Target),
                unavailable is null && tweak.Matches(raw, w.Target), w.Optional, w.Warning, tweak.RequiresReboot, unavailable));
        }

        var bios = profile.Bios
            .Where(id => catalog.BiosSettings.ContainsKey(id))
            .Select(id => (id, s: catalog.BiosSettings[id]))
            .Where(x => ConditionHolds(x.s.Condition, hw))
            .Select(x => new BiosItem(x.id, x.s.Name, x.s.Detail))
            .ToList();

        var checks = profile.Checks.SelectMany(c => Check(c, hw)).ToList();
        foreach (var note in profile.Notes) checks.Add(new CheckItem(FindingSeverity.Info, "Nota del perfil", note));

        var guided = profile.Guided.Where(catalog.Guided.ContainsKey).Select(g => catalog.Guided[g]).ToList();
        return new ProfilePlan(profile, windows, bios, checks, guided);
    }

    /// <summary>Intel de 13.ª/14.ª generación (Core i3/i5/i7/i9 13xxx-14xxx).</summary>
    internal static bool IsIntel1314(string? cpu) => cpu is not null && Intel1314().IsMatch(cpu);

    private static bool ConditionHolds(string? condition, HardwareReport? hw)
    {
        var cpu = hw?.Cpus.FirstOrDefault();
        return condition switch
        {
            null or "" => true,
            "amd" => cpu is null || cpu.Vendor == CpuVendor.Amd,
            "intel" => cpu is null || cpu.Vendor == CpuVendor.Intel,
            "intel-13-14" => cpu is null ? true : IsIntel1314(cpu.Name),
            _ => true,
        };
    }

    internal static IEnumerable<CheckItem> Check(string id, HardwareReport? hw)
    {
        var fw = hw?.Firmware;
        switch (id)
        {
            case "virtualization":
                if (fw?.Virtualization == VirtualizationState.Disabled)
                    yield return new(FindingSeverity.Warning, "Virtualización desactivada", "Actívala en la BIOS (Intel VT-x / AMD SVM). Ver la lista de ajustes de BIOS.");
                else if (fw?.Virtualization is VirtualizationState.Enabled or VirtualizationState.EnabledHypervisorRunning)
                    yield return new(FindingSeverity.Info, "Virtualización activada", "WSL2, Docker y las máquinas virtuales pueden funcionar.");
                break;

            case "hyperv-edition":
                if (hw?.Os?.IsHomeEdition == true)
                    yield return new(FindingSeverity.Info, "Windows Home", "WSL2 y Docker Desktop funcionan; Hyper-V y Windows Sandbox requieren Windows Pro.");
                else if (hw?.Os is not null)
                    yield return new(FindingSeverity.Info, $"Windows {hw.Os.Edition}", "Admite WSL2, Docker e Hyper-V.");
                break;

            case "anticheat":
                if (fw is null) break;
                var secureOk = fw.SecureBoot == SecureBootState.Enabled;
                var tpmOk = fw.Tpm.Present == true && fw.Tpm.Version == "2.0";
                yield return secureOk && tpmOk
                    ? new(FindingSeverity.Info, "Secure Boot y TPM 2.0 activos", "Listo para Vanguard (Valorant, League of Legends) en Windows 11.")
                    : new(FindingSeverity.Warning, "Vanguard necesita Secure Boot y TPM 2.0",
                        $"Secure Boot: {(secureOk ? "activo" : "no activo")}; TPM 2.0: {(tpmOk ? "activo" : "no activo")}. Actívalos en la BIOS si juegas a Valorant o League of Legends en Windows 11.");
                break;

            case "ram-modules":
                if (hw?.Memory is { } mem && mem.Modules.Count >= 4)
                    yield return new(FindingSeverity.Warning, $"{mem.Modules.Count} módulos de RAM",
                        "XMP/EXPO cuenta como overclock y con 4 módulos es menos estable: si falla la prueba de estrés, baja un escalón la velocidad.");
                break;

            case "rebar-support":
                if (hw is null) break;
                yield return RebarSupport(hw);
                break;

            case "stress-after":
                yield return new(FindingSeverity.Info, "Prueba de estabilidad",
                    "Tras cambiar XMP/EXPO u otros ajustes de BIOS, ejecuta una prueba de estrés (etapa 7) antes de fiarte del equipo.");
                break;

            case "laptop":
                if (hw?.Computer is { IsLaptop: false })
                    yield return new(FindingSeverity.Info, "Este equipo es de sobremesa", "Este perfil está pensado para portátiles.");
                break;

            case "obs-installed":
                yield return Tweaks.ObsPath() is { } obs
                    ? new(FindingSeverity.Info, "OBS Studio encontrado", obs)
                    : new(FindingSeverity.Info, "OBS Studio no está instalado", "El ajuste de GPU para OBS se omitirá.");
                break;
        }
    }

    /// <summary>Estimación: Resizable BAR requiere CPU y GPU compatibles y una BIOS reciente.</summary>
    private static CheckItem RebarSupport(HardwareReport hw)
    {
        var gpu = hw.Gpus.FirstOrDefault(g => g.Vendor is GpuVendor.Nvidia or GpuVendor.Amd or GpuVendor.Intel)?.Name ?? "";
        var cpu = hw.Cpus.FirstOrDefault()?.Name ?? "";
        bool gpuOk = GpuRebar().IsMatch(gpu);
        bool cpuOk = CpuRebar().IsMatch(cpu) && !RyzenApu3000().IsMatch(cpu);
        var bootOk = hw.Firmware?.BootMode == BootMode.Uefi;
        return gpuOk && cpuOk && bootOk
            ? new(FindingSeverity.Info, "Resizable BAR: probablemente compatible",
                $"{cpu} y {gpu} lo admiten con una BIOS reciente. Actívalo junto con Above 4G Decoding y CSM desactivado.")
            : new(FindingSeverity.Info, "Resizable BAR: probablemente no compatible",
                $"Se necesita GPU RTX 30 o posterior, Radeon RX 6000 o posterior o Intel Arc; CPU Intel de 10.ª gen o posterior o Ryzen 3000 o posterior (no APU 3000), y arranque UEFI.{(bootOk ? "" : " Ahora arranca en modo Legacy.")}");
    }

    [GeneratedRegex(@"i[3579]-1[34]\d{3}", RegexOptions.IgnoreCase)]
    private static partial Regex Intel1314();

    [GeneratedRegex(@"RTX\s*[2-9]0\d0|RTX\s*(30|40|50)|RX\s*[6-9]\d{3}|Arc", RegexOptions.IgnoreCase)]
    private static partial Regex GpuRebar();

    [GeneratedRegex(@"Ryzen\s*\d\s*([3-9]\d{3}|PRO)|Core.*i[3579]-(1\d{4}|\d{2}\d{3})|Core.*Ultra|i[3579]-1\d{4}", RegexOptions.IgnoreCase)]
    private static partial Regex CpuRebar();

    [GeneratedRegex(@"Ryzen\s*\d\s*3[24]00G", RegexOptions.IgnoreCase)]
    private static partial Regex RyzenApu3000();
}
