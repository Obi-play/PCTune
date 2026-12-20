using PCTune.Core.Models;
using PCTune.Core.Profiles;

namespace PCTune.Core.Tests;

/// <summary>Ajuste en memoria para probar sin tocar el sistema.</summary>
internal sealed class FakeTweak(TweakId id, TweakScope scope, Dictionary<TweakId, string?> state) : ITweak
{
    public TweakId Id => id;
    public TweakScope Scope => scope;
    public string Name => id.ToString();
    public bool RequiresReboot => id == TweakId.Hags;
    public IReadOnlyCollection<string> AllowedTargets => ["on", "off", "high", "balanced"];
    public string? ReadRaw() => state.GetValueOrDefault(id);
    public string? ToRaw(string target) => AllowedTargets.Contains(target) ? target.ToUpperInvariant() : throw new ArgumentException(target);
    public bool Matches(string? raw, string target) => raw == ToRaw(target);
    public string Display(string? raw) => raw ?? "ausente";
    public string DisplayTarget(string target) => target;
    public string? Unavailable(string target) => null;
    public bool IsValidRaw(string? raw) => raw is null || raw.All(char.IsLetter);
    public void WriteRaw(string? raw) => state[id] = raw;
}

/// <summary>"Servicio" en proceso: usa el MachineChanges real con un registro temporal.</summary>
internal sealed class InProcessGateway(MachineChanges changes, ChangeJournal journal) : IServiceGateway
{
    public bool Available { get; set; } = true;
    public ServiceResponse? Send(ServiceRequest request) => Available ? changes.Handle(request) : null;
    public List<ChangeRecord> MachineJournal() => journal.Load();
}

public sealed class ProfileApplyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pctune-prof-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<TweakId, string?> _state = new() { [TweakId.PowerPlan] = "BALANCED", [TweakId.Hags] = null, [TweakId.GameMode] = "OFF" };
    private bool _restorePointWorks = true;

    private (ProfileApplier Applier, InProcessGateway Gateway, ChangeJournal Machine) Create()
    {
        var machine = new ChangeJournal(Path.Combine(_dir, "machine.json"));
        var user = new ChangeJournal(Path.Combine(_dir, "user.json"));
        ITweak Factory(TweakId id) => new FakeTweak(id, id == TweakId.GameMode ? TweakScope.User : TweakScope.Machine, _state);
        var changes = new MachineChanges(machine, _ => _restorePointWorks ? (true, "ok") : (false, "protección desactivada"), Factory);
        var gateway = new InProcessGateway(changes, machine);
        return (new ProfileApplier(gateway, user, (id, _) => Factory(id)), gateway, machine);
    }

    private static readonly ProfileDefinition Profile = new() { Id = "p", Name = "Prueba" };

    private static List<PlanItem> Items() =>
    [
        new(TweakId.Hags, "Hags", TweakScope.Machine, "on", null, "", "", false, false, null, true, null),
        new(TweakId.GameMode, "GameMode", TweakScope.User, "on", "OFF", "", "", false, false, null, false, null),
        new(TweakId.PowerPlan, "PowerPlan", TweakScope.Machine, "high", "BALANCED", "", "", false, false, null, false, null),
    ];

    [Fact]
    public void Apply_CreatesRestorePointFirst_AndJournalsBeforeValues()
    {
        var (applier, _, machine) = Create();
        var r = applier.Apply(Profile, Items());

        Assert.True(r.Success, r.Message);
        Assert.True(r.RebootRequired);
        Assert.Equal("HIGH", _state[TweakId.PowerPlan]);
        Assert.Equal("ON", _state[TweakId.Hags]);
        Assert.Equal("ON", _state[TweakId.GameMode]);

        var m = machine.Load();
        Assert.Equal("CreateRestorePoint", m[0].Action);
        Assert.Equal("PowerPlan", m[1].Action); // el plan de energía va antes que el resto
        Assert.Equal("BALANCED", m[1].Before);
        Assert.Null(m.Single(c => c.Action == "Hags").Before);
    }

    [Fact]
    public void Undo_RestoresExactPreviousState()
    {
        var (applier, _, _) = Create();
        applier.Apply(Profile, Items());
        var tx = Assert.Single(applier.History());
        Assert.True(tx.CanUndo);

        var r = applier.Undo(tx);
        Assert.True(r.Success, r.Message);
        Assert.Equal("BALANCED", _state[TweakId.PowerPlan]);
        Assert.Null(_state[TweakId.Hags]);           // no existía: se borra
        Assert.Equal("OFF", _state[TweakId.GameMode]);

        var history = applier.History();
        Assert.Equal(2, history.Count);
        Assert.True(history.Single(t => !t.IsUndo).FullyReverted);
        Assert.False(history.Single(t => !t.IsUndo).CanUndo);
    }

    [Fact]
    public void NoRestorePoint_NothingChanges()
    {
        _restorePointWorks = false;
        var (applier, _, machine) = Create();
        var r = applier.Apply(Profile, Items());
        Assert.False(r.Success);
        Assert.Contains("protección", r.Message);
        Assert.Equal("BALANCED", _state[TweakId.PowerPlan]);
        Assert.Equal("OFF", _state[TweakId.GameMode]);
        Assert.Empty(machine.Load());
    }

    [Fact]
    public void RestorePointFailure_IsFlagged_SoTheUserCanChoose()
    {
        _restorePointWorks = false;
        var (applier, _, _) = Create();
        var r = applier.Apply(Profile, Items());
        Assert.True(r.RestorePointFailed);
    }

    [Fact]
    public void WithoutRestorePoint_ByUserChoice_AppliesAndCanUndo()
    {
        _restorePointWorks = false; // aunque no se pueda crear, el usuario eligió no crearlo
        var (applier, _, machine) = Create();
        var r = applier.Apply(Profile, Items(), createRestorePoint: false);
        Assert.True(r.Success, r.Message);
        Assert.Equal("HIGH", _state[TweakId.PowerPlan]);
        Assert.Equal(MachineChanges.NoRestorePointMarker, machine.Load()[0].Action);

        var tx = Assert.Single(applier.History());
        Assert.False(tx.HadRestorePoint);
        var u = applier.Undo(tx, createRestorePoint: false);
        Assert.True(u.Success, u.Message);
        Assert.Equal("BALANCED", _state[TweakId.PowerPlan]);
        Assert.Equal("OFF", _state[TweakId.GameMode]);
    }

    [Fact]
    public void NoService_NothingChanges()
    {
        var (applier, gateway, _) = Create();
        gateway.Available = false;
        var r = applier.Apply(Profile, Items());
        Assert.False(r.Success);
        Assert.Equal("OFF", _state[TweakId.GameMode]);
    }

    [Fact]
    public void AlreadyApplied_IsSkipped()
    {
        var (applier, _, _) = Create();
        var items = new List<PlanItem> { Items()[2] with { AlreadyApplied = true } };
        var r = applier.Apply(Profile, items);
        Assert.True(r.Success);
        Assert.Empty(r.Changes);
    }

    [Fact]
    public void Service_RejectsValuesOutsideClosedList()
    {
        var (_, gateway, _) = Create();
        gateway.Send(new ServiceRequest(MachineChanges.RestorePointCommand, Transaction: "t1", Description: "x"));
        Assert.False(gateway.Send(new ServiceRequest(MachineChanges.ApplyCommand, TweakId.Hags, "999", "t1"))!.Ok);
        Assert.False(gateway.Send(new ServiceRequest(MachineChanges.ApplyCommand, TweakId.GameMode, "on", "t1"))!.Ok);   // ámbito usuario
        Assert.False(gateway.Send(new ServiceRequest(MachineChanges.ApplyCommand, TweakId.Hags, "on", "sin-punto"))!.Ok); // sin punto de restauración
        Assert.False(gateway.Send(new ServiceRequest("format-c"))!.Ok);
        Assert.False(gateway.Send(new ServiceRequest(MachineChanges.RevertCommand, Transaction: "t1", ChangeId: "no-existe"))!.Ok);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}

public class ProfilePlannerTests
{
    private static ProfileCatalog Catalog() =>
        ProfileCatalog.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "profiles.json")));

    private static HardwareReport Pc(string cpu, CpuVendor vendor, int modules = 2) => new()
    {
        Cpus = [new CpuInfo(cpu, null, vendor, 8, 16, 3900, null, null, null, true)],
        Gpus = [new GpuInfo("NVIDIA GeForce RTX 5060 Ti", GpuVendor.Nvidia, null, null, null, null, null, null)],
        Firmware = new FirmwareInfo(BootMode.Uefi, SecureBootState.Enabled, new TpmState(true, "2.0"), VirtualizationState.Enabled),
        Memory = new MemoryInfo(0, 4, Enumerable.Range(0, modules).Select(_ => new MemoryModule(null, null, 8UL << 30, null, null, MemoryType.DDR4, 3200, 3200, null)).ToList()),
        Computer = new ComputerInfo(null, null, false, false, 0),
    };

    [Fact]
    public void Catalog_Has12Profiles_WithValidReferences()
    {
        var c = Catalog();
        Assert.Equal(12, c.Profiles.Count);
        foreach (var p in c.Profiles)
        {
            Assert.All(p.Bios, b => Assert.True(c.BiosSettings.ContainsKey(b), $"{p.Id}: bios {b}"));
            Assert.All(p.Guided, g => Assert.True(c.Guided.ContainsKey(g), $"{p.Id}: guía {g}"));
            Assert.All(p.Windows, w => Assert.Contains(w.Target, Tweaks.Create(w.Tweak, "C:\\obs64.exe").AllowedTargets));
        }
    }

    [Fact]
    public void Gaming_OnAmd_ShowsCppc_NotIntelDefaults_AndWarnsFourModules()
    {
        var c = Catalog();
        var state = new Dictionary<TweakId, string?>();
        var plan = ProfilePlanner.Build(c.Profiles.Single(p => p.Id == "gaming-competitivo"), c, Pc("AMD Ryzen 7 3800X 8-Core Processor", CpuVendor.Amd, 4),
            id => new FakeTweak(id, TweakScope.Machine, state));
        Assert.Contains(plan.Bios, b => b.Id == "amd-cppc");
        Assert.DoesNotContain(plan.Bios, b => b.Id == "intel-defaults");
        Assert.Contains(plan.Checks, x => x.Title.Contains("4 módulos"));
        Assert.Contains(plan.Checks, x => x.Title.StartsWith("Resizable BAR: probablemente compatible"));
        Assert.Contains(plan.Guided, g => g.Link == "windowsdefender://coreisolation"); // Integridad de memoria: guiado, no automático
    }

    [Fact]
    public void Intel14thGen_ShowsIntelDefaults()
    {
        var c = Catalog();
        var plan = ProfilePlanner.Build(c.Profiles.Single(p => p.Id == "gaming-aaa"), c, Pc("13th Gen Intel(R) Core(TM) i9-14900K", CpuVendor.Intel),
            id => new FakeTweak(id, TweakScope.Machine, []));
        Assert.Contains(plan.Bios, b => b.Id == "intel-defaults");
        Assert.DoesNotContain(plan.Bios, b => b.Id == "amd-cppc");
    }

    [Fact]
    public void MemoryIntegrity_IsNeverAnAutomaticTweak()
    {
        Assert.DoesNotContain(Enum.GetNames<TweakId>(), n => n.Contains("Memory", StringComparison.OrdinalIgnoreCase) || n.Contains("Vmp", StringComparison.OrdinalIgnoreCase));
    }
}
