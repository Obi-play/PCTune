using PCTune.Core.Drivers;
using PCTune.Core.Profiles;
using PCTune.Core.Topology.Interop;

namespace PCTune.Core.Tests;

public class DriverCleanupTests
{
    private static DriverPackage P(string oem, string original, string cls, int year, string provider = "Fabricante") =>
        new(oem, original, provider, cls, new DateTime(year, 1, 1), "1.0");

    private static DeviceTree.DriverUse Dev(string inf, bool present, DateTime? removed = null) =>
        new(Guid.NewGuid().ToString(), "Dispositivo", "X", inf, present, removed, removed);

    private static readonly DateTime Now = new(2026, 12, 20);

    [Fact]
    public void InUse_IsNeverProposed_EvenIfOld()
    {
        var r = DriverCleanup.Analyze([P("oem1.inf", "nvhda.inf", "MEDIA", 2020), P("oem2.inf", "nvhda.inf", "MEDIA", 2026)],
            [Dev("oem1.inf", present: true)], Now, 180);
        Assert.Equal(CleanupReason.None, r.Single(x => x.Package.PublishedName == "oem1.inf").Reason);
    }

    [Fact]
    public void OldVersions_AreProposed_NewestKept()
    {
        var r = DriverCleanup.Analyze([P("oem1.inf", "gameflt.inf", "HSM", 2024), P("oem2.inf", "gameflt.inf", "HSM", 2026)], [], Now, 180);
        Assert.Equal(CleanupReason.OldVersion, r.Single(x => x.Package.PublishedName == "oem1.inf").Reason);
        Assert.Equal(CleanupReason.None, r.Single(x => x.Package.PublishedName == "oem2.inf").Reason); // HSM sin uso: puede usarlo un servicio
    }

    [Fact]
    public void DeviceGoneLongAgo_IsProposed_RecentIsKept()
    {
        var pkgs = new List<DriverPackage> { P("oem5.inf", "razer.inf", "HIDClass", 2020), P("oem6.inf", "pad.inf", "HIDClass", 2025) };
        var r = DriverCleanup.Analyze(pkgs, [Dev("oem5.inf", false, Now.AddDays(-400)), Dev("oem6.inf", false, Now.AddDays(-10))], Now, 180);
        Assert.Equal(CleanupReason.DeviceGone, r.Single(x => x.Package.PublishedName == "oem5.inf").Reason);
        Assert.Equal(CleanupReason.None, r.Single(x => x.Package.PublishedName == "oem6.inf").Reason);
    }

    [Fact]
    public void Unused_OnlyForPeripheralClasses()
    {
        var r = DriverCleanup.Analyze([P("oem7.inf", "logi.inf", "HIDClass", 2025), P("oem8.inf", "vboxnetlwf.inf", "NetService", 2025),
            P("oem9.inf", "chipset.inf", "System", 2015)], [], Now, 180);
        Assert.Equal(CleanupReason.Unused, r.Single(x => x.Package.PublishedName == "oem7.inf").Reason);
        Assert.Equal(CleanupReason.None, r.Single(x => x.Package.PublishedName == "oem8.inf").Reason);
        Assert.Equal(CleanupReason.None, r.Single(x => x.Package.PublishedName == "oem9.inf").Reason);
    }

    [Fact]
    public void Inf_IsParsed_WithStringsAndCatalogFallback()
    {
        string[] inf =
        [
            "[Version]", "Signature=\"$WINDOWS NT$\"", "Class=MEDIA", "Provider=%ProviderName% ; comentario", "DriverVer=12/27/2024,1.4.5.7", "CatalogFile=nvhda.cat",
            "[Strings]", "ProviderName=\"NVIDIA Corporation\"",
        ];
        var p = DriverStore.ParseInf("oem1.inf", inf, original: null);
        Assert.Equal("NVIDIA Corporation", p.Provider);
        Assert.Equal("MEDIA", p.Class);
        Assert.Equal(new DateTime(2024, 12, 27), p.Date);
        Assert.Equal("1.4.5.7", p.Version);
        Assert.Equal("nvhda.inf", p.OriginalName);
    }

    [Theory]
    [InlineData("oem12.inf", true)]
    [InlineData("OEM3.INF", true)]
    [InlineData("nvhda.inf", false)]
    [InlineData("oem1.inf /force", false)]
    [InlineData("..\\oem1.inf", false)]
    public void PublishedName_Validation(string name, bool valid) => Assert.Equal(valid, DriverStore.IsValidPublishedName(name));

    [Fact]
    public void Links_BoardModelAndVendorId()
    {
        Assert.Equal("B450-A PRO MAX", DriverUpdates.BoardModel("B450-A PRO MAX (MS-7B86)"));
        Assert.Equal("10DE", DriverUpdates.VendorId(@"PCI\VEN_10DE&DEV_2D04"));
        Assert.Equal("046D", DriverUpdates.VendorId(@"HID\VID_046D&PID_C539"));
        var links = DriverLinks.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "drivers.json")));
        Assert.All(links.Vendors, v => Assert.StartsWith("https://", v.Url));
        Assert.Contains(links.Boards, b => b.Name == "MSI");
    }
}

/// <summary>Almacén de drivers simulado.</summary>
internal sealed class FakeDriverOps : IDriverStoreOps
{
    public HashSet<string> Store { get; } = ["oem5.inf", "oem6.inf"];
    public HashSet<string> InUse { get; } = ["oem6.inf"];
    public List<string> Restored { get; } = [];

    public string? CheckRemovable(string name) =>
        !Store.Contains(name) ? "No está." : InUse.Contains(name) ? "Lo usa un dispositivo conectado." : null;

    public string Remove(string name, string backupDir)
    {
        Directory.CreateDirectory(backupDir);
        File.WriteAllText(Path.Combine(backupDir, "copia.inf"), name);
        Store.Remove(name);
        return "razer.inf";
    }

    public void Restore(string backupDir)
    {
        var name = File.ReadAllText(Path.Combine(backupDir, "copia.inf"));
        Store.Add(name);
        Restored.Add(name);
    }
}

public sealed class DriverRemovalServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pctune-drv-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void RemoveWithBackup_ThenUndoRestores()
    {
        var journal = new ChangeJournal(Path.Combine(_dir, "m.json"));
        var ops = new FakeDriverOps();
        var changes = new MachineChanges(journal, _ => (true, "ok"), null, ops, Path.Combine(_dir, "copias"));
        var applier = new ProfileApplier(new InProcessGateway(changes, journal), new ChangeJournal(Path.Combine(_dir, "u.json")));

        var r = applier.RemoveDrivers(["oem5.inf", "oem6.inf"]);
        Assert.False(r.Success);                        // oem6 está en uso: se niega
        Assert.Contains("oem6.inf", r.Message);
        Assert.DoesNotContain("oem5.inf", ops.Store);
        Assert.Contains("oem6.inf", ops.Store);

        var tx = applier.History().Single(t => t.Profile == ProfileApplier.DriverCleanupName);
        Assert.True(tx.CanUndo);
        Assert.True(applier.Undo(tx).Success);
        Assert.Equal(["oem5.inf"], ops.Restored);
    }

    [Fact]
    public void Service_RejectsInvalidNames_AndBackupsOutsideItsFolder()
    {
        var journal = new ChangeJournal(Path.Combine(_dir, "m.json"));
        var changes = new MachineChanges(journal, _ => (true, "ok"), null, new FakeDriverOps(), Path.Combine(_dir, "copias"));
        changes.Handle(new ServiceRequest(MachineChanges.RestorePointCommand, Transaction: "t", Description: "x"));
        Assert.False(changes.Handle(new ServiceRequest(MachineChanges.RemoveDriverCommand, Target: "oem5.inf /force", Transaction: "t")).Ok);
        Assert.False(changes.Handle(new ServiceRequest(MachineChanges.RemoveDriverCommand, Target: "oem5.inf", Transaction: "sin-inicio")).Ok);

        // Un registro manipulado que apunte fuera de la carpeta de copias no se restaura.
        journal.Add(new ChangeRecord { Id = "falso", TransactionId = "t", Action = "RemoveDriverPackage", Before = @"C:\Windows\INF", Scope = TweakScope.Machine });
        Assert.False(changes.Handle(new ServiceRequest(MachineChanges.RevertCommand, Transaction: "t", ChangeId: "falso")).Ok);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}

public class PeripheralTests
{
    [Theory]
    [InlineData("2560x1440@240", true)]
    [InlineData("1920x1080@60", true)]
    [InlineData("2560x1440", false)]
    [InlineData("abc", false)]
    public void RefreshRate_RawFormat(string raw, bool valid) =>
        Assert.Equal(valid, PCTune.Core.Peripherals.RefreshRateTweak.Parse(raw) is not null);

    [Fact]
    public void Mouse_AccelerationValues()
    {
        var t = Tweaks.Create(TweakId.MouseAcceleration);
        Assert.Equal("0,0,0", t.ToRaw("off"));
        Assert.True(t.Matches("0,0,0", "off"));
        Assert.False(t.Matches("1,6,10", "off"));
        Assert.False(t.IsValidRaw("1,6,10;rm"));
    }

    [Fact]
    public void UsbSelectiveSuspend_IsMachineScope_WithClosedValues()
    {
        var t = Tweaks.Create(TweakId.UsbSelectiveSuspend);
        Assert.Equal(TweakScope.Machine, t.Scope);
        Assert.Equal(["on", "off"], t.AllowedTargets.Order().Reverse().ToArray());
        Assert.False(t.IsValidRaw("2"));
    }
}
