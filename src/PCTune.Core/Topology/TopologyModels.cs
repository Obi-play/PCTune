using PCTune.Core.Models;

namespace PCTune.Core.Topology;

public enum PcieKind { Gpu, Nvme, Storage, Network, Usb, Audio, Other }

/// <summary>De dónde salen los carriles PCIe del dispositivo.</summary>
public enum Attachment { Unknown, Cpu, Chipset }

/// <summary>Confirmado = dato de la base de datos o regla segura; Probable = estimación.</summary>
public enum Certainty { Unknown, Probable, Confirmed }

public enum LinkStatus { Unknown, Ok, Internal, PowerSaving, Degraded, PlatformLimited }

/// <summary>Generación y ancho de un enlace PCIe (Gen 3 = 8 GT/s, x4 = 4 carriles).</summary>
public sealed record PcieLink(int? Gen, int? Width)
{
    public bool IsKnown => Gen is > 0 && Width is > 0;

    public override string ToString() => (Gen, Width) switch
    {
        (> 0, > 0) => $"PCIe {Gen}.0 x{Width}",
        (> 0, _) => $"PCIe {Gen}.0",
        (_, > 0) => $"x{Width}",
        _ => "—",
    };

    /// <summary>El mejor de dos enlaces (para quedarse con el máximo observado bajo carga).</summary>
    public static PcieLink Best(PcieLink a, PcieLink b) =>
        new(Max(a.Gen, b.Gen), Max(a.Width, b.Width));

    private static int? Max(int? x, int? y) => x is null ? y : y is null ? x : Math.Max(x.Value, y.Value);
}

public sealed class PcieDeviceLink
{
    public required string InstanceId { get; init; }
    public required string Name { get; init; }
    public PcieKind Kind { get; init; }
    public string? VendorId { get; init; }
    public string? DeviceId { get; init; }
    public string? Location { get; init; }

    /// <summary>Enlace en el momento del escaneo.</summary>
    public required PcieLink Current { get; init; }

    /// <summary>Máximo que anuncia el dispositivo (corregido con la base de datos si la tarjeta tiene menos carriles).</summary>
    public required PcieLink DeviceMax { get; init; }

    /// <summary>Generación máxima del slot o puerto, si se conoce.</summary>
    public int? SlotMaxGen { get; init; }
    public string? SlotMaxSource { get; init; }

    public Attachment Attachment { get; init; }
    public Certainty AttachmentCertainty { get; init; }
    public string AttachmentReason { get; init; } = "";

    /// <summary>Función integrada en la CPU o el chipset: su "enlace" es interno y no se analiza.</summary>
    public bool IsInternal { get; init; }

    /// <summary>Mejor enlace observado durante la medición bajo carga.</summary>
    public PcieLink? UnderLoad { get; set; }

    public LinkStatus Status { get; set; }

    /// <summary>Enlace a evaluar: el medido bajo carga si existe.</summary>
    public PcieLink Observed => UnderLoad is null ? Current : PcieLink.Best(Current, UnderLoad);

    /// <summary>Máximo alcanzable: el menor entre dispositivo y slot.</summary>
    public PcieLink Achievable => new(
        SlotMaxGen is { } s && DeviceMax.Gen is { } d ? Math.Min(s, d) : DeviceMax.Gen,
        DeviceMax.Width);
}

public sealed record ChipsetUplink(string Name, PcieLink Link, Certainty Certainty);

public enum UsbSpeed { Unknown, Low, Full, High, Super, SuperPlus }

public sealed record UsbPortDevice(
    string Name,
    string HubName,
    int Port,
    UsbSpeed Speed,
    bool SuperSpeedCapable,
    bool SuperSpeedPlusCapable,
    bool? ConnectorSupportsUsb3,
    bool IsHub,
    bool? UserConnectable,
    string? Controller,
    Attachment ControllerAttachment,
    Certainty ControllerCertainty,
    string VendorProduct);

public enum SmartReadStatus { Ok, AccessDenied, NotAvailable }

public sealed record SataCrcReading(string Disk, ulong? Count, ulong? PreviousCount, SmartReadStatus Status);

public sealed record TopologyFinding(FindingSeverity Severity, string Device, string Title, string Cause, string Recommendation);

public sealed class TopologyReport
{
    public DateTimeOffset ScannedAt { get; set; } = DateTimeOffset.Now;
    public string? Chipset { get; set; }
    public ChipsetUplink? Uplink { get; set; }
    public List<PcieDeviceLink> Pcie { get; set; } = [];
    public List<UsbPortDevice> Usb { get; set; } = [];
    public List<SataCrcReading> Sata { get; set; } = [];
    public bool MeasuredUnderLoad { get; set; }
    public List<ScanIssue> Issues { get; set; } = [];
    public List<TopologyFinding> Findings { get; set; } = [];
}
