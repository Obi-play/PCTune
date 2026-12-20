using PCTune.Core.Health;
using PCTune.Core.Models;

namespace PCTune.Core.Tests;

public class HealthAnalyzerTests
{
    private static HealthReport With(DiskHealthInfo d) => new() { Disks = [d], SmartAvailable = true };

    private static DiskHealthInfo Ssd() => new() { Name = "SSD", Bus = DiskBusType.Nvme, Media = DiskMediaType.Ssd, WindowsHealth = DiskHealth.Healthy };

    [Fact]
    public void HealthyDisk_NoFindings() => Assert.Empty(HealthAnalyzer.Analyze(With(Ssd())));

    [Theory]
    [InlineData(50, null)]
    [InlineData(75, FindingSeverity.Warning)]
    [InlineData(95, FindingSeverity.Critical)]
    public void Wear_Thresholds(int wear, FindingSeverity? expected)
    {
        var d = Ssd();
        d.WearPercent = wear;
        var f = HealthAnalyzer.Analyze(With(d));
        if (expected is null) Assert.Empty(f);
        else Assert.Equal(expected, Assert.Single(f).Severity);
    }

    [Fact]
    public void ReallocatedAndPending_AreReported()
    {
        var d = new DiskHealthInfo { Name = "HDD", Bus = DiskBusType.Sata, Media = DiskMediaType.Hdd, Reallocated = 60, Pending = 2 };
        var f = HealthAnalyzer.Analyze(With(d));
        Assert.Contains(f, x => x.Severity == FindingSeverity.Critical && x.Title.Contains("reasignados"));
        Assert.Contains(f, x => x.Title.Contains("pendientes"));
    }

    [Fact]
    public void PredictFailure_IsCritical() =>
        Assert.Contains(HealthAnalyzer.Analyze(With(new DiskHealthInfo { Name = "X", PredictFailure = true })),
            x => x.Severity == FindingSeverity.Critical);

    [Fact]
    public void WithoutSmart_ExplainsWhy() =>
        Assert.Contains(HealthAnalyzer.Analyze(new HealthReport { Disks = [Ssd()], SmartAvailable = false }),
            x => x.Title == "Datos SMART no disponibles");

    [Theory]
    [InlineData(5000u, 5000u, null)]
    [InlineData(5000u, 3900u, FindingSeverity.Info)]
    [InlineData(5000u, 2500u, FindingSeverity.Warning)]
    public void Battery_Thresholds(uint designed, uint full, FindingSeverity? expected)
    {
        var f = HealthAnalyzer.Analyze(new HealthReport { Batteries = [new BatteryInfo("BAT0", designed, full, 300, "LION")] });
        if (expected is null) Assert.Empty(f);
        else Assert.Equal(expected, Assert.Single(f).Severity);
    }

    [Fact]
    public void NvmeCriticalWarning_IsDecoded() =>
        Assert.Contains("solo lectura", HealthAnalyzer.DecodeNvmeWarning(0x08));
}

public class HealthParsingTests
{
    [Fact]
    public void NvmeHealthLog_Parses()
    {
        var log = new byte[512];
        log[0] = 0;                                         // sin avisos
        BitConverter.TryWriteBytes(log.AsSpan(1), (ushort)(273 + 41));
        log[3] = 100; log[4] = 10; log[5] = 7;              // reserva, umbral, desgaste
        BitConverter.TryWriteBytes(log.AsSpan(48), 39_062_500UL);   // 20 TB escritos
        BitConverter.TryWriteBytes(log.AsSpan(128), 12_345UL);
        BitConverter.TryWriteBytes(log.AsSpan(144), 42UL);
        BitConverter.TryWriteBytes(log.AsSpan(160), 0UL);

        var d = new DiskHealthInfo();
        DiskHealthReader.ApplyNvmeHealthLog(d, log);
        Assert.Equal(41, d.TemperatureC);
        Assert.Equal(100, d.AvailableSparePercent);
        Assert.Equal(7, d.WearPercent);
        Assert.Equal(2000UL, d.TerabytesWrittenTimes100);
        Assert.Equal(12_345UL, d.PowerOnHours);
        Assert.Equal(42UL, d.UnsafeShutdowns);
        Assert.Equal((byte)0, d.NvmeCriticalWarning);
    }

    [Fact]
    public void BatteryInformation_Parses()
    {
        var info = new byte[36];
        BitConverter.TryWriteBytes(info.AsSpan(0), 0x80000000u); // BATTERY_SYSTEM_BATTERY
        "LION"u8.CopyTo(info.AsSpan(8));
        BitConverter.TryWriteBytes(info.AsSpan(12), 57_000u);
        BitConverter.TryWriteBytes(info.AsSpan(16), 45_600u);
        BitConverter.TryWriteBytes(info.AsSpan(32), 312u);
        var b = BatteryReader.Parse("BAT0", info);
        Assert.NotNull(b);
        Assert.Equal(80, b!.HealthPercent!.Value, 1);
        Assert.Equal(312u, b.CycleCount);
        Assert.Equal("LION", b.Chemistry);
    }

    [Fact]
    public void BatteryInformation_RelativeCapacityIsIgnored()
    {
        var info = new byte[36];
        BitConverter.TryWriteBytes(info.AsSpan(0), 0x40000000u);
        BitConverter.TryWriteBytes(info.AsSpan(12), 100u);
        Assert.Null(BatteryReader.Parse("UPS", info));
    }

    [Fact]
    public void RealEventRules_LoadAndEscalate()
    {
        var rules = EventRules.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "events.json")));
        var corrected = rules.Rules.Single(r => r.Category == "whea-corrected");
        Assert.Equal(FindingSeverity.Info, EventRules.SeverityFor(corrected, 2));
        Assert.Equal(FindingSeverity.Warning, EventRules.SeverityFor(corrected, 10));
        Assert.Equal(FindingSeverity.Critical, rules.Rules.Single(r => r.Category == "whea-fatal").Severity);
    }
}
