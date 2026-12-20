using PCTune.Core.Models;

namespace PCTune.Core.Topology;

/// <summary>
/// Flujo: leer → comparar → (medir bajo carga) → causa probable → recomendación.
/// Funciones puras sobre el informe: no cambian nada en el equipo.
/// </summary>
public static class TopologyAnalyzer
{
    public static List<TopologyFinding> Analyze(TopologyReport r)
    {
        var f = new List<TopologyFinding>();
        foreach (var d in r.Pcie) d.Status = EvaluatePcie(d, r, f);
        EvaluateUsb(r.Usb, f);
        EvaluateSata(r.Sata, f);
        return f.OrderByDescending(x => x.Severity).ToList();
    }

    private static LinkStatus EvaluatePcie(PcieDeviceLink d, TopologyReport r, List<TopologyFinding> f)
    {
        if (d.IsInternal) return LinkStatus.Internal;
        var obs = d.Observed;
        var max = d.DeviceMax;
        var ach = d.Achievable;
        if (!obs.IsKnown || !max.IsKnown) return LinkStatus.Unknown;

        var status = LinkStatus.Ok;

        // 1. Ancho (número de carriles): no depende del ahorro de energía.
        if (obs.Width < max.Width)
        {
            status = LinkStatus.Degraded;
            var chipset = d.Attachment == Attachment.Chipset;
            f.Add(new(FindingSeverity.Warning, d.Name,
                $"Funciona a x{obs.Width} en lugar de x{max.Width}",
                "Slot con menos carriles eléctricos que físicos" +
                (chipset ? " (los slots del chipset suelen ser x1 o x4)" : " (p. ej. x16 físico cableado a x8)") +
                ", carriles compartidos con otro slot o M.2, tarjeta mal insertada o riser.",
                d.Kind == PcieKind.Nvme
                    ? "Si está en un adaptador PCIe, muévelo a un slot de al menos x4. Si está en una ranura M.2, comprueba en el manual si comparte carriles con otro slot."
                    : "Consulta en el manual qué slot tiene más carriles y cuáles comparten carriles con M.2 u otros slots. Vuelve a insertar la tarjeta y, si usas riser, prueba sin él."));
        }

        // 2. Generación: en reposo puede bajar por ahorro de energía, así que hay que medir bajo carga.
        if (obs.Gen < ach.Gen)
        {
            if (!r.MeasuredUnderLoad)
            {
                if (status == LinkStatus.Ok) status = LinkStatus.PowerSaving;
                f.Add(new(FindingSeverity.Info, d.Name,
                    $"Enlace a PCIe {obs.Gen}.0; el máximo alcanzable es {ach.Gen}.0",
                    "Puede ser ahorro de energía: muchos dispositivos, sobre todo las GPU, bajan la velocidad del enlace en reposo.",
                    "Pulsa «Medir bajo carga» con un juego o benchmark abierto (o copiando archivos grandes si es un SSD) para confirmarlo."));
            }
            else
            {
                status = LinkStatus.Degraded;
                f.Add(new(FindingSeverity.Warning, d.Name,
                    $"PCIe {obs.Gen}.0 bajo carga; podría ir a {ach.Gen}.0",
                    "Velocidad PCIe limitada en la BIOS, riser o cable de extensión que no soporta esa generación, o problema de señal en el slot.",
                    "En la BIOS, pon la velocidad PCIe del slot en Auto (suele llamarse PCIe Link Speed, PCIEX16 Link Mode o PCIe Slot Configuration). Vuelve a insertar la tarjeta y prueba sin riser."));
            }
        }

        // 3. El dispositivo admite más de lo que da el slot: límite de la plataforma, no un fallo.
        if (d.SlotMaxGen is { } slot && max.Gen > slot)
        {
            if (status == LinkStatus.Ok) status = LinkStatus.PlatformLimited;
            var k = 1 << (max.Gen!.Value - slot);
            var share = k switch { 2 => "la mitad", 4 => "una cuarta parte", _ => $"1/{k}" };
            var impact = d.Kind switch
            {
                PcieKind.Gpu when max.Width <= 8 =>
                    $"Esta GPU solo usa {max.Width} carriles, así que la generación importa más: en PCIe {slot}.0 x{max.Width} tiene {share} del ancho de banda de su enlace nativo. Se nota sobre todo cuando se llena la VRAM.",
                PcieKind.Nvme => $"La velocidad secuencial máxima del SSD queda limitada a la de PCIe {slot}.0.",
                _ => "Normalmente la pérdida de rendimiento es pequeña.",
            };
            f.Add(new(FindingSeverity.Info, d.Name,
                $"Admite PCIe {max.Gen}.0 pero el slot es PCIe {slot}.0",
                $"Límite de la placa base o de la CPU, no es un fallo. Fuente: {d.SlotMaxSource}.",
                impact + " Solo mejora usando otro slot de mayor generación conectado a la CPU, si la placa lo tiene."));
        }

        // 4. GPU o NVMe colgando del chipset.
        if (d.Attachment == Attachment.Chipset && d.Kind is PcieKind.Gpu or PcieKind.Nvme)
        {
            var maybe = d.AttachmentCertainty == Certainty.Confirmed ? "" : "probablemente ";
            var uplink = r.Uplink is null ? "" : $" ({r.Uplink.Link})";
            f.Add(d.Kind == PcieKind.Gpu
                ? new(FindingSeverity.Warning, d.Name, $"La GPU cuelga {maybe}del chipset",
                    $"Comparte el enlace CPU ↔ chipset{uplink} con USB, SATA y red, y añade latencia.",
                    "Muévela al slot x16 principal (normalmente el más cercano a la CPU).")
                : new(FindingSeverity.Info, d.Name, $"SSD conectado {maybe}al chipset",
                    $"Comparte el enlace CPU ↔ chipset{uplink} con USB, SATA y red.",
                    "Si hay una ranura M.2 conectada a la CPU libre, úsala para el disco del sistema o de juegos (consulta el manual)."));
        }

        return status;
    }

    private static void EvaluateUsb(List<UsbPortDevice> usb, List<TopologyFinding> f)
    {
        foreach (var u in usb)
        {
            var where = $"{u.Name} (puerto {u.Port})";
            if (u.SuperSpeedCapable && u.Speed is UsbSpeed.Low or UsbSpeed.Full or UsbSpeed.High)
            {
                f.Add(u.ConnectorSupportsUsb3 == true
                    ? new(FindingSeverity.Warning, where, "Dispositivo USB 3 funcionando a velocidad USB 2",
                        "El puerto es USB 3, pero el enlace se negoció a 480 Mbps: cable USB 2.0 o dañado, alargador o hub USB 2.0, o el cable interno del panel frontal mal conectado.",
                        "Usa un cable USB 3 (contactos azules) conectado directamente a un puerto trasero de la placa. Si es un puerto frontal, revisa su conector USB 3 interno.")
                    : new(FindingSeverity.Warning, where, "Dispositivo USB 3 conectado a un puerto USB 2",
                        "El puerto solo admite USB 2.0 (480 Mbps).",
                        "Conéctalo a un puerto USB 3 (normalmente azul o rojo, o marcado SS, 5 Gbps o 10 Gbps)."));
            }
            else if (u.SuperSpeedPlusCapable && u.Speed == UsbSpeed.Super)
            {
                f.Add(new(FindingSeverity.Info, where, "Dispositivo de 10 Gbps o más funcionando a 5 Gbps",
                    "Probablemente el puerto es USB 3.2 Gen 1 (5 Gbps) o el cable no soporta 10 Gbps.",
                    "Úsalo en un puerto USB 3.2 Gen 2 (10 Gbps, a menudo rojo o USB-C) con un cable compatible."));
            }
        }
    }

    private static void EvaluateSata(List<SataCrcReading> sata, List<TopologyFinding> f)
    {
        if (sata.Any(s => s.Status == SmartReadStatus.AccessDenied))
            f.Add(new(FindingSeverity.Info, "Discos SATA", "No se pudieron leer los errores CRC SATA",
                "Leer SMART requiere permisos de administrador.",
                "Lo hará el servicio de PCTune (etapa 4). Mientras tanto, puedes ejecutar «pctune-cli topologia» como administrador."));

        const string cause = "Errores de transmisión entre el disco y la placa: casi siempre un cable SATA defectuoso o mal conectado, o un puerto SATA problemático. El disco en sí suele estar bien.";
        const string rec = "Cambia el cable SATA por uno con clip de seguridad y prueba otro puerto SATA. El contador nunca baja: lo importante es que deje de subir.";

        foreach (var s in sata.Where(s => s.Status == SmartReadStatus.Ok && s.Count > 0))
        {
            if (s.PreviousCount is { } prev && s.Count > prev)
                f.Add(new(FindingSeverity.Warning, s.Disk, $"Los errores CRC SATA siguen aumentando ({prev} → {s.Count})", cause, rec));
            else if (s.PreviousCount is null)
                f.Add(new(FindingSeverity.Warning, s.Disk, $"{s.Count} {(s.Count == 1 ? "error CRC SATA registrado" : "errores CRC SATA registrados")}", cause,
                    rec + " PCTune guarda el valor actual para comprobar en el próximo escaneo si sigue subiendo."));
            else
                f.Add(new(FindingSeverity.Info, s.Disk, $"{s.Count} {(s.Count == 1 ? "error CRC SATA antiguo" : "errores CRC SATA antiguos")} (sin aumentos desde la última comprobación)",
                    "Errores registrados en el pasado; no han aumentado.", "No hace falta hacer nada mientras el contador no suba."));
        }
    }
}
