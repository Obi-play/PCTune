using PCTune.Core.Analysis;
using PCTune.Core.Models;
using PCTune.Core.Reporting;
using PCTune.Core.Scanning;

namespace PCTune.Core.Tests;

public class HardwareMappersTests
{
    [Theory]
    [InlineData(@"PCI\VEN_10DE&DEV_2684", null, GpuVendor.Nvidia)]
    [InlineData(@"PCI\VEN_1002&DEV_744C", null, GpuVendor.Amd)]
    [InlineData(@"PCI\VEN_8086&DEV_A780", null, GpuVendor.Intel)]
    [InlineData(null, "Advanced Micro Devices, Inc.", GpuVendor.Amd)]
    [InlineData(null, null, GpuVendor.Unknown)]
    public void GpuVendor_FromPnpOrName(string? pnp, string? compat, GpuVendor expected) =>
        Assert.Equal(expected, HardwareMappers.GpuVendorFrom(pnp, compat));

    [Theory]
    [InlineData(26u, MemoryType.DDR4)]
    [InlineData(34u, MemoryType.DDR5)]
    [InlineData(35u, MemoryType.LPDDR5)]
    [InlineData(0u, MemoryType.Unknown)]
    [InlineData(99u, MemoryType.Other)]
    public void MemoryType_FromSmbios(uint code, MemoryType expected) =>
        Assert.Equal(expected, HardwareMappers.MemoryTypeFromSmbios(code));

    [Theory]
    [InlineData((ushort)17, DiskBusType.Nvme)]
    [InlineData((ushort)11, DiskBusType.Sata)]
    [InlineData((ushort)7, DiskBusType.Usb)]
    public void DiskBus_FromMsft(ushort code, DiskBusType expected) =>
        Assert.Equal(expected, HardwareMappers.DiskBusFromMsft(code));

    [Fact]
    public void Chassis_LaptopDetection()
    {
        Assert.True(HardwareMappers.IsLaptopChassis([10]));
        Assert.False(HardwareMappers.IsLaptopChassis([3]));
    }
}

public class FindingsAnalyzerTests
{
    private static HardwareReport Base() => new()
    {
        Firmware = new FirmwareInfo(BootMode.Uefi, SecureBootState.Enabled, new TpmState(true, "2.0"), VirtualizationState.Enabled),
        Memory = new MemoryInfo(32UL << 30, 4, [Module(), Module()]),
    };

    private static MemoryModule Module(string part = "KF560C36-16") =>
        new("DIMM", "BANK", 16UL << 30, "Kingston", part, MemoryType.DDR5, 4800, 6000, "DIMM");

    [Fact]
    public void HealthyPc_HasNoWarnings() =>
        Assert.DoesNotContain(FindingsAnalyzer.Analyze(Base()), f => f.Severity >= FindingSeverity.Warning);

    [Fact]
    public void LegacyBoot_IsWarning()
    {
        var r = Base();
        r.Firmware = r.Firmware! with { BootMode = BootMode.Legacy, SecureBoot = SecureBootState.UnavailableLegacy };
        Assert.Contains(FindingsAnalyzer.Analyze(r), f => f.Severity == FindingSeverity.Warning && f.Title.Contains("Legacy"));
    }

    [Fact]
    public void FourModules_WarnsAboutXmp()
    {
        var r = Base();
        r.Memory = new MemoryInfo(64UL << 30, 4, [Module(), Module(), Module(), Module()]);
        Assert.Contains(FindingsAnalyzer.Analyze(r), f => f.Title.Contains("4 módulos"));
    }

    [Fact]
    public void Tpm12_IsWarning()
    {
        var r = Base();
        r.Firmware = r.Firmware! with { Tpm = new TpmState(true, "1.2") };
        Assert.Contains(FindingsAnalyzer.Analyze(r), f => f.Title == "TPM 1.2");
    }

    [Fact]
    public void Report_RoundTripsThroughJson()
    {
        var json = ReportSerializer.ToJson(Base());
        var back = ReportSerializer.FromJson(json);
        Assert.NotNull(back);
        Assert.Equal(BootMode.Uefi, back!.Firmware!.BootMode);
        Assert.Equal(2, back.Memory!.Modules.Count);
    }
}
