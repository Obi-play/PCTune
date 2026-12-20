using System.Text.RegularExpressions;
using PCTune.Core.Topology.Interop;

namespace PCTune.Core.Topology;

internal sealed record PciScan(
    List<PcieDeviceLink> Devices,
    ChipsetUplink? Uplink,
    string? ChipsetName,
    Dictionary<string, (Attachment Attachment, Certainty Certainty)> Attachments);

/// <summary>
/// Recorre el árbol PCI: lee el enlace de cada dispositivo, estima si cuelga de la CPU o del chipset
/// y busca el máximo del slot (nvidia-smi o base de datos de chipsets).
/// Nota: Windows solo expone las propiedades de enlace en los dispositivos finales, no en los puentes.
/// </summary>
internal static partial class PciTopology
{
    private const uint PType = 1, PBase = 3, PSub = 4, PCurSpeed = 9, PCurWidth = 10, PMaxSpeed = 11, PMaxWidth = 12;
    private const uint RootPort = 8, UpstreamSwitchPort = 9, DownstreamSwitchPort = 10;

    public static PciScan Scan(ChipsetDatabase db)
    {
        var nodes = DeviceTree.Enumerate("PCI");
        var smi = NvidiaSmi.Query();
        var diskNames = DiskNamesByController();

        var byId = new Dictionary<string, DeviceNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in nodes) byId.TryAdd(n.InstanceId, n);
        var children = nodes.Where(n => n.ParentId is not null).ToLookup(n => n.ParentId!, StringComparer.OrdinalIgnoreCase);

        DeviceNode? RootPortOf(DeviceNode n)
        {
            DeviceNode? rp = null;
            var cur = n;
            while (cur.ParentId is { } pid && byId.TryGetValue(pid, out var parent))
            {
                if (Type(parent) == RootPort) rp = parent;
                cur = parent;
            }
            return rp;
        }

        DeviceNode? ChipsetSwitchUnder(DeviceNode? rp) => rp is null ? null :
            children[rp.InstanceId].FirstOrDefault(c => Type(c) == UpstreamSwitchPort && db.IsAmdChipsetSwitchVendor(PciIds.Parse(c.InstanceId)?.Vendor));

        // Chipset de la plataforma y enlace CPU <-> chipset
        string? chipsetName = null;
        ChipsetUplink? uplink = null;
        ChipsetDatabase.AmdChipset? platformChipset = null;
        foreach (var rp in nodes.Where(n => Type(n) == RootPort))
        {
            var sw = ChipsetSwitchUnder(rp);
            if (sw is null) continue;
            platformChipset = db.FindAmdChipset(PciIds.Parse(sw.InstanceId)?.Device);
            chipsetName = platformChipset?.Name ?? "Chipset AMD no identificado";
            // Las funciones integradas del chipset (USB, SATA) cuelgan del mismo puerto raíz y reportan el enlace de subida.
            var direct = children[rp.InstanceId].FirstOrDefault(c => !IsBridge(c) && Link(c, PCurSpeed, PCurWidth).IsKnown);
            if (direct is not null)
                uplink = new ChipsetUplink("CPU ↔ chipset", Link(direct, PCurSpeed, PCurWidth),
                    platformChipset?.Verified == true ? Certainty.Confirmed : Certainty.Probable);
            break;
        }

        var attachments = new Dictionary<string, (Attachment, Certainty)>(StringComparer.OrdinalIgnoreCase);
        var devices = new List<PcieDeviceLink>();

        foreach (var n in nodes)
        {
            if (IsBridge(n)) continue;
            var ids = PciIds.Parse(n.InstanceId);
            var rp = RootPortOf(n);
            var rpIds = PciIds.Parse(rp?.InstanceId);
            var kind = KindOf(n);
            bool isAmd = (rpIds?.Vendor ?? ids?.Vendor) == "1022";
            bool isIntel = (rpIds?.Vendor ?? ids?.Vendor) == "8086";

            Attachment att;
            Certainty cert;
            string reason;
            bool isInternal;
            int? slotGen = null;
            string? slotSource = null;

            if (isAmd)
            {
                var sw = ChipsetSwitchUnder(rp);
                if (sw is not null)
                {
                    var entry = db.FindAmdChipset(PciIds.Parse(sw.InstanceId)?.Device);
                    att = Attachment.Chipset;
                    cert = entry?.Verified == true ? Certainty.Confirmed : Certainty.Probable;
                    reason = entry is not null
                        ? $"Conectado al chipset {entry.Name}"
                        : "Detrás de un conmutador PCIe de AMD: probablemente el chipset (no está en la base de datos)";
                    isInternal = string.Equals(n.ParentId, rp!.InstanceId, StringComparison.OrdinalIgnoreCase);
                    if (!isInternal && entry?.DownstreamMaxGen is { } dg) { slotGen = dg; slotSource = $"Base de datos: puertos del chipset {entry.Name}"; }
                }
                else if (rp is not null)
                {
                    att = Attachment.Cpu;
                    cert = Certainty.Confirmed;
                    reason = "Puerto raíz de la CPU (en AMD todos los puertos raíz están en el procesador)";
                    isInternal = ids?.Vendor == "1022";
                    if (platformChipset?.CpuSlotsMaxGen is { } cg) { slotGen = cg; slotSource = $"Base de datos: slots de la CPU en placas {platformChipset.Name}"; }
                }
                else
                {
                    att = Attachment.Cpu; cert = Certainty.Probable; reason = "Función integrada del procesador"; isInternal = true;
                }
            }
            else if (isIntel)
            {
                if (rp is not null)
                {
                    var port = db.FindIntelCpuPort(rpIds?.Device);
                    if (port is not null)
                    {
                        att = Attachment.Cpu;
                        cert = port.Verified ? Certainty.Confirmed : Certainty.Probable;
                        reason = $"Puerto {port.Name}";
                        if (port.MaxGen is { } mg) { slotGen = mg; slotSource = "Base de datos: puerto de la CPU"; }
                    }
                    else
                    {
                        att = Attachment.Chipset; cert = Certainty.Probable;
                        reason = "Puerto raíz de Intel que no está en la base de datos: probablemente del chipset (PCH)";
                    }
                    isInternal = false;
                }
                else
                {
                    isInternal = true;
                    (att, cert, reason) = kind == PcieKind.Gpu
                        ? (Attachment.Cpu, Certainty.Probable, "Gráfica integrada en el procesador")
                        : (Attachment.Chipset, Certainty.Probable, "Función integrada: probablemente del chipset (PCH)");
                }
            }
            else
            {
                att = Attachment.Unknown; cert = Certainty.Unknown; reason = "Plataforma no reconocida"; isInternal = false;
            }

            attachments[n.InstanceId] = (att, cert);

            // Solo se listan dispositivos con datos de enlace y que interesan al usuario.
            if (!n.PciProps.ContainsKey(PMaxSpeed)) continue;
            if (kind == PcieKind.Other && Prop(n, PBase) is 0x08 or 0x10 or 0x11 or 0x13) continue;
            if (kind == PcieKind.Audio && n.ParentId is not null && children[n.ParentId].Any(s => KindOf(s) == PcieKind.Gpu)) continue;

            var current = Link(n, PCurSpeed, PCurWidth);
            var max = Link(n, PMaxSpeed, PMaxWidth);
            var name = n.Name;

            if (kind == PcieKind.Gpu)
            {
                if (db.GpuLanes(name) is { } lanes && max.Width > lanes) max = max with { Width = lanes };
                var bus = BusNumber(n.LocationInfo);
                if (smi.FirstOrDefault(g => g.Bus == bus) is { } g)
                {
                    current = new PcieLink(g.GenCurrent, g.WidthCurrent); // dato en vivo
                    if (g.HostMaxGen is { } h) { slotGen = h; slotSource = "nvidia-smi (máximo del slot)"; }
                }
            }
            else if (kind == PcieKind.Nvme && diskNames.TryGetValue(n.InstanceId, out var disk))
            {
                name = $"{disk} (NVMe)";
            }

            devices.Add(new PcieDeviceLink
            {
                InstanceId = n.InstanceId,
                Name = name,
                Kind = kind,
                VendorId = ids?.Vendor,
                DeviceId = ids?.Device,
                Location = n.LocationInfo,
                Current = current,
                DeviceMax = max,
                SlotMaxGen = slotGen,
                SlotMaxSource = slotSource,
                Attachment = att,
                AttachmentCertainty = cert,
                AttachmentReason = reason,
                IsInternal = isInternal,
            });
        }

        // Primero lo importante: GPU, NVMe, red...
        devices = devices.OrderBy(d => d.IsInternal).ThenBy(d => d.Kind).ThenBy(d => d.Name).ToList();
        return new PciScan(devices, uplink, chipsetName, attachments);
    }

    /// <summary>Lee de nuevo el enlace actual de los dispositivos indicados (para medir bajo carga).</summary>
    public static Dictionary<string, PcieLink> ReadCurrentLinks(IReadOnlyCollection<PcieDeviceLink> devices)
    {
        var wanted = devices.ToDictionary(d => d.InstanceId, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, PcieLink>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in DeviceTree.Enumerate("PCI"))
            if (wanted.ContainsKey(n.InstanceId))
                result[n.InstanceId] = Link(n, PCurSpeed, PCurWidth);

        var smi = NvidiaSmi.Query();
        foreach (var d in devices.Where(d => d.Kind == PcieKind.Gpu))
            if (smi.FirstOrDefault(g => g.Bus == BusNumber(d.Location)) is { } g)
                result[d.InstanceId] = new PcieLink(g.GenCurrent, g.WidthCurrent);
        return result;
    }

    private static Dictionary<string, string> DiskNamesByController()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in DeviceTree.Enumerate("SCSI").Concat(DeviceTree.Enumerate("NVME")))
            if (d.ParentId is not null && string.Equals(d.Class, "DiskDrive", StringComparison.OrdinalIgnoreCase))
                map.TryAdd(d.ParentId, d.FriendlyName ?? d.Name);
        return map;
    }

    private static uint Prop(DeviceNode n, uint key) => n.PciProps.TryGetValue(key, out var v) ? v : 0xFFu;

    private static uint? Type(DeviceNode n) => n.PciProps.TryGetValue(PType, out var t) ? t : null;

    private static bool IsBridge(DeviceNode n) =>
        Type(n) is >= 6 and <= 14 || Prop(n, PBase) == 0x06 || n.PciProps.Count == 0;

    private static PcieLink Link(DeviceNode n, uint speedKey, uint widthKey) => new(
        n.PciProps.TryGetValue(speedKey, out var s) && s is > 0 and < 16 ? (int)s : null,
        n.PciProps.TryGetValue(widthKey, out var w) && w is > 0 and <= 32 ? (int)w : null);

    private static PcieKind KindOf(DeviceNode n)
    {
        var b = Prop(n, PBase);
        var s = Prop(n, PSub);
        return (b, s) switch
        {
            (0x03, _) => PcieKind.Gpu,
            (0x01, 0x08) => PcieKind.Nvme,
            (0x01, _) => PcieKind.Storage,
            (0x02, _) => PcieKind.Network,
            (0x0C, 0x03) => PcieKind.Usb,
            (0x04, _) => PcieKind.Audio,
            _ => PcieKind.Other,
        };
    }

    /// <summary>"PCI bus 41, device 0, function 0" (o su traducción) → 41.</summary>
    internal static int? BusNumber(string? locationInfo)
    {
        if (locationInfo is null) return null;
        var m = FirstNumber().Match(locationInfo);
        return m.Success && int.TryParse(m.Value, out var bus) ? bus : null;
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex FirstNumber();
}
