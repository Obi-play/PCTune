using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using PCTune.Core.Models;
using PCTune.Core.Profiles;

namespace PCTune.App.ViewModels;

public sealed class PlanItemRow(PlanItem item) : INotifyPropertyChanged
{
    private bool _isSelected = !item.AlreadyApplied && !item.Optional && item.Unavailable is null;

    public PlanItem Item => item;
    public string Name => item.Name;
    public string Change => item.AlreadyApplied ? $"{item.CurrentText} (ya aplicado)" : $"{item.CurrentText} → {item.TargetText}";
    public string? Note => item.Unavailable ?? item.Warning ?? (item.RequiresReboot ? "Requiere reiniciar." : null);
    public bool CanSelect => !item.AlreadyApplied && item.Unavailable is null;
    public string Scope => item.Scope == TweakScope.Machine ? "Sistema (servicio)" : "Tu usuario";

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value && CanSelect; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record GuidedRow(string Title, string Detail, string? Warning, ICommand? OpenCommand);

public sealed record CheckRow(string Icon, string Title, string Detail);

public sealed record HistoryRow(string Title, string When, string Details, string State, ICommand? UndoCommand);

/// <summary>Perfiles: vista previa de cambios, aplicar con confirmación y deshacer desde el historial.</summary>
public sealed class ProfilesViewModel : INotifyPropertyChanged
{
    private readonly Func<HardwareReport?> _hardware;
    private readonly ProfileCatalog _catalog = ProfileCatalog.LoadDefault();
    private readonly ProfileApplier _applier = new(new PipeServiceGateway(), new ChangeJournal(ChangeJournal.UserPath));
    private ProfileDefinition? _selected;
    private string _status = "";
    private bool _isBusy;

    public ProfilesViewModel(Func<HardwareReport?> hardware)
    {
        _hardware = hardware;
        ApplyCommand = new RelayCommand(ApplyAsync, () => !IsBusy && WindowsItems.Any(i => i.IsSelected));
        UndoLastCommand = new RelayCommand(UndoLastAsync, () => !IsBusy && LastUndoable is not null);
        BiosPdfCommand = new RelayCommand(BiosPdfAsync, () => !IsBusy && _selected is not null);
        RebootToFirmwareCommand = new RelayCommand(RebootToFirmwareAsync, () => !IsBusy);
        Profiles = _catalog.Profiles;
        RefreshHistory();
        Selected = Profiles.FirstOrDefault();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<ProfileDefinition> Profiles { get; }
    public ICommand ApplyCommand { get; }
    public ICommand UndoLastCommand { get; }
    public ICommand BiosPdfCommand { get; }
    public ICommand RebootToFirmwareCommand { get; }
    public ObservableCollection<PlanItemRow> WindowsItems { get; } = [];
    public ObservableCollection<BiosItem> Bios { get; } = [];
    public ObservableCollection<CheckRow> Checks { get; } = [];
    public ObservableCollection<GuidedRow> Guided { get; } = [];
    public ObservableCollection<HistoryRow> History { get; } = [];

    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string Description => _selected?.Description ?? "Elige un perfil para ver qué cambiaría.";

    public ProfileDefinition? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Description)));
            _ = BuildPlanAsync();
        }
    }

    /// <summary>Recalcula la vista previa (p. ej. cuando termina el escaneo de hardware).</summary>
    public Task RefreshAsync() => BuildPlanAsync();

    private async Task BuildPlanAsync()
    {
        if (_selected is not { } profile) return;
        Status = "Leyendo el estado actual…";
        var plan = await Task.Run(() => ProfilePlanner.Build(profile, _catalog, _hardware()));
        if (!ReferenceEquals(profile, _selected)) return;

        Reset(WindowsItems, plan.Windows.Select(w => new PlanItemRow(w)));
        foreach (var row in WindowsItems) row.PropertyChanged += (_, _) => CommandManager.InvalidateRequerySuggested();
        Reset(Bios, plan.Bios);
        Reset(Checks, plan.Checks.Select(c => new CheckRow(Icon(c.Severity), c.Title, c.Detail)));
        Reset(Guided, plan.Guided.Select(g => new GuidedRow(g.Title, g.Detail, g.Warning,
            g.Link is { } link ? new RelayCommand(() => { Open(link); return Task.CompletedTask; }) : null)));
        Status = plan.Windows.All(w => w.AlreadyApplied)
            ? "Este equipo ya cumple los cambios de Windows del perfil."
            : "Revisa los cambios marcados y pulsa «Aplicar». Antes se creará un punto de restauración.";
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ApplyAsync()
    {
        if (_selected is not { } profile) return;
        var items = WindowsItems.Where(i => i.IsSelected).Select(i => i.Item).ToList();
        var text = "Se va a aplicar el perfil \"" + profile.Name + "\":\n\n" +
                   string.Join("\n", items.Select(i => $"• {i.Name}: {i.CurrentText} → {i.TargetText}" + (i.RequiresReboot ? " (requiere reinicio)" : ""))) +
                   (CreateRestorePoint
                       ? "\n\nAntes se creará un punto de restauración del sistema."
                       : "\n\nNO se creará punto de restauración (lo has desmarcado).") +
                   "\nCada cambio quedará registrado para deshacerlo con un clic. PCTune no toca la BIOS. ¿Continuar?";
        if (MessageBox.Show(text, "Confirmar cambios", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            Status = "Cancelado: no se ha cambiado nada.";
            return;
        }

        IsBusy = true;
        try
        {
            var progress = new Progress<string>(s => Status = s);
            var withRestorePoint = CreateRestorePoint;
            var result = await Task.Run(() => _applier.Apply(profile, items, progress, withRestorePoint));
            if (result.RestorePointFailed && AskContinueWithoutRestorePoint(result.Message))
                result = await Task.Run(() => _applier.Apply(profile, items, progress, createRestorePoint: false));
            Status = result.Message;
            ShowResult(result, "Perfil aplicado");
        }
        finally
        {
            IsBusy = false;
            RefreshHistory();
            await BuildPlanAsync();
        }
    }

    private async Task UndoAsync(ChangeTransaction tx)
    {
        var text = $"Se van a deshacer los cambios de \"{tx.Profile}\" ({tx.Time.LocalDateTime:g}):\n\n" +
                   string.Join("\n", tx.Changes.Where(c => !MachineChanges.IsMarker(c.Action) && c.RevertedAt is null).Select(c => "• " + c.Description)) +
                   (CreateRestorePoint ? "\n\nAntes se creará un punto de restauración." : "\n\nNO se creará punto de restauración.") + " ¿Continuar?";
        if (MessageBox.Show(text, "Deshacer cambios", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            var progress = new Progress<string>(s => Status = s);
            var withRestorePoint = CreateRestorePoint;
            var result = await Task.Run(() => _applier.Undo(tx, progress, withRestorePoint));
            if (result.RestorePointFailed && AskContinueWithoutRestorePoint(result.Message))
                result = await Task.Run(() => _applier.Undo(tx, progress, createRestorePoint: false));
            Status = result.Message;
            ShowResult(result, "Cambios deshechos");
        }
        finally
        {
            IsBusy = false;
            RefreshHistory();
            await BuildPlanAsync();
        }
    }

    /// <summary>
    /// El punto de restauración falló (p. ej. protección del sistema desactivada). El usuario decide:
    /// Sí = seguir sin él (los cambios se registran igual y se pueden deshacer), No = abrir Protección del sistema
    /// para activarla él mismo (PCTune no cambia esa configuración), Cancelar = no hacer nada.
    /// </summary>
    private static bool AskContinueWithoutRestorePoint(string message)
    {
        var ask = message +
                  "\n\n¿Continuar SIN punto de restauración? Los cambios quedan registrados igualmente y puedes deshacerlos desde PCTune." +
                  "\n\n• Sí: continuar sin punto de restauración." +
                  "\n• No: abrir Protección del sistema para activarla (unidad C: > Configurar > Activar). Los puntos se guardan en esa misma unidad." +
                  "\n• Cancelar: no hacer nada.";
        switch (MessageBox.Show(ask, "No se pudo crear el punto de restauración", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel))
        {
            case MessageBoxResult.Yes:
                return true;
            case MessageBoxResult.No:
                Open("SystemPropertiesProtection");
                return false;
            default:
                return false;
        }
    }

    private static void ShowResult(ApplyOutcome result, string okTitle)
    {
        if (result.RestorePointFailed) return; // ya se preguntó al usuario
        MessageBox.Show(result.Message, result.Success ? okTitle : "No se completó",
            MessageBoxButton.OK, result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    /// <summary>Genera la guía de BIOS del perfil. Siempre pregunta dónde guardarla.</summary>
    private async Task BiosPdfAsync()
    {
        if (_selected is not { } profile) return;
        if (_hardware() is not { } hw)
        {
            MessageBox.Show("Espera a que termine el escaneo de hardware.", "PCTune", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Guardar la guía de BIOS",
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = $"guia-bios-{profile.Id}.pdf",
        };
        if (dlg.ShowDialog() != true) return;

        IsBusy = true;
        try
        {
            Status = "Generando la guía de BIOS…";
            var path = dlg.FileName;
            await Task.Run(() =>
            {
                var guide = PCTune.Core.Bios.BiosGuideBuilder.Build(profile, _catalog, hw,
                    PCTune.Core.Bios.BoardDatabase.Load(), PCTune.Core.Topology.NvidiaSmi.Bar1TotalMiB());
                PCTune.Pdf.BiosGuidePdf.Generate(guide, path);
            });
            Status = "Guía guardada en " + path;
            if (MessageBox.Show($"Guía guardada en:\n{path}\n\n¿Abrirla ahora?", "Guía de BIOS", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                Open(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status = "No se pudo generar la guía: " + e.Message;
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Reinicia directamente a la BIOS (shutdown /r /fw /t 0). Pide confirmación y Windows pide permiso (UAC):
    /// la app no se eleva ni lo pide al servicio.
    /// </summary>
    private Task RebootToFirmwareAsync()
    {
        if (_hardware()?.Firmware?.BootMode == BootMode.Legacy)
        {
            MessageBox.Show("Tu equipo arranca en modo Legacy: el reinicio directo a la BIOS solo funciona con arranque UEFI. Reinicia y pulsa la tecla de la BIOS (ver la guía).",
                "Reiniciar a la BIOS", MessageBoxButton.OK, MessageBoxImage.Information);
            return Task.CompletedTask;
        }
        var ok = MessageBox.Show("El equipo se reiniciará AHORA y entrará en la BIOS.\n\nGuarda tu trabajo y cierra las aplicaciones antes de continuar. " +
                                 "Windows te pedirá permiso de administrador.\n\n¿Reiniciar a la BIOS?",
            "Reiniciar a la BIOS", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (ok != MessageBoxResult.Yes) return Task.CompletedTask;
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /fw /t 0")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            Status = "Reinicio cancelado.";
        }
        return Task.CompletedTask;
    }

    private Task UndoLastAsync() =>
        _applier.History().FirstOrDefault(t => t.CanUndo) is { } last ? UndoAsync(last) : Task.CompletedTask;

    /// <summary>Recarga el historial (p. ej. tras cambios hechos desde la pestaña de drivers y periféricos).</summary>
    public void ReloadHistory() => RefreshHistory();

    private void RefreshHistory()
    {
        var history = _applier.History();
        var rows = history.Select(tx =>
        {
            var changes = tx.Changes.Where(c => !MachineChanges.IsMarker(c.Action)).ToList();
            var details = changes.Count == 0 ? "Sin cambios" : string.Join("\n", changes.Select(c => (c.RevertedAt is null ? "• " : "↺ ") + c.Description));
            var state = (tx.IsUndo ? "Deshacer" : tx.FullyReverted ? "Deshecho" : "Aplicado") +
                        (tx.HadRestorePoint ? " · con punto de restauración" : " · sin punto de restauración");
            return new HistoryRow(tx.Profile, tx.Time.LocalDateTime.ToString("g", CultureInfo.CurrentCulture), details, state,
                tx.CanUndo ? new RelayCommand(() => UndoAsync(tx), () => !IsBusy) : null);
        });
        Reset(History, rows);
        LastUndoable = history.FirstOrDefault(t => t.CanUndo) is { } last ? $"{last.Profile} ({last.Time.LocalDateTime:g})" : null;
    }

    private string? _lastUndoable;

    /// <summary>Texto de la última operación que se puede deshacer, o null.</summary>
    public string? LastUndoable
    {
        get => _lastUndoable;
        private set { if (Set(ref _lastUndoable, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    private bool _createRestorePoint = true;

    /// <summary>Crear punto de restauración antes de aplicar o deshacer (recomendado; el usuario puede desmarcarlo).</summary>
    public bool CreateRestorePoint { get => _createRestorePoint; set => Set(ref _createRestorePoint, value); }

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show($"No se pudo abrir {target}: {e.Message}", "PCTune", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string Icon(FindingSeverity s) => s switch
    {
        FindingSeverity.Critical => "\uEA39",
        FindingSeverity.Warning => "\uE7BA",
        _ => "\uE946",
    };

    private static void Reset<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
