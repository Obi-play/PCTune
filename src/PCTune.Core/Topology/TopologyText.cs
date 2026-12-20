namespace PCTune.Core.Topology;

/// <summary>Textos en español para la UI y la CLI.</summary>
public static class TopologyText
{
    public static string Attachment(Attachment a, Certainty c) => (a, c) switch
    {
        (Topology.Attachment.Cpu, Certainty.Confirmed) => "CPU",
        (Topology.Attachment.Chipset, Certainty.Confirmed) => "Chipset",
        (Topology.Attachment.Cpu, _) => "Probablemente CPU",
        (Topology.Attachment.Chipset, _) => "Probablemente chipset",
        _ => "Desconocido",
    };

    public static string Status(LinkStatus s) => s switch
    {
        LinkStatus.Ok => "Correcto",
        LinkStatus.Internal => "Integrado",
        LinkStatus.PowerSaving => "¿Ahorro de energía? Medir bajo carga",
        LinkStatus.Degraded => "Por debajo de su máximo",
        LinkStatus.PlatformLimited => "Limitado por el slot",
        _ => "Sin datos",
    };

    public static string Kind(PcieKind k) => k switch
    {
        PcieKind.Gpu => "Gráfica",
        PcieKind.Nvme => "SSD NVMe",
        PcieKind.Storage => "Almacenamiento",
        PcieKind.Network => "Red",
        PcieKind.Usb => "Controlador USB",
        PcieKind.Audio => "Audio",
        _ => "Otro",
    };

    public static string Speed(UsbSpeed s) => s switch
    {
        UsbSpeed.Low => "USB 1.x (1,5 Mbps)",
        UsbSpeed.Full => "USB 1.x (12 Mbps)",
        UsbSpeed.High => "USB 2.0 (480 Mbps)",
        UsbSpeed.Super => "USB 3 (5 Gbps)",
        UsbSpeed.SuperPlus => "USB 3 (10 Gbps o más)",
        _ => "Desconocida",
    };

    public static string Capability(UsbPortDevice u) =>
        u.SuperSpeedPlusCapable ? "10 Gbps o más" : u.SuperSpeedCapable ? "USB 3 (5 Gbps)" : "USB 2 o inferior";

    public static string Connector(bool? usb3) => usb3 switch { true => "USB 3", false => "USB 2", _ => "—" };

    public static string SlotMax(PcieDeviceLink d) =>
        d.IsInternal ? "—" : d.SlotMaxGen is { } g ? $"PCIe {g}.0" : "Desconocido";

    public static string Sata(SataCrcReading s) => s.Status switch
    {
        SmartReadStatus.AccessDenied => "Requiere administrador",
        SmartReadStatus.NotAvailable => "No disponible",
        _ => s.PreviousCount is { } p && s.Count != p ? $"{s.Count} (antes {p})" : $"{s.Count}",
    };
}
