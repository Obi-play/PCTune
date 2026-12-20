using PCTune.Core.Monitoring;
using PCTune.Core.Privileged;

namespace PCTune.Core.Profiles;

/// <summary>Acceso al servicio (interfaz para poder probar sin él).</summary>
public interface IServiceGateway
{
    ServiceResponse? Send(ServiceRequest request);
    List<ChangeRecord> MachineJournal();
}

public sealed class PipeServiceGateway : IServiceGateway
{
    public ServiceResponse? Send(ServiceRequest request) => ServiceClient.Send(request);
    public List<ChangeRecord> MachineJournal() => new ChangeJournal(ChangeJournal.MachinePath).Load();
}

/// <summary>Una operación del historial (aplicar un perfil o deshacerlo), con sus cambios.</summary>
public sealed record ChangeTransaction(string Id, string Profile, DateTimeOffset Time, List<ChangeRecord> Changes)
{
    public bool IsUndo => Profile.StartsWith(ProfileApplier.UndoPrefix, StringComparison.Ordinal);
    public bool FullyReverted => Changes.Where(c => !MachineChanges.IsMarker(c.Action)).All(c => c.RevertedAt is not null);
    public bool CanUndo => !IsUndo && !FullyReverted && Changes.Any(c => !MachineChanges.IsMarker(c.Action));
    public bool HadRestorePoint => Changes.Any(c => c.Action == nameof(PrivilegedAction.CreateRestorePoint));
}

/// <summary>
/// Aplica y deshace perfiles. Orden fijo: 1) punto de restauración, salvo que el usuario elija no crearlo (si falla, no se cambia nada),
/// 2) ajustes del sistema por el servicio, 3) ajustes del usuario en la app. Cada cambio queda registrado
/// con su valor anterior. Deshacer recorre los cambios en orden inverso, también tras un punto de restauración.
/// </summary>
public sealed class ProfileApplier(IServiceGateway service, ChangeJournal userJournal, Func<TweakId, string?, ITweak>? tweakFactory = null)
{
    public const string UndoPrefix = "Deshacer: ";
    private readonly Func<TweakId, string?, ITweak> _tweaks = tweakFactory ?? ((id, path) => Tweaks.Create(id, path));

    public ApplyOutcome Apply(ProfileDefinition profile, IReadOnlyList<PlanItem> selected, IProgress<string>? progress = null, bool createRestorePoint = true)
    {
        var items = selected.Where(i => !i.AlreadyApplied && i.Unavailable is null).ToList();
        if (items.Count == 0) return new ApplyOutcome(true, "No hay nada que cambiar: el equipo ya cumple el perfil.", [], false);

        var tx = Guid.NewGuid().ToString("N");
        if (createRestorePoint) progress?.Report("Creando punto de restauración… (puede tardar un minuto)");
        var rp = service.Send(new ServiceRequest(MachineChanges.RestorePointCommand, Transaction: tx, Profile: profile.Name,
            Description: $"PCTune: {profile.Name}", WithRestorePoint: createRestorePoint));
        if (rp is null) return Fail("El servicio de PCTune no está en marcha: no se ha cambiado nada. Instálalo con scripts\\instalar-servicio.ps1.");
        if (!rp.Ok) return new ApplyOutcome(false, (rp.Error ?? "No se pudo crear el punto de restauración.") + " No se ha cambiado nada.", [], false, rp.RestorePointFailed);

        var done = new List<ChangeRecord> { rp.Change! };
        // El plan de energía va primero: los tiempos de suspensión se aplican sobre el plan activo.
        foreach (var item in items.Where(i => i.Scope == TweakScope.Machine).OrderBy(i => i.Tweak == TweakId.PowerPlan ? 0 : 1))
        {
            progress?.Report($"Aplicando: {item.Name}…");
            var r = service.Send(new ServiceRequest(MachineChanges.ApplyCommand, item.Tweak, item.Target, tx, profile.Name));
            if (r is not { Ok: true }) return Partial(done, $"{item.Name}: {r?.Error ?? "el servicio no respondió"}");
            done.Add(r.Change!);
        }

        foreach (var item in items.Where(i => i.Scope == TweakScope.User))
        {
            progress?.Report($"Aplicando: {item.Name}…");
            try
            {
                var tweak = _tweaks(item.Tweak, null);
                var before = tweak.ReadRaw();
                var after = tweak.ToRaw(item.Target);
                tweak.WriteRaw(after);
                var record = new ChangeRecord
                {
                    TransactionId = tx,
                    Profile = profile.Name,
                    Scope = TweakScope.User,
                    Action = item.Tweak.ToString(),
                    Target = (tweak as GpuPreferenceTweak)?.ExePath,
                    Before = before,
                    After = after,
                    Description = $"{tweak.Name}: {tweak.Display(before)} → {tweak.DisplayTarget(item.Target)}",
                    RequiresReboot = tweak.RequiresReboot,
                };
                userJournal.Add(record);
                done.Add(record);
            }
            catch (Exception e) when (e is ArgumentException or UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                return Partial(done, $"{item.Name}: {e.Message}");
            }
        }

        var reboot = done.Any(c => c.RequiresReboot);
        return new ApplyOutcome(true, $"Perfil \"{profile.Name}\" aplicado: {done.Count - 1} cambio(s)." + (reboot ? " Reinicia para que todos surtan efecto." : ""), done, reboot);

        static ApplyOutcome Fail(string message) => new(false, message, [], false);
        static ApplyOutcome Partial(List<ChangeRecord> done, string error) =>
            new(false, $"Se detuvo en un cambio ({error}). Los {done.Count - 1} cambio(s) anteriores están registrados y puedes deshacerlos desde el historial.", done, done.Any(c => c.RequiresReboot));
    }

    /// <summary>Historial combinado (app + servicio) agrupado por operación, más reciente primero.</summary>
    public List<ChangeTransaction> History() =>
        userJournal.Load().Concat(service.MachineJournal())
            .GroupBy(c => c.TransactionId)
            .Select(g => new ChangeTransaction(g.Key, g.First().Profile, g.Min(c => c.Time), [.. g.OrderBy(c => c.Time)]))
            .OrderByDescending(t => t.Time)
            .ToList();

    public ApplyOutcome Undo(ChangeTransaction transaction, IProgress<string>? progress = null, bool createRestorePoint = true)
    {
        var tx = Guid.NewGuid().ToString("N");
        var name = UndoPrefix + transaction.Profile;
        if (createRestorePoint) progress?.Report("Creando punto de restauración antes de deshacer…");
        var rp = service.Send(new ServiceRequest(MachineChanges.RestorePointCommand, Transaction: tx, Profile: name,
            Description: $"PCTune: {name}", WithRestorePoint: createRestorePoint));
        if (rp is null) return new(false, "El servicio de PCTune no está en marcha: no se puede deshacer.", [], false);
        if (!rp.Ok) return new(false, (rp.Error ?? "No se pudo crear el punto de restauración.") + " No se ha deshecho nada.", [], false, rp.RestorePointFailed);

        var reverted = new List<ChangeRecord> { rp.Change! };
        var pending = transaction.Changes
            .Where(c => c.RevertedAt is null && !MachineChanges.IsMarker(c.Action))
            .OrderByDescending(c => c.Time)
            .ToList();

        foreach (var c in pending)
        {
            progress?.Report($"Deshaciendo: {c.Description}…");
            if (c.Scope == TweakScope.Machine)
            {
                var r = service.Send(new ServiceRequest(MachineChanges.RevertCommand, Transaction: tx, Profile: name, ChangeId: c.Id));
                if (r is not { Ok: true }) return new(false, $"No se pudo deshacer \"{c.Description}\": {r?.Error ?? "el servicio no respondió"}.", reverted, false);
            }
            else
            {
                if (!Enum.TryParse<TweakId>(c.Action, out var id)) continue;
                var tweak = _tweaks(id, c.Target);
                if (!tweak.IsValidRaw(c.Before)) return new(false, $"Valor anterior no válido en \"{c.Description}\".", reverted, false);
                tweak.WriteRaw(c.Before);
                userJournal.MarkReverted(c.Id);
            }
            reverted.Add(c);
        }
        var reboot = pending.Any(c => c.RequiresReboot);
        return new(true, $"Deshechos {pending.Count} cambio(s) de \"{transaction.Profile}\"." + (reboot ? " Reinicia para completar." : ""), reverted, reboot);
    }
}
