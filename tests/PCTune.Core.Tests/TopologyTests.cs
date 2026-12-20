using PCTune.Core.Models;
using PCTune.Core.Topology;

namespace PCTune.Core.Tests;

public class TopologyAnalyzerTests
{
    private static PcieDeviceLink Device(PcieKind kind, PcieLink current, PcieLink max, int? slotGen = null,
        Attachment att = Attachment.Cpu, Certainty cert = Certainty.Confirmed) => new()
    {
        InstanceId = Guid.NewGuid().ToString(),
        Name = "Dispositivo",
        Kind = kind,
        Current = current,
        DeviceMax = max,
        SlotMaxGen = slotGen,
        SlotMaxSource = "test",
        Attachment = att,
        AttachmentCertainty = cert,
    };

    private static List<TopologyFinding> Analyze(params PcieDeviceLink[] devices) => Analyze(false, devices);

    private static List<TopologyFinding> Analyze(bool underLoad, params PcieDeviceLink[] devices) =>
        TopologyAnalyzer.Analyze(new TopologyReport { Pcie = [.. devices], MeasuredUnderLoad = underLoad });

    [Fact]
    public void FullLink_IsOk()
    {
        var d = Device(PcieKind.Gpu, new(4, 16), new(4, 16), slotGen: 4);
        Assert.Empty(Analyze(d));
        Assert.Equal(LinkStatus.Ok, d.Status);
    }

    [Fact]
    public void NarrowWidth_IsWarning()
    {
        var d = Device(PcieKind.Nvme, new(2, 1), new(3, 4), slotGen: 2, att: Attachment.Chipset);
        var f = Analyze(d);
        Assert.Contains(f, x => x.Severity == FindingSeverity.Warning && x.Title.Contains("x1 en lugar de x4"));
        Assert.Equal(LinkStatus.Degraded, d.Status);
    }

    [Fact]
    public void LowGenAtIdle_AsksToMeasureUnderLoad()
    {
        var d = Device(PcieKind.Gpu, new(1, 16), new(4, 16), slotGen: 4);
        var f = Analyze(d);
        Assert.Contains(f, x => x.Severity == FindingSeverity.Info && x.Recommendation.Contains("Medir bajo carga"));
        Assert.Equal(LinkStatus.PowerSaving, d.Status);
    }

    [Fact]
    public void LowGenUnderLoad_IsWarning()
    {
        var d = Device(PcieKind.Gpu, new(1, 16), new(4, 16), slotGen: 4);
        d.UnderLoad = new PcieLink(3, 16);
        var f = Analyze(true, d);
        Assert.Contains(f, x => x.Severity == FindingSeverity.Warning && x.Title.Contains("bajo carga"));
    }

    [Fact]
    public void LoadMeasurementThatReachesMax_IsOk()
    {
        var d = Device(PcieKind.Gpu, new(1, 16), new(4, 16), slotGen: 4);
        d.UnderLoad = new PcieLink(4, 16);
        Assert.Empty(Analyze(true, d));
        Assert.Equal(LinkStatus.Ok, d.Status);
    }

    [Fact]
    public void Gen5GpuInGen3Slot_IsPlatformLimitedInfo()
    {
        var d = Device(PcieKind.Gpu, new(3, 8), new(5, 8), slotGen: 3);
        var f = Analyze(d);
        var finding = Assert.Single(f);
        Assert.Equal(FindingSeverity.Info, finding.Severity);
        Assert.Contains("una cuarta parte", finding.Recommendation);
        Assert.Equal(LinkStatus.PlatformLimited, d.Status);
    }

    [Fact]
    public void GpuOnChipset_SaysProbablyWhenNotConfirmed()
    {
        var d = Device(PcieKind.Gpu, new(3, 4), new(3, 4), att: Attachment.Chipset, cert: Certainty.Probable);
        Assert.Contains(Analyze(d), x => x.Title == "La GPU cuelga probablemente del chipset");
    }

    [Fact]
    public void InternalDevices_AreNotAnalyzed()
    {
        var d = Device(PcieKind.Usb, new(4, 16), new(4, 16));
        var internalDevice = new PcieDeviceLink
        {
            InstanceId = "x", Name = "Interno", Current = new(1, 1), DeviceMax = new(4, 16), IsInternal = true,
        };
        Assert.Empty(Analyze(d, internalDevice));
        Assert.Equal(LinkStatus.Internal, internalDevice.Status);
    }

    [Fact]
    public void Usb3DeviceAtUsb2OnUsb3Port_BlamesCable()
    {
        var r = new TopologyReport
        {
            Usb = [new("Disco USB", "Hub", 3, UsbSpeed.High, true, false, true, false, true, "xHCI", Attachment.Cpu, Certainty.Confirmed, "0000:0000")],
        };
        var f = TopologyAnalyzer.Analyze(r);
        Assert.Contains(f, x => x.Title.Contains("velocidad USB 2") && x.Cause.Contains("cable"));
    }

    [Fact]
    public void Usb3DeviceOnUsb2Port_SuggestsUsb3Port()
    {
        var r = new TopologyReport
        {
            Usb = [new("Disco USB", "Hub", 3, UsbSpeed.High, true, false, false, false, true, "xHCI", Attachment.Cpu, Certainty.Confirmed, "0000:0000")],
        };
        Assert.Contains(TopologyAnalyzer.Analyze(r), x => x.Title.Contains("puerto USB 2"));
    }

    [Fact]
    public void SataCrc_IncreasingIsWarning_StableIsInfo()
    {
        var r = new TopologyReport
        {
            Sata = [new("A", 12, 10, SmartReadStatus.Ok), new("B", 5, 5, SmartReadStatus.Ok), new("C", 0, 0, SmartReadStatus.Ok)],
        };
        var f = TopologyAnalyzer.Analyze(r);
        Assert.Contains(f, x => x.Device == "A" && x.Severity == FindingSeverity.Warning);
        Assert.Contains(f, x => x.Device == "B" && x.Severity == FindingSeverity.Info);
        Assert.DoesNotContain(f, x => x.Device == "C");
    }
}

public class TopologyHelpersTests
{
    [Fact]
    public void NvidiaSmi_ParsesCsv()
    {
        var gpus = NvidiaSmi.Parse("00000000:29:00.0, 3, 3, 8\n");
        var g = Assert.Single(gpus);
        Assert.Equal(0x29, g.Bus);
        Assert.Equal(3, g.GenCurrent);
        Assert.Equal(3, g.HostMaxGen);
        Assert.Equal(8, g.WidthCurrent);
    }

    [Theory]
    [InlineData("PCI bus 41, device 0, function 0", 41)]
    [InlineData("Bus PCI 3, dispositivo 0, función 0", 3)]
    public void BusNumber_FromLocationInfo(string location, int bus) =>
        Assert.Equal(bus, PciTopology.BusNumber(location));

    [Fact]
    public void Smart_ParsesCrcRawValue()
    {
        var data = new byte[362];
        // Segunda entrada (offset 14): atributo 199 con raw = 0x0102 = 258
        data[14] = 199;
        data[14 + 5] = 0x02;
        data[14 + 6] = 0x01;
        Assert.Equal(258UL, SataCrc.ParseAttribute(data, 199));
        Assert.Null(SataCrc.ParseAttribute(data, 5));
    }

    [Fact]
    public void Smart_MatchesDiskByModelWords()
    {
        Assert.True(SataCrc.MatchesModel(@"SCSI\Disk&Ven_TOSHIBA&Prod_HDWD120\4&1234&0&000100_0", "TOSHIBA HDWD120"));
        Assert.False(SataCrc.MatchesModel(@"SCSI\Disk&Ven_&Prod_ST3500418AS\4&1234&0&000000_0", "TOSHIBA HDWD120"));
    }

    [Fact]
    public void PciIds_Parse()
    {
        var ids = PciIds.Parse(@"PCI\VEN_10de&DEV_2D04&SUBSYS_812B1462&REV_A1\6");
        Assert.Equal(new PciIds("10DE", "2D04"), ids);
    }

    [Fact]
    public void RealDatabase_LoadsAndKnowsNarrowGpus()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "chipsets.json");
        Assert.True(File.Exists(path), "data/chipsets.json debe copiarse a la salida");
        var db = ChipsetDatabase.Parse(File.ReadAllText(path));
        Assert.Equal(8, db.GpuLanes("NVIDIA GeForce RTX 5060 Ti"));
        Assert.Equal(8, db.GpuLanes("NVIDIA GeForce RTX 4060"));
        Assert.Equal(4, db.GpuLanes("AMD Radeon RX 6500 XT"));
        Assert.Null(db.GpuLanes("NVIDIA GeForce RTX 4090"));
        Assert.Equal("AMD serie 400 (B450 / X470)", db.FindAmdChipset("43c6")?.Name);
        Assert.True(db.IsAmdChipsetSwitchVendor("1022"));
    }
}
