using PCTune.Core.Bios;
using PCTune.Core.Models;
using PCTune.Core.Profiles;
using PCTune.Core.Topology;

namespace PCTune.Core.Tests;

public class BiosGuideTests
{
    private static readonly BoardDatabase Db = BoardDatabase.Load(Path.Combine(AppContext.BaseDirectory, "data", "boards"));
    private static readonly ProfileCatalog Catalog = ProfileCatalog.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "profiles.json")));

    private static HardwareReport Pc(string boardMaker = "Micro-Star International Co., Ltd", string boardModel = "B450-A PRO MAX (MS-7B86)",
        CpuVendor vendor = CpuVendor.Amd, string part = "KHX3200C16D4/8GX", uint configured = 3133, bool secureBoot = true, BootMode boot = BootMode.Uefi) => new()
    {
        Cpus = [new CpuInfo(vendor == CpuVendor.Amd ? "AMD Ryzen 7 3800X" : "Intel Core i7-12700K", null, vendor, 8, 16, 3900, null, null, null, true)],
        Gpus = [new GpuInfo("NVIDIA GeForce RTX 5060 Ti", GpuVendor.Nvidia, null, null, null, null, null, null)],
        Board = new BoardInfo(boardMaker, boardModel, null, null, "M.P1", null, null),
        Firmware = new FirmwareInfo(boot, secureBoot ? SecureBootState.Enabled : SecureBootState.Disabled, new TpmState(true, "2.0"), VirtualizationState.Enabled),
        Memory = new MemoryInfo(0, 4, [new MemoryModule(null, null, 8UL << 30, null, part, MemoryType.DDR4, configured, configured, null)]),
        Drivers = [new DriverInfo("Controladora SATA AHCI estándar", "HDC", null, null, null, null, true, null, "mshdc.inf", null, null)],
    };

    [Fact]
    public void Database_LoadsFourVendorsAndGeneric()
    {
        Assert.Equal(["ASRock", "ASUS", "Gigabyte", "MSI"], Db.Vendors.Select(v => v.Vendor).Order().ToArray());
        Assert.NotEmpty(Db.Generic.Settings);
    }

    [Fact]
    public void AllVendors_CoverEveryBiosSettingOfTheProfiles()
    {
        var ids = Catalog.BiosSettings.Keys;
        foreach (var vendor in Db.Vendors.Append(Db.Generic))
            foreach (var id in ids)
                foreach (var cpu in new[] { CpuVendor.Amd, CpuVendor.Intel })
                    Assert.True(Db.StepsFor(vendor, null, id, cpu).Count > 0, $"{vendor.Vendor} {cpu}: falta {id}");
    }

    [Fact]
    public void Msi_B450_UsesAXmpModelOverride()
    {
        var (guide, known) = Db.Resolve(Pc().Board, null);
        Assert.True(known);
        Assert.Equal("MSI", guide.Vendor);
        Assert.Equal("A-XMP", Db.StepsFor(guide, "B450-A PRO MAX (MS-7B86)", "xmp", CpuVendor.Amd)[0].Option);
        Assert.Equal("XMP", Db.StepsFor(guide, "PRO Z790-A", "xmp", CpuVendor.Intel)[0].Option);
    }

    [Fact]
    public void Asus_TpmDependsOnPlatform()
    {
        var asus = Db.Vendors.Single(v => v.Vendor == "ASUS");
        Assert.Contains(Db.StepsFor(asus, null, "secure-boot-tpm", CpuVendor.Amd), s => s.Value == "Firmware TPM");
        Assert.Contains(Db.StepsFor(asus, null, "secure-boot-tpm", CpuVendor.Intel), s => s.Option == "PTT");
    }

    [Fact]
    public void UnknownBoard_FallsBackToGeneric()
    {
        var (guide, known) = Db.Resolve(new BoardInfo("Biostar", "B550MH", null, null, null, null, null), null);
        Assert.False(known);
        Assert.Equal("Genérica", guide.Vendor);
    }

    [Theory]
    [InlineData("KHX3200C16D4/8GX", 3200)]
    [InlineData("CMK16GX4M2E3200C16", 3200)]
    [InlineData("F4-3600C16-8GVKC", 3600)]
    [InlineData("M378A1K43CB2-CTD", null)]
    public void RatedSpeed_FromPartNumber(string part, int? expected) =>
        Assert.Equal(expected, BiosStatusDetector.RatedFromPart(part));

    [Fact]
    public void Xmp_OffWhenRamRunsAtJedec()
    {
        var hw = Pc(configured: 2133);
        Assert.Equal(BiosStatus.Missing, BiosStatusDetector.Detect("xmp", hw, null).Status);
        Assert.Equal(BiosStatus.Done, BiosStatusDetector.Detect("xmp", Pc(), null).Status);
    }

    [Fact]
    public void Rebar_FromBar1Size()
    {
        Assert.Equal(BiosStatus.Done, BiosStatusDetector.Detect("rebar", Pc(), 16384).Status);
        Assert.Equal(BiosStatus.Missing, BiosStatusDetector.Detect("rebar", Pc(), 256).Status);
        Assert.Equal(BiosStatus.Unknown, BiosStatusDetector.Detect("rebar", Pc(), null).Status);
    }

    [Fact]
    public void NvidiaBar1_Parses() =>
        Assert.Equal(16384, NvidiaSmi.ParseBar1("    BAR1 Memory Usage\n        Total                         : 16384 MiB\n        Used : 1 MiB"));

    [Fact]
    public void Guide_OnlyListsMissingOrUnknown_InSafeOrder_WithLegacyWarning()
    {
        var hw = Pc(configured: 2133, secureBoot: false, boot: BootMode.Legacy);
        var guide = BiosGuideBuilder.Build(Catalog.Profiles.Single(p => p.Id == "gaming-competitivo"), Catalog, hw, Db, bar1MiB: 256);

        var ids = guide.Todo.Select(t => t.Id).ToList();
        Assert.Equal("csm-off", ids[0]);                               // primero el modo de arranque
        Assert.True(ids.IndexOf("above4g") < ids.IndexOf("rebar"));     // Above 4G antes que ReBAR
        Assert.Equal("xmp", ids[^1]);                                   // la memoria al final
        Assert.Contains("MBR2GPT", guide.Todo.Single(t => t.Id == "csm-off").Warning);
        Assert.Contains("overclock", guide.Todo.Single(t => t.Id == "xmp").Warning ?? "", StringComparison.Ordinal); // 1 módulo: aviso general
        Assert.DoesNotContain(guide.Todo, t => t.Id == "intel-defaults"); // AMD
    }

    [Fact]
    public void Guide_ForThisKindOfPc_MarksDoneItems()
    {
        var guide = BiosGuideBuilder.Build(Catalog.Profiles.Single(p => p.Id == "gaming-competitivo"), Catalog, Pc(), Db, bar1MiB: 16384);
        Assert.Contains(guide.Done, d => d.Id == "rebar");
        Assert.Contains(guide.Done, d => d.Id == "xmp");
        Assert.Contains(guide.Done, d => d.Id == "secure-boot-tpm");
        Assert.All(guide.Todo, t => Assert.NotEqual(BiosStatus.Done, t.Status));
    }

    [Fact]
    public void Pdf_IsGenerated()
    {
        var guide = BiosGuideBuilder.Build(Catalog.Profiles.Single(p => p.Id == "servidor"), Catalog,
            Pc("Biostar Group", "B550MH"), Db, bar1MiB: null);
        var bytes = PCTune.Pdf.BiosGuidePdf.GenerateBytes(guide);
        Assert.True(bytes.Length > 5000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
    }
}
