using System.Text.Json;
using System.Text.Json.Serialization;
using PCTune.Core.Models;

namespace PCTune.Core.Profiles;

/// <summary>Lista CERRADA de ajustes de Windows que PCTune sabe aplicar y deshacer.</summary>
public enum TweakId
{
    PowerPlan, Hags, FastStartup, SleepTimeoutAc, HibernateTimeoutAc, GameMode, ObsGpuPreference,
    // Periféricos (etapa 8)
    RefreshRate, MouseAcceleration, DefaultAudioOutput, UsbSelectiveSuspend,
}

/// <summary>User = lo aplica la app (HKCU, sin privilegios). Machine = lo aplica PCTune.Service.</summary>
public enum TweakScope { User, Machine }

public sealed class ProfileCatalog
{
    public int Schema { get; set; } = 1;
    public Dictionary<string, BiosSetting> BiosSettings { get; set; } = [];
    public Dictionary<string, GuidedChange> Guided { get; set; } = [];
    public List<ProfileDefinition> Profiles { get; set; } = [];

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static ProfileCatalog Parse(string json) => JsonSerializer.Deserialize<ProfileCatalog>(json, Options) ?? new ProfileCatalog();

    public static ProfileCatalog LoadDefault()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "profiles.json");
        return File.Exists(path) ? Parse(File.ReadAllText(path)) : new ProfileCatalog();
    }
}

public sealed class ProfileDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<WindowsChange> Windows { get; set; } = [];
    public List<string> Bios { get; set; } = [];
    public List<string> Checks { get; set; } = [];
    public List<string> Guided { get; set; } = [];
    public List<string> Notes { get; set; } = [];

    public override string ToString() => Name;
}

public sealed class WindowsChange
{
    public TweakId Tweak { get; set; }
    public string Target { get; set; } = "";
    public bool Optional { get; set; }
    public string? Warning { get; set; }
}

public sealed class BiosSetting
{
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>amd, intel o intel-13-14: solo se muestra en esas plataformas.</summary>
    public string? Condition { get; set; }
}

public sealed class GuidedChange
{
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string? Warning { get; set; }
    /// <summary>Página o herramienta de Windows que se abre para que el usuario haga el cambio.</summary>
    public string? Link { get; set; }
}

/// <summary>Un cambio aplicado. Guarda el estado exacto anterior para poder deshacerlo.</summary>
public sealed class ChangeRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string TransactionId { get; set; } = "";
    public string Profile { get; set; } = "";
    public DateTimeOffset Time { get; set; } = DateTimeOffset.Now;
    public TweakScope Scope { get; set; }
    /// <summary>"CreateRestorePoint" o un <see cref="TweakId"/>.</summary>
    public string Action { get; set; } = "";
    public string? Target { get; set; }
    /// <summary>Valor bruto anterior (null = no existía).</summary>
    public string? Before { get; set; }
    public string? After { get; set; }
    public string Description { get; set; } = "";
    public bool RequiresReboot { get; set; }
    public DateTimeOffset? RevertedAt { get; set; }
}

// ---- Resultado del planificador (lo que se muestra antes de aplicar) ----

public sealed record PlanItem(
    TweakId Tweak, string Name, TweakScope Scope, string Target,
    string? CurrentRaw, string CurrentText, string TargetText,
    bool AlreadyApplied, bool Optional, string? Warning, bool RequiresReboot, string? Unavailable,
    /// <summary>Parámetro del ajuste (p. ej. la pantalla en RefreshRate). Se guarda en el registro para deshacer.</summary>
    string? Param = null);

public sealed record BiosItem(string Id, string Name, string Detail);

public sealed record CheckItem(FindingSeverity Severity, string Title, string Detail);

public sealed record ProfilePlan(
    ProfileDefinition Profile,
    List<PlanItem> Windows,
    List<BiosItem> Bios,
    List<CheckItem> Checks,
    List<GuidedChange> Guided);

public sealed record ApplyOutcome(bool Success, string Message, List<ChangeRecord> Changes, bool RebootRequired, bool RestorePointFailed = false);
