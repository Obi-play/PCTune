using PCTune.Core.Privileged;

namespace PCTune.Core.Profiles;

/// <summary>Petición de cambio al servicio (una línea JSON).</summary>
public sealed record ServiceRequest(
    string Command,
    TweakId? Tweak = null,
    string? Target = null,
    string? Transaction = null,
    string? Profile = null,
    string? ChangeId = null,
    string? Description = null,
    bool WithRestorePoint = true);

public sealed record ServiceResponse(bool Ok, string? Error = null, ChangeRecord? Change = null, bool RestorePointFailed = false);

/// <summary>
/// Ejecutor de cambios del sistema dentro de PCTune.Service. Solo acepta la lista cerrada:
/// <see cref="PrivilegedAction"/> + ajustes de ámbito Machine + objetivos permitidos de cada ajuste.
/// Para deshacer usa SOLO los valores de su propio registro, nunca valores enviados por el cliente.
/// </summary>
public sealed class MachineChanges(ChangeJournal journal, Func<string, (bool Ok, string Message)>? createRestorePoint = null,
    Func<TweakId, ITweak>? tweakFactory = null, Drivers.IDriverStoreOps? driverOps = null, string? driverBackupRoot = null)
{
    private readonly Func<string, (bool, string)> _restorePoint = createRestorePoint ?? RestorePoint.Create;
    private readonly Func<TweakId, ITweak> _tweaks = tweakFactory ?? (id => Tweaks.Create(id));
    private readonly object _lock = new();
    private readonly Drivers.IDriverStoreOps _drivers = driverOps ?? new Drivers.PnpUtilDriverOps();
    private readonly string _backupRoot = driverBackupRoot ?? Drivers.PnpUtilDriverOps.BackupRoot;

    /// <summary>Inicia una operación: con punto de restauración o, si el usuario lo elige, sin él.</summary>
    public const string RestorePointCommand = "restorepoint";
    /// <summary>Marca de inicio de una operación sin punto de restauración (decisión explícita del usuario).</summary>
    public const string NoRestorePointMarker = "BeginWithoutRestorePoint";

    public static bool IsMarker(string action) =>
        action is nameof(PrivilegedAction.CreateRestorePoint) or NoRestorePointMarker;
    public const string ApplyCommand = "apply";
    public const string RevertCommand = "revert";
    public const string RemoveDriverCommand = "driver-remove";

    public ServiceResponse Handle(ServiceRequest r)
    {
        lock (_lock) // un cambio cada vez
        {
            try
            {
                return r.Command switch
                {
                    RestorePointCommand => CreateRestorePoint(r),
                    ApplyCommand => Apply(r),
                    RevertCommand => Revert(r),
                    RemoveDriverCommand => RemoveDriver(r),
                    _ => new ServiceResponse(false, "Comando no permitido."),
                };
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                return new ServiceResponse(false, e.Message);
            }
        }
    }

    private ServiceResponse CreateRestorePoint(ServiceRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Transaction)) return new ServiceResponse(false, "Falta el identificador de la operación.");
        string action, message;
        if (r.WithRestorePoint)
        {
            var (ok, msg) = _restorePoint(r.Description ?? "PCTune");
            if (!ok) return new ServiceResponse(false, msg, RestorePointFailed: true);
            (action, message) = (nameof(PrivilegedAction.CreateRestorePoint), msg);
        }
        else
        {
            (action, message) = (NoRestorePointMarker, "Sin punto de restauración (elegido por el usuario)");
        }
        var record = new ChangeRecord
        {
            TransactionId = r.Transaction,
            Profile = Clean(r.Profile),
            Scope = TweakScope.Machine,
            Action = action,
            After = RestorePoint.Sanitize(r.Description ?? "PCTune"),
            Description = message,
        };
        journal.Add(record);
        return new ServiceResponse(true, Change: record);
    }

    private ServiceResponse Apply(ServiceRequest r)
    {
        if (r.Tweak is not { } id) return new ServiceResponse(false, "Falta el ajuste.");
        var tweak = _tweaks(id);
        if (tweak.Scope != TweakScope.Machine) return new ServiceResponse(false, "Ese ajuste no lo aplica el servicio.");
        if (r.Target is null || !tweak.AllowedTargets.Contains(r.Target)) return new ServiceResponse(false, "Valor no permitido.");
        if (tweak.Unavailable(r.Target) is { } why) return new ServiceResponse(false, why);
        if (string.IsNullOrWhiteSpace(r.Transaction) || !HasStarted(r.Transaction))
            return new ServiceResponse(false, "La operación no se ha iniciado (falta el paso del punto de restauración): no se cambia nada.");

        var before = tweak.ReadRaw();
        var after = tweak.ToRaw(r.Target);
        tweak.WriteRaw(after);
        var record = new ChangeRecord
        {
            TransactionId = r.Transaction,
            Profile = Clean(r.Profile),
            Scope = TweakScope.Machine,
            Action = id.ToString(),
            Before = before,
            After = after,
            Description = $"{tweak.Name}: {tweak.Display(before)} → {tweak.DisplayTarget(r.Target)}",
            RequiresReboot = tweak.RequiresReboot,
        };
        journal.Add(record);
        return new ServiceResponse(true, Change: record);
    }

    /// <summary>Quita un paquete de driver (Target = oemN.inf) tras comprobar que ningún dispositivo conectado lo usa y hacer copia.</summary>
    private ServiceResponse RemoveDriver(ServiceRequest r)
    {
        if (r.Target is null || !Drivers.DriverStore.IsValidPublishedName(r.Target)) return new ServiceResponse(false, "Paquete no válido.");
        if (string.IsNullOrWhiteSpace(r.Transaction) || !HasStarted(r.Transaction))
            return new ServiceResponse(false, "La operación no se ha iniciado (falta el paso del punto de restauración): no se cambia nada.");
        if (_drivers.CheckRemovable(r.Target) is { } why) return new ServiceResponse(false, why);

        var id = Guid.NewGuid().ToString("N");
        var backup = Path.Combine(_backupRoot, id);
        var original = _drivers.Remove(r.Target, backup);
        var record = new ChangeRecord
        {
            Id = id,
            TransactionId = r.Transaction,
            Profile = Clean(r.Profile),
            Scope = TweakScope.Machine,
            Action = nameof(PrivilegedAction.RemoveDriverPackage),
            Target = r.Target.ToLowerInvariant(),
            Before = backup,
            After = null,
            Description = $"Driver quitado: {original} ({r.Target.ToLowerInvariant()}). Copia guardada para restaurarlo.",
        };
        journal.Add(record);
        return new ServiceResponse(true, Change: record);
    }

    private ServiceResponse Revert(ServiceRequest r)
    {
        var record = journal.Load().FirstOrDefault(c => c.Id == r.ChangeId);
        if (record is null) return new ServiceResponse(false, "Cambio no encontrado en el registro del servicio.");
        if (record.RevertedAt is not null) return new ServiceResponse(true, Change: record);
        if (string.IsNullOrWhiteSpace(r.Transaction) || !HasStarted(r.Transaction))
            return new ServiceResponse(false, "La operación de deshacer no se ha iniciado: no se cambia nada.");

        if (record.Action == nameof(PrivilegedAction.RemoveDriverPackage))
        {
            // Solo copias dentro de la carpeta protegida del servicio.
            var full = Path.GetFullPath(record.Before ?? "");
            if (!full.StartsWith(Path.GetFullPath(_backupRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(full))
                return new ServiceResponse(false, "La copia del driver no está disponible.");
            _drivers.Restore(full);
        }
        else if (!IsMarker(record.Action))
        {
            if (!Enum.TryParse<TweakId>(record.Action, out var id)) return new ServiceResponse(false, "Acción desconocida.");
            var tweak = _tweaks(id);
            if (tweak.Scope != TweakScope.Machine || !tweak.IsValidRaw(record.Before)) return new ServiceResponse(false, "Valor anterior no válido.");
            tweak.WriteRaw(record.Before);
        }
        journal.MarkReverted(record.Id);
        record.RevertedAt = DateTimeOffset.Now;
        return new ServiceResponse(true, Change: record);
    }

    private bool HasStarted(string transaction) =>
        journal.Load().Any(c => c.TransactionId == transaction && IsMarker(c.Action));

    private static string Clean(string? s) => RestorePoint.Sanitize(s ?? "");
}
