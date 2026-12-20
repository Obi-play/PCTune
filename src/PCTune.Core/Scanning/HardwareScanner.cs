using System.Management;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using PCTune.Core.Analysis;
using PCTune.Core.Models;

namespace PCTune.Core.Scanning;

/// <summary>
/// Escáner de hardware. Solo LEE (WMI, registro y APIs de Windows) y no necesita privilegios.
/// Cada sección es independiente: si una falla se anota en <see cref="HardwareReport.Issues"/> y se sigue.
/// </summary>
public sealed class HardwareScanner
{
    private const string DisplayClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public Task<HardwareReport> ScanAsync(IProgress<string>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => Scan(progress, ct), ct);

    public HardwareReport Scan(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var r = new HardwareReport();

        void Step(string section, Action action)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Escaneando: {section}…");
            try { action(); }
            catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException or SecurityException or IOException or InvalidOperationException)
            {
                r.Issues.Add(new ScanIssue(section, e.Message));
            }
        }

        Step("Sistema operativo", () => r.Os = ScanOs());
        Step("Equipo", () => r.Computer = ScanComputer());
        Step("Procesador", () => r.Cpus = ScanCpus());
        Step("Tarjeta gráfica", () => r.Gpus = ScanGpus());
        Step("Placa base y BIOS", () => r.Board = ScanBoard());
        Step("Memoria RAM", () => r.Memory = ScanMemory());
        Step("Discos", () => r.Disks = ScanDisks(r.Issues));
        Step("Arranque y seguridad", () => r.Firmware = ScanFirmware(r));
        Step("Drivers", () => r.Drivers = ScanDrivers());
        Step("Dispositivos con problemas", () => r.ProblemDevices = ScanProblemDevices());

        r.Findings = FindingsAnalyzer.Analyze(r);
        progress?.Report("Escaneo completado");
        return r;
    }

    private static OsInfo ScanOs()
    {
        var mo = Wmi.Query("SELECT Caption, BuildNumber, OSArchitecture FROM Win32_OperatingSystem").FirstOrDefault();
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var edition = key?.GetValue("EditionID") as string ?? "Desconocida";
        var display = key?.GetValue("DisplayVersion") as string ?? "";
        var build = (mo is null ? null : Wmi.Str(mo, "BuildNumber")) ?? Environment.OSVersion.Version.Build.ToString();
        if (key?.GetValue("UBR") is int ubr) build += "." + ubr;

        var caption = (mo is null ? null : Wmi.Str(mo, "Caption")) ?? "Windows";
        if (caption.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase)) caption = caption["Microsoft ".Length..];

        return new OsInfo(
            Caption: caption,
            Edition: edition,
            DisplayVersion: display,
            Build: build,
            Architecture: (mo is null ? null : Wmi.Str(mo, "OSArchitecture")) ?? RuntimeInformation.OSArchitecture.ToString(),
            // Home = EditionID "Core", "CoreN", "CoreSingleLanguage", "CoreCountrySpecific"
            IsHomeEdition: edition.StartsWith("Core", StringComparison.OrdinalIgnoreCase));
    }

    private static ComputerInfo ScanComputer()
    {
        var cs = Wmi.Query("SELECT Manufacturer, Model, HypervisorPresent, TotalPhysicalMemory FROM Win32_ComputerSystem").FirstOrDefault();
        var chassis = Wmi.Query("SELECT ChassisTypes FROM Win32_SystemEnclosure")
            .SelectMany(m => Wmi.U16Array(m, "ChassisTypes") ?? [])
            .ToArray();

        bool isLaptop = HardwareMappers.IsLaptopChassis(chassis);
        // Si el chasis no es concluyente (1 = Otro, 2 = Desconocido), una batería interna indica portátil.
        if (!isLaptop && chassis.All(c => c is 1 or 2))
            isLaptop = Wmi.Query("SELECT Name FROM Win32_Battery").Count > 0;

        return new ComputerInfo(
            cs is null ? null : Wmi.Str(cs, "Manufacturer"),
            cs is null ? null : Wmi.Str(cs, "Model"),
            isLaptop,
            cs is not null && Wmi.Bool(cs, "HypervisorPresent") == true,
            cs is null ? 0 : Wmi.U64(cs, "TotalPhysicalMemory") ?? 0);
    }

    private static List<CpuInfo> ScanCpus() =>
        Wmi.Query("SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, SocketDesignation, L2CacheSize, L3CacheSize, VirtualizationFirmwareEnabled FROM Win32_Processor")
            .Select(m =>
            {
                var name = Wmi.Str(m, "Name") ?? "CPU desconocida";
                var man = Wmi.Str(m, "Manufacturer");
                return new CpuInfo(
                    name, man, HardwareMappers.CpuVendorFrom(man, name),
                    Wmi.I32(m, "NumberOfCores") ?? 0,
                    Wmi.I32(m, "NumberOfLogicalProcessors") ?? 0,
                    Wmi.I32(m, "MaxClockSpeed") ?? 0,
                    Wmi.Str(m, "SocketDesignation"),
                    Wmi.U32(m, "L2CacheSize"),
                    Wmi.U32(m, "L3CacheSize"),
                    Wmi.Bool(m, "VirtualizationFirmwareEnabled"));
            })
            .ToList();

    private static List<GpuInfo> ScanGpus()
    {
        var vram = ReadVramByDriverDescription();
        return Wmi.Query("SELECT Name, AdapterCompatibility, AdapterRAM, DriverVersion, DriverDate, PNPDeviceID, CurrentRefreshRate, CurrentHorizontalResolution, CurrentVerticalResolution FROM Win32_VideoController")
            .Select(m =>
            {
                var name = Wmi.Str(m, "Name") ?? "GPU desconocida";
                var pnp = Wmi.Str(m, "PNPDeviceID");
                // AdapterRAM es de 32 bits (máx. 4 GB): se prefiere el valor de 64 bits del registro.
                ulong? mem = vram.TryGetValue(name, out var v) ? v : Wmi.U64(m, "AdapterRAM");
                var w = Wmi.U32(m, "CurrentHorizontalResolution");
                var h = Wmi.U32(m, "CurrentVerticalResolution");
                return new GpuInfo(
                    name,
                    HardwareMappers.GpuVendorFrom(pnp, Wmi.Str(m, "AdapterCompatibility")),
                    mem is > 0 ? mem : null,
                    Wmi.Str(m, "DriverVersion"),
                    Wmi.Date(m, "DriverDate"),
                    pnp,
                    Wmi.I32(m, "CurrentRefreshRate") is > 1 and var hz ? hz : null,
                    w is > 0 && h is > 0 ? $"{w} × {h}" : null);
            })
            .ToList();
    }

    private static Dictionary<string, ulong> ReadVramByDriverDescription()
    {
        var result = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        using var cls = Registry.LocalMachine.OpenSubKey(DisplayClassKey);
        if (cls is null) return result;

        foreach (var sub in cls.GetSubKeyNames().Where(n => n.All(char.IsDigit)))
        {
            try
            {
                using var k = cls.OpenSubKey(sub);
                if (k?.GetValue("DriverDesc") is not string desc) continue;
                var bytes = ToUInt64(k.GetValue("HardwareInformation.qwMemorySize")) ?? ToUInt64(k.GetValue("HardwareInformation.MemorySize"));
                if (bytes is > 0) result[desc] = bytes.Value;
            }
            catch (SecurityException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result;

        static ulong? ToUInt64(object? value) => value switch
        {
            long l => (ulong)l,
            int i => (uint)i,
            byte[] b when b.Length >= 8 => BitConverter.ToUInt64(b, 0),
            byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0),
            _ => null,
        };
    }

    private static BoardInfo ScanBoard()
    {
        var bb = Wmi.Query("SELECT Manufacturer, Product, Version FROM Win32_BaseBoard").FirstOrDefault();
        var bios = Wmi.Query("SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate, SMBIOSMajorVersion, SMBIOSMinorVersion FROM Win32_BIOS").FirstOrDefault();

        string? smbios = null;
        if (bios is not null && Wmi.U16(bios, "SMBIOSMajorVersion") is { } major)
            smbios = $"{major}.{Wmi.U16(bios, "SMBIOSMinorVersion") ?? 0}";

        return new BoardInfo(
            bb is null ? null : Wmi.Str(bb, "Manufacturer"),
            bb is null ? null : Wmi.Str(bb, "Product"),
            bb is null ? null : Wmi.Str(bb, "Version"),
            bios is null ? null : Wmi.Str(bios, "Manufacturer"),
            bios is null ? null : Wmi.Str(bios, "SMBIOSBIOSVersion"),
            bios is null ? null : Wmi.Date(bios, "ReleaseDate"),
            smbios);
    }

    private static MemoryInfo ScanMemory()
    {
        var modules = Wmi.Query("SELECT DeviceLocator, BankLabel, Capacity, Manufacturer, PartNumber, SMBIOSMemoryType, Speed, ConfiguredClockSpeed, FormFactor FROM Win32_PhysicalMemory")
            .Select(m => new MemoryModule(
                Wmi.Str(m, "DeviceLocator"),
                Wmi.Str(m, "BankLabel"),
                Wmi.U64(m, "Capacity") ?? 0,
                Wmi.Str(m, "Manufacturer"),
                Wmi.Str(m, "PartNumber"),
                HardwareMappers.MemoryTypeFromSmbios(Wmi.U32(m, "SMBIOSMemoryType")),
                Wmi.U32(m, "Speed") is > 0 and var s ? s : null,
                Wmi.U32(m, "ConfiguredClockSpeed") is > 0 and var c ? c : null,
                HardwareMappers.MemoryFormFactor(Wmi.U16(m, "FormFactor"))))
            .ToList();

        // Use = 3 -> memoria del sistema
        var slots = Wmi.Query("SELECT MemoryDevices, Use FROM Win32_PhysicalMemoryArray")
            .Where(a => Wmi.U16(a, "Use") is 3 or null)
            .Sum(a => Wmi.I32(a, "MemoryDevices") ?? 0);

        return new MemoryInfo(
            (ulong)modules.Sum(m => (decimal)m.CapacityBytes),
            slots > 0 ? slots : null,
            modules);
    }

    private static List<DiskInfo> ScanDisks(List<ScanIssue> issues)
    {
        try
        {
            var disks = Wmi.Query("SELECT FriendlyName, Model, SerialNumber, MediaType, BusType, Size, FirmwareVersion, HealthStatus FROM MSFT_PhysicalDisk", Wmi.Storage)
                .Select(m => new DiskInfo(
                    Wmi.Str(m, "FriendlyName") ?? Wmi.Str(m, "Model") ?? "Disco",
                    Wmi.Str(m, "Model"),
                    Wmi.Str(m, "SerialNumber"),
                    HardwareMappers.DiskMediaFromMsft(Wmi.U16(m, "MediaType")),
                    HardwareMappers.DiskBusFromMsft(Wmi.U16(m, "BusType")),
                    Wmi.U64(m, "Size") ?? 0,
                    Wmi.Str(m, "FirmwareVersion"),
                    HardwareMappers.DiskHealthFromMsft(Wmi.U16(m, "HealthStatus"))))
                .ToList();
            if (disks.Count > 0) return disks;
        }
        catch (ManagementException e)
        {
            issues.Add(new ScanIssue("Discos", $"MSFT_PhysicalDisk no disponible ({e.Message}); se usa Win32_DiskDrive."));
        }

        return Wmi.Query("SELECT Model, SerialNumber, Size, InterfaceType, FirmwareRevision, Status FROM Win32_DiskDrive")
            .Select(m => new DiskInfo(
                Wmi.Str(m, "Model") ?? "Disco",
                Wmi.Str(m, "Model"),
                Wmi.Str(m, "SerialNumber"),
                DiskMediaType.Unknown,
                HardwareMappers.DiskBusFromInterfaceType(Wmi.Str(m, "InterfaceType")),
                Wmi.U64(m, "Size") ?? 0,
                Wmi.Str(m, "FirmwareRevision"),
                Wmi.Str(m, "Status") == "OK" ? DiskHealth.Healthy : DiskHealth.Unknown))
            .ToList();
    }

    private static FirmwareInfo ScanFirmware(HardwareReport r)
    {
        var boot = NativeMethods.GetBootMode();
        var secureBoot = boot == BootMode.Legacy ? SecureBootState.UnavailableLegacy : ReadSecureBoot();

        // Con un hipervisor activo (Hyper-V, VBS, WSL2) Windows informa VirtualizationFirmwareEnabled = false,
        // pero la virtualización está necesariamente activada en el firmware.
        VirtualizationState virt;
        if (r.Computer?.HypervisorPresent == true)
            virt = VirtualizationState.EnabledHypervisorRunning;
        else
            virt = r.Cpus.Select(c => c.VirtualizationFirmwareEnabled).FirstOrDefault() switch
            {
                true => VirtualizationState.Enabled,
                false => VirtualizationState.Disabled,
                null => VirtualizationState.Unknown,
            };

        return new FirmwareInfo(boot, secureBoot, NativeMethods.GetTpm(), virt);
    }

    private static SecureBootState ReadSecureBoot()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
        return k?.GetValue("UEFISecureBootEnabled") switch
        {
            1 => SecureBootState.Enabled,
            0 => SecureBootState.Disabled,
            _ => SecureBootState.Unknown,
        };
    }

    private static List<DriverInfo> ScanDrivers() =>
        Wmi.Query("SELECT DeviceName, DeviceClass, Manufacturer, DriverProviderName, DriverVersion, DriverDate, IsSigned, Signer, InfName, HardWareID, DeviceID FROM Win32_PnPSignedDriver")
            .Select(m => (m, name: Wmi.Str(m, "DeviceName")))
            .Where(x => x.name is not null)
            .Select(x => new DriverInfo(
                x.name!,
                Wmi.Str(x.m, "DeviceClass"),
                Wmi.Str(x.m, "Manufacturer"),
                Wmi.Str(x.m, "DriverProviderName"),
                Wmi.Str(x.m, "DriverVersion"),
                Wmi.Date(x.m, "DriverDate"),
                Wmi.Bool(x.m, "IsSigned") == true,
                Wmi.Str(x.m, "Signer"),
                Wmi.Str(x.m, "InfName"),
                Wmi.Str(x.m, "HardWareID"),
                Wmi.Str(x.m, "DeviceID")))
            .OrderBy(d => d.DeviceClass, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static List<ProblemDevice> ScanProblemDevices() =>
        Wmi.Query("SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0")
            .Select(m => (m, code: Wmi.U32(m, "ConfigManagerErrorCode") ?? 0))
            .Where(x => x.code is not 0 and not 45) // 45 = dispositivo desconectado (no es un fallo)
            .Select(x => new ProblemDevice(
                Wmi.Str(x.m, "Name") ?? "Dispositivo desconocido",
                Wmi.Str(x.m, "PNPDeviceID"),
                x.code,
                HardwareMappers.ProblemCodeDescription(x.code)))
            .ToList();
}
