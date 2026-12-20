using PCTune.Core.Monitoring;
using PCTune.Core.Stress;

namespace PCTune.Core.Tests;

public class StressTests
{
    private static readonly TemperatureCutoffs Cut = new() { Cpu = 95, Gpu = 90, GpuHotspot = 105, Storage = 75 };

    private static SensorSample T(ComponentKind c, string name, float v) => new($"/{c}/{name}", c.ToString(), c, name, SensorKind.Temperature, v);

    private static MonitorFrame Frame(params SensorSample[] s) => new(new SensorReading(DateTimeOffset.Now, [.. s], "test", true), [], []);

    [Fact]
    public void Catalog_Loads_WithCutoffsAndFurmark()
    {
        var c = StressCatalog.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "stress-tools.json")));
        Assert.Equal(95, c.Cutoffs.Cpu);
        Assert.Contains(c.Tools, t => t.Id == "furmark" && t.Kind == StressKind.Gpu && t.Args.Contains("{seconds}"));
        Assert.Contains(c.Tools, t => t.Id == "memtest86" && t.Bootable);
        Assert.All(c.Tools, t => Assert.StartsWith("http", t.Homepage));
    }

    [Fact]
    public void Cutoff_TriggersOnCpuAndGpuLimits()
    {
        Assert.Null(StressRunner.CheckCutoff([T(ComponentKind.Cpu, "Tctl", 94)], StressKind.Cpu, Cut));
        Assert.Contains("95", StressRunner.CheckCutoff([T(ComponentKind.Cpu, "Tctl", 95.5f)], StressKind.Cpu, Cut));
        Assert.NotNull(StressRunner.CheckCutoff([T(ComponentKind.Gpu, "GPU Core", 91)], StressKind.Gpu, Cut));
        Assert.Null(StressRunner.CheckCutoff([T(ComponentKind.Gpu, "GPU Hot Spot", 100)], StressKind.Gpu, Cut));   // límite propio del punto caliente
        Assert.NotNull(StressRunner.CheckCutoff([T(ComponentKind.Gpu, "GPU Memory Junction", 106)], StressKind.Gpu, Cut));
        Assert.Null(StressRunner.CheckCutoff([T(ComponentKind.Storage, "Temp", 80)], StressKind.Cpu, Cut));         // discos solo en pruebas de disco
    }

    [Fact]
    public void MissingCpuSensor_BlocksCpuTest()
    {
        Assert.NotNull(StressRunner.MissingSensor(StressKind.Cpu, Frame(T(ComponentKind.Gpu, "GPU Core", 30))));
        Assert.Null(StressRunner.MissingSensor(StressKind.Cpu, Frame(T(ComponentKind.Cpu, "Tctl", 40))));
        Assert.NotNull(StressRunner.MissingSensor(StressKind.Ram, null));
        Assert.Null(StressRunner.MissingSensor(StressKind.Disk, null));
    }

    [Fact]
    public async Task Runner_CutsOffWhenTooHot()
    {
        var temp = 60f;
        var runner = new StressRunner(() => Frame(T(ComponentKind.Cpu, "Tctl", temp += 20)), Cut);
        var result = await runner.RunAsync(new CpuStressWorkload(threads: 1), TimeSpan.FromSeconds(30));
        Assert.Equal(StressOutcome.StoppedByTemperature, result.Outcome);
        Assert.True(result.Duration < TimeSpan.FromSeconds(10));
        Assert.Equal(100f, result.Peaks[0].Celsius);
    }

    [Fact]
    public async Task BuiltInCpuStress_ShortRun_IsStableAndScores()
    {
        var runner = new StressRunner(() => Frame(T(ComponentKind.Cpu, "Tctl", 50)), Cut);
        var w = new CpuStressWorkload(threads: 2, benchmark: true, singleThreadPart: TimeSpan.FromSeconds(1));
        var result = await runner.RunAsync(w, TimeSpan.FromSeconds(3), isBenchmark: true);
        Assert.Equal(StressOutcome.Stable, result.Outcome);
        Assert.Equal(0, result.Errors);
        Assert.True(result.Scores["CPU un núcleo"] > 0);
        Assert.True(result.Scores["CPU multinúcleo"] > 0);
    }

    [Fact]
    public void Verdicts()
    {
        var w = new CpuStressWorkload();
        Assert.Equal(StressOutcome.Unstable, StressRunner.Verdict(new StressResult { Errors = 1 }, w, null, false, false).Item1);
        Assert.Equal(StressOutcome.Unstable, StressRunner.Verdict(new StressResult { WheaEvents = 2 }, w, null, false, false).Item1);
        Assert.Equal(StressOutcome.Stable, StressRunner.Verdict(new StressResult(), w, null, false, false).Item1);
        Assert.Equal(StressOutcome.Cancelled, StressRunner.Verdict(new StressResult(), w, null, true, false).Item1);
        var furmark = new ExternalToolWorkload(new StressTool { Name = "FurMark", Kind = StressKind.Gpu, Results = "furmark" }, "x.exe", TimeSpan.FromMinutes(1));
        Assert.Equal(StressOutcome.Inconclusive, StressRunner.Verdict(new StressResult(), furmark, null, false, false).Item1);
        Assert.Equal(StressOutcome.ToolClosed, StressRunner.Verdict(new StressResult(), furmark, null, false, true).Item1);
    }

    [Theory]
    [InlineData("FATAL ERROR: Rounding was 0.5, expected less than 0.4", true)]
    [InlineData("Hardware failure detected running 1344K FFT size, consult stress.txt file.", true)]
    [InlineData("Self-test 1344K passed!", false)]
    public void Prime95_ErrorLines(string line, bool error) => Assert.Equal(error, ExternalToolWorkload.Prime95Error(line));

    [Theory]
    [InlineData("frames: 1200 - fps: 143.5 - time: 8.3", 143.5)]
    [InlineData("framerate = 98", 98.0)]
    [InlineData("starting demo", null)]
    public void FurMark_Fps(string line, double? fps) => Assert.Equal(fps, ExternalToolWorkload.ParseFps(line));

    [Fact]
    public void Benchmark_ComparesBeforeAndAfter()
    {
        var before = new StressResult { Scores = { ["CPU multinúcleo"] = 100 }, ScoreUnits = { ["CPU multinúcleo"] = "matrices/s" } };
        var after = new StressResult { Scores = { ["CPU multinúcleo"] = 110, ["Disco"] = 5 } };
        var c = Assert.Single(BenchmarkComparer.Compare(before, after));
        Assert.Equal(10, c.DeltaPercent, 3);
    }

    [Fact]
    public void Locator_OnlyRemembersExpectedExecutable()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pctune-loc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var locator = new ToolLocator(Path.Combine(dir, "h.json"));
            var tool = new StressTool { Id = "prime95", ExeNames = ["prime95.exe"] };
            var wrong = Path.Combine(dir, "otro.exe");
            var right = Path.Combine(dir, "prime95.exe");
            File.WriteAllText(wrong, "");
            File.WriteAllText(right, "");
            Assert.False(locator.Remember(tool, wrong));
            Assert.True(locator.Remember(tool, right));
            Assert.Equal(right, locator.Find(tool));
            Assert.False(SignatureVerifier.Check(right).Signed);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ResultStore_RoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), "pctune-res-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new StressResultStore(path);
            store.Add(new StressResult { Test = "A", Outcome = StressOutcome.Stable, Peaks = [new("CPU", "Tctl", 80)] });
            var r = Assert.Single(store.Load());
            Assert.Equal(StressOutcome.Stable, r.Outcome);
            Assert.Equal(80, r.Peaks[0].Celsius);
        }
        finally { File.Delete(path); }
    }
}
