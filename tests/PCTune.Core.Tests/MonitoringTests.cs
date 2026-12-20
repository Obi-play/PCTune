using PCTune.Core.Models;
using PCTune.Core.Monitoring;

namespace PCTune.Core.Tests;

public class AlertEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    private static SensorReading At(int seconds, float cpu, string id = "/amdcpu/0/temperature/2") =>
        new(T0.AddSeconds(seconds), [new SensorSample(id, "Ryzen", ComponentKind.Cpu, "Core (Tctl/Tdie)", SensorKind.Temperature, cpu)], "test", true);

    private static AlertEngine Engine() => new(new AlertRules
    {
        SustainSeconds = 5,
        Hysteresis = 3,
        Rules = [new() { Component = ComponentKind.Cpu, Warning = 90, Critical = 95 }],
    });

    [Fact]
    public void ShortSpike_DoesNotAlert()
    {
        var e = Engine();
        Assert.Empty(e.Evaluate(At(0, 92)));
        Assert.Empty(e.Evaluate(At(2, 92)));
        Assert.Empty(e.Evaluate(At(3, 70)));
        Assert.Empty(e.Evaluate(At(10, 70)));
    }

    [Fact]
    public void SustainedHeat_RaisesWarningThenCritical_ThenClearsWithHysteresis()
    {
        var e = Engine();
        e.Evaluate(At(0, 91));
        var raised = e.Evaluate(At(5, 91));
        Assert.Equal(FindingSeverity.Warning, Assert.Single(raised).Severity);

        e.Evaluate(At(6, 96));
        var critical = e.Evaluate(At(11, 96));
        Assert.Equal(FindingSeverity.Critical, Assert.Single(critical).Severity);

        Assert.Empty(e.Evaluate(At(12, 88)));   // por encima de 90 - 3: sigue activa
        var cleared = Assert.Single(e.Evaluate(At(13, 86)));
        Assert.True(cleared.Cleared);
        Assert.Empty(e.Active);
    }

    [Fact]
    public void RealAlertsJson_GpuHotspotHasHigherThreshold()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "alerts.json");
        var rules = AlertRules.Parse(File.ReadAllText(path));
        var core = new SensorSample("/gpu-nvidia/0/temperature/0", "RTX", ComponentKind.Gpu, "GPU Core", SensorKind.Temperature, 50);
        var hotspot = core with { Id = "/gpu-nvidia/0/temperature/2", Name = "GPU Hot Spot" };
        var nvme = new SensorSample("/nvme/1/temperature/0", "SSD", ComponentKind.Storage, "Composite Temperature", SensorKind.Temperature, 40);
        var hdd = nvme with { Id = "/hdd/0/temperature/0" };
        Assert.Equal(85, rules.Find(core)!.Warning);
        Assert.Equal(95, rules.Find(hotspot)!.Warning);
        Assert.Equal(70, rules.Find(nvme)!.Warning);
        Assert.Equal(55, rules.Find(hdd)!.Warning);
    }
}

public class ThrottleTests
{
    [Fact]
    public void NoLimit_NoThrottle() => Assert.Empty(ThrottleDetector.EvaluateCpu(100, 95));

    [Fact]
    public void LimitWithHighTemp_IsThermal() =>
        Assert.Equal(ThrottleKind.Thermal, Assert.Single(ThrottleDetector.EvaluateCpu(70, 96)).Kind);

    [Fact]
    public void LimitWithLowTemp_IsPower() =>
        Assert.Equal(ThrottleKind.Power, Assert.Single(ThrottleDetector.EvaluateCpu(80, 60)).Kind);

    [Fact]
    public void LimitWithoutTemperature_IsPower() =>
        Assert.Equal(ThrottleKind.Power, Assert.Single(ThrottleDetector.EvaluateCpu(80, null)).Kind);

    [Fact]
    public void NvidiaReasons_Parse()
    {
        var g = NvidiaClockReasons.Parse("0, NVIDIA GeForce RTX 5060 Ti, 83, Active, Not Active, Not Active, Not Active");
        Assert.NotNull(g);
        Assert.True(g!.Thermal);
        Assert.False(g.PowerCap);
        Assert.Equal(83, g.Temperature);
    }
}

public class HistoryTests
{
    [Fact]
    public void Store_RoundTripsTemperaturesOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pctune-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new HistoryStore(dir);
            var now = DateTimeOffset.Now;
            store.Append(new SensorReading(now, [
                new("/cpu/t", "CPU", ComponentKind.Cpu, "Tctl", SensorKind.Temperature, 55.5f),
                new("/cpu/fan", "Placa", ComponentKind.Motherboard, "Fan #1", SensorKind.Fan, 900),
            ], "test", true));
            store.Append(new SensorReading(now.AddSeconds(1), [new("/cpu/t", "CPU", ComponentKind.Cpu, "Tctl", SensorKind.Temperature, 99)], "test", true)); // < intervalo: se ignora

            var loaded = store.Load(now.AddMinutes(-1));
            var (component, name, points) = Assert.Single(loaded).Value;
            Assert.Equal("CPU", component);
            Assert.Equal("Tctl", name);
            Assert.Equal(55.5f, Assert.Single(points).Value);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void History_TracksMinMaxAndWindow()
    {
        var h = new SensorHistory(capacityPerSensor: 3);
        var t = DateTimeOffset.Now;
        foreach (var (i, v) in new[] { (0, 40f), (1, 60f), (2, 50f), (3, 45f) })
            h.Add(new SensorReading(t.AddSeconds(i), [new("/x", "C", ComponentKind.Cpu, "T", SensorKind.Temperature, v)], "test", true));
        var s = Assert.Single(h.All());
        Assert.Equal(40f, s.Min);
        Assert.Equal(60f, s.Max);
        Assert.Equal(3, h.Points("/x", TimeSpan.FromMinutes(1), t.AddSeconds(3)).Count); // capacidad 3
    }
}
