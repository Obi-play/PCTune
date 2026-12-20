using PCTune.Core.Models;

namespace PCTune.Core.Health;

/// <summary>Convierte los datos de salud en avisos con recomendación. Funciones puras.</summary>
public static class HealthAnalyzer
{
    public const int HddOldHours = 40_000; // ~4,5 años encendido

    public static List<HealthFinding> Analyze(HealthReport r)
    {
        var f = new List<HealthFinding>();
        foreach (var d in r.Disks) AnalyzeDisk(d, f);

        foreach (var b in r.Batteries)
        {
            if (b.HealthPercent is not { } h) continue;
            var cycles = b.CycleCount is { } c ? $" Ciclos de carga: {c}." : "";
            if (h < 60)
                f.Add(new(FindingSeverity.Warning, b.Name, $"Batería al {h:0} % de su capacidad original",
                    $"Capacidad a plena carga {b.FullChargeCapacityMWh / 1000.0:0.#} Wh frente a {b.DesignedCapacityMWh / 1000.0:0.#} Wh de diseño.{cycles}",
                    "La autonomía es mucho menor que de nueva. Conviene sustituirla (servicio técnico o recambio original)."));
            else if (h < 80)
                f.Add(new(FindingSeverity.Info, b.Name, $"Batería al {h:0} % de su capacidad original",
                    $"Desgaste normal con el uso.{cycles}",
                    "Para alargar su vida, evita tenerla siempre al 100 % si el fabricante ofrece un límite de carga."));
        }

        foreach (var e in r.Events)
            f.Add(new(e.Severity, "Visor de eventos", $"{e.Title}: {e.Count} en {HealthReport.EventDays} días",
                $"Último: {e.Last:g}. {e.Sample}", e.Recommendation));

        if (!r.SmartAvailable && r.Disks.Count > 0)
            f.Add(new(FindingSeverity.Info, "Discos", "Datos SMART no disponibles",
                "Leer SMART y el registro de salud NVMe requiere permisos de administrador.",
                "Instala o inicia el servicio de PCTune (scripts\\instalar-servicio.ps1). Mientras tanto solo se muestra el estado general de Windows."));

        return f.OrderByDescending(x => x.Severity).ToList();
    }

    private static void AnalyzeDisk(DiskHealthInfo d, List<HealthFinding> f)
    {
        const string backup = "Haz copia de seguridad de lo importante cuanto antes.";

        if (d.PredictFailure == true || d.WindowsHealth == DiskHealth.Unhealthy)
            f.Add(new(FindingSeverity.Critical, d.Name, "El disco predice un fallo",
                "SMART o Windows indican que el disco puede fallar pronto.", backup + " Sustituye el disco."));

        if (d.NvmeCriticalWarning is { } cw and > 0)
            f.Add(new(FindingSeverity.Critical, d.Name, "Aviso crítico del SSD NVMe", DecodeNvmeWarning(cw), backup));

        if (d.AvailableSparePercent is { } spare && d.AvailableSpareThreshold is { } thr && thr > 0 && spare <= thr)
            f.Add(new(FindingSeverity.Critical, d.Name, $"Reserva del SSD agotada ({spare} %)",
                $"El SSD ha usado casi toda su reserva de celdas (umbral {thr} %).", backup + " Sustituye el SSD."));

        if (d.WearPercent is { } wear)
        {
            if (wear >= 90)
                f.Add(new(FindingSeverity.Critical, d.Name, $"Vida útil del SSD consumida al {wear} %",
                    "El fabricante garantiza la escritura hasta el 100 %; a partir de ahí puede volverse de solo lectura.", backup + " Planifica sustituirlo."));
            else if (wear >= 70)
                f.Add(new(FindingSeverity.Warning, d.Name, $"Vida útil del SSD consumida al {wear} %",
                    "Le queda menos de un tercio de la escritura garantizada.", "Vigila su evolución y planifica sustituirlo."));
        }

        if (d.Pending is > 0)
            f.Add(new(FindingSeverity.Warning, d.Name, $"{Plural(d.Pending!.Value, "sector pendiente", "sectores pendientes")} de reasignar",
                "Sectores que no se pudieron leer: el disco se está degradando.", backup));
        if (d.Reallocated is > 0)
            f.Add(new(d.Reallocated >= 50 ? FindingSeverity.Critical : FindingSeverity.Warning, d.Name, Plural(d.Reallocated!.Value, "sector reasignado", "sectores reasignados"),
                "El disco ha sustituido sectores dañados por otros de reserva.", backup + " Si el número sigue subiendo, sustituye el disco."));
        if (d.Uncorrectable is > 0)
            f.Add(new(FindingSeverity.Warning, d.Name, Plural(d.Uncorrectable!.Value, "error no corregible", "errores no corregibles"),
                "Lecturas o escrituras que el disco no pudo recuperar.", backup));
        if (d.MediaErrors is > 0)
            f.Add(new(FindingSeverity.Warning, d.Name, Plural(d.MediaErrors!.Value, "error", "errores") + " de integridad de datos (NVMe)",
                "El SSD ha detectado errores de datos no recuperados.", backup + " Actualiza el firmware con la herramienta del fabricante."));

        if (d.Media == DiskMediaType.Hdd && d.PowerOnHours is >= HddOldHours)
            f.Add(new(FindingSeverity.Info, d.Name, $"Disco duro con {d.PowerOnHours:N0} horas encendido",
                "Más de 4,5 años de uso: la probabilidad de fallo aumenta con la edad.", "No guardes en él la única copia de datos importantes."));
    }

    internal static string Plural(ulong n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    /// <summary>Bits del campo Critical Warning del registro de salud NVMe.</summary>
    internal static string DecodeNvmeWarning(byte w)
    {
        var parts = new List<string>();
        if ((w & 0x01) != 0) parts.Add("la reserva de celdas está por debajo del umbral");
        if ((w & 0x02) != 0) parts.Add("temperatura fuera de rango");
        if ((w & 0x04) != 0) parts.Add("la fiabilidad se ha degradado por errores");
        if ((w & 0x08) != 0) parts.Add("el SSD ha pasado a solo lectura");
        if ((w & 0x10) != 0) parts.Add("falló la copia de seguridad de la memoria volátil");
        if ((w & 0x20) != 0) parts.Add("la memoria persistente es de solo lectura o no fiable");
        return parts.Count == 0 ? $"Código {w}." : "El SSD informa de que " + string.Join("; ", parts) + ".";
    }
}
