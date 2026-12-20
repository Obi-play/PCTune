namespace PCTune.Core.Models;

/// <summary>Resultado completo de un escaneo de hardware. Solo lectura: no modifica nada.</summary>
public sealed class HardwareReport
{
    public DateTimeOffset ScannedAt { get; set; } = DateTimeOffset.Now;
    public string MachineName { get; set; } = Environment.MachineName;
    public OsInfo? Os { get; set; }
    public ComputerInfo? Computer { get; set; }
    public List<CpuInfo> Cpus { get; set; } = [];
    public List<GpuInfo> Gpus { get; set; } = [];
    public BoardInfo? Board { get; set; }
    public MemoryInfo? Memory { get; set; }
    public List<DiskInfo> Disks { get; set; } = [];
    public FirmwareInfo? Firmware { get; set; }
    public List<DriverInfo> Drivers { get; set; } = [];
    public List<ProblemDevice> ProblemDevices { get; set; } = [];

    /// <summary>Secciones que no se pudieron leer (el escaneo continúa aunque una falle).</summary>
    public List<ScanIssue> Issues { get; set; } = [];

    /// <summary>Avisos y recomendaciones derivados del escaneo.</summary>
    public List<Finding> Findings { get; set; } = [];
}

public sealed record OsInfo(
    string Caption,
    string Edition,
    string DisplayVersion,
    string Build,
    string Architecture,
    bool IsHomeEdition);

public sealed record ComputerInfo(
    string? Manufacturer,
    string? Model,
    bool IsLaptop,
    bool HypervisorPresent,
    ulong TotalPhysicalMemoryBytes);

public enum CpuVendor { Unknown, Intel, Amd, Other }

public sealed record CpuInfo(
    string Name,
    string? Manufacturer,
    CpuVendor Vendor,
    int Cores,
    int LogicalProcessors,
    int BaseClockMHz,
    string? Socket,
    uint? L2CacheKB,
    uint? L3CacheKB,
    bool? VirtualizationFirmwareEnabled);

public enum GpuVendor { Unknown, Nvidia, Amd, Intel, Microsoft, Other }

public sealed record GpuInfo(
    string Name,
    GpuVendor Vendor,
    ulong? DedicatedMemoryBytes,
    string? DriverVersion,
    DateTime? DriverDate,
    string? PnpDeviceId,
    int? RefreshRateHz,
    string? Resolution);

public sealed record BoardInfo(
    string? Manufacturer,
    string? Product,
    string? Revision,
    string? BiosVendor,
    string? BiosVersion,
    DateTime? BiosDate,
    string? SmbiosVersion);

public enum MemoryType { Unknown, DDR3, DDR4, DDR5, LPDDR3, LPDDR4, LPDDR5, Other }

public sealed record MemoryModule(
    string? Slot,
    string? Bank,
    ulong CapacityBytes,
    string? Manufacturer,
    string? PartNumber,
    MemoryType Type,
    uint? RatedSpeedMTs,
    uint? ConfiguredSpeedMTs,
    string? FormFactor);

public sealed record MemoryInfo(ulong TotalBytes, int? TotalSlots, List<MemoryModule> Modules);

public enum DiskMediaType { Unknown, Hdd, Ssd, Scm }
public enum DiskBusType { Unknown, Sata, Nvme, Usb, Sas, Scsi, Ata, Raid, Sd, Virtual, Other }
public enum DiskHealth { Unknown, Healthy, Warning, Unhealthy }

public sealed record DiskInfo(
    string Name,
    string? Model,
    string? Serial,
    DiskMediaType MediaType,
    DiskBusType BusType,
    ulong SizeBytes,
    string? Firmware,
    DiskHealth Health);

public enum BootMode { Unknown, Uefi, Legacy }

public enum SecureBootState { Unknown, Enabled, Disabled, UnavailableLegacy }

public enum VirtualizationState { Unknown, Enabled, Disabled, EnabledHypervisorRunning }

/// <param name="Present">null = no se pudo determinar.</param>
/// <param name="Version">"2.0", "1.2" o null.</param>
public sealed record TpmState(bool? Present, string? Version);

public sealed record FirmwareInfo(
    BootMode BootMode,
    SecureBootState SecureBoot,
    TpmState Tpm,
    VirtualizationState Virtualization);

public sealed record DriverInfo(
    string DeviceName,
    string? DeviceClass,
    string? Manufacturer,
    string? Provider,
    string? Version,
    DateTime? Date,
    bool IsSigned,
    string? Signer,
    string? InfName,
    string? HardwareId,
    string? DeviceId);

public sealed record ProblemDevice(string Name, string? DeviceId, uint ErrorCode, string Description);

public sealed record ScanIssue(string Section, string Message);

public enum FindingSeverity { Info, Warning, Critical }

public sealed record Finding(FindingSeverity Severity, string Title, string Detail);
