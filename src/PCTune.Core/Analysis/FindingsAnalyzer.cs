using PCTune.Core.Models;

namespace PCTune.Core.Analysis;

/// <summary>Convierte el escaneo en avisos legibles. No cambia nada: solo informa.</summary>
public static class FindingsAnalyzer
{
    public static List<Finding> Analyze(HardwareReport r)
    {
        var f = new List<Finding>();

        if (r.Firmware is { } fw)
        {
            if (fw.BootMode == BootMode.Legacy)
                f.Add(new(FindingSeverity.Warning, "Arranque en modo Legacy (CSM)",
                    "Windows 11, Secure Boot y Resizable BAR necesitan arranque UEFI con CSM desactivado. " +
                    "Antes de cambiarlo en la BIOS, el disco de sistema debe estar en GPT (herramienta MBR2GPT de Microsoft)."));

            if (fw.SecureBoot == SecureBootState.Disabled)
                f.Add(new(FindingSeverity.Info, "Secure Boot desactivado",
                    "Algunos anticheats (Vanguard de Valorant y League of Legends en Windows 11) lo exigen. " +
                    "La guía de BIOS indicará cómo activarlo."));

            if (fw.Tpm.Present == false)
                f.Add(new(FindingSeverity.Warning, "No se detecta TPM",
                    "Windows 11 y Vanguard requieren TPM 2.0. Suele activarse en la BIOS como fTPM (AMD) o PTT (Intel)."));
            else if (fw.Tpm.Version == "1.2")
                f.Add(new(FindingSeverity.Warning, "TPM 1.2", "Windows 11 requiere TPM 2.0."));

            if (fw.Virtualization == VirtualizationState.Disabled)
                f.Add(new(FindingSeverity.Info, "Virtualización desactivada en el firmware",
                    "WSL2, Docker y las máquinas virtuales necesitan VT-x (Intel) o SVM (AMD) activado en la BIOS."));
        }

        if (r.Memory is { Modules.Count: > 0 } mem)
        {
            bool socketed = mem.Modules.All(m => m.Type is MemoryType.DDR3 or MemoryType.DDR4 or MemoryType.DDR5);

            if (mem.Modules.Count == 1 && socketed)
                f.Add(new(FindingSeverity.Info, "Un solo módulo de RAM",
                    "La memoria funciona en un solo canal. Dos módulos iguales en las ranuras que indica el manual de la placa dan más ancho de banda."));

            if (mem.Modules.Count >= 4)
                f.Add(new(FindingSeverity.Info, $"{mem.Modules.Count} módulos de RAM",
                    "XMP/EXPO cuenta como overclock y con 4 módulos es menos estable: puede requerir una velocidad menor. Haz una prueba de estabilidad tras activarlo."));

            var parts = mem.Modules.Select(m => m.PartNumber).Where(p => p is not null).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (parts > 1)
                f.Add(new(FindingSeverity.Info, "Módulos de RAM de modelos distintos",
                    "Mezclar modelos puede impedir que XMP/EXPO sea estable."));

            var slow = mem.Modules.FirstOrDefault(m => m.ConfiguredSpeedMTs is { } c && m.RatedSpeedMTs is { } s && c < s);
            if (slow is not null)
                f.Add(new(FindingSeverity.Info, "RAM por debajo de su velocidad nominal",
                    $"Configurada a {slow.ConfiguredSpeedMTs} MT/s; el módulo indica {slow.RatedSpeedMTs} MT/s. " +
                    "Puede ser un límite de la placa o la CPU, o un ajuste pendiente en la BIOS."));
        }

        foreach (var d in r.Disks)
        {
            if (d.Health == DiskHealth.Unhealthy)
                f.Add(new(FindingSeverity.Critical, $"Disco en mal estado: {d.Name}", "Windows marca el disco como no saludable. Haz copia de seguridad cuanto antes."));
            else if (d.Health == DiskHealth.Warning)
                f.Add(new(FindingSeverity.Warning, $"Aviso de salud en disco: {d.Name}", "Windows informa de un aviso de salud. Revisa los datos SMART (módulo de Salud)."));
        }

        foreach (var p in r.ProblemDevices)
            f.Add(new(p.ErrorCode == 22 ? FindingSeverity.Info : FindingSeverity.Warning, $"Dispositivo con problemas: {p.Name}", p.Description));

        // Solo drivers con paquete INF: algunas entradas internas de Windows no tienen firma registrada.
        var unsigned = r.Drivers.Count(d => !d.IsSigned && d.InfName is not null);
        if (unsigned > 0)
            f.Add(new(FindingSeverity.Warning, $"{unsigned} driver(s) sin firma digital",
                "Revisa la pestaña Drivers. Conviene sustituirlos por versiones firmadas del fabricante."));

        if (r.Os?.IsHomeEdition == true)
            f.Add(new(FindingSeverity.Info, "Windows Home",
                "WSL2 y Docker Desktop (con WSL2) funcionan en Home; Hyper-V y Windows Sandbox requieren Pro o superior."));

        return f.OrderByDescending(x => x.Severity).ToList();
    }
}
