using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using PCTune.Core.Models;
using PCTune.Core.Peripherals;
using PCTune.Core.Profiles;

namespace PCTune.App.ViewModels;

/// <summary>
/// Una optimización de la lista cerrada. «Activada» = la optimización está aplicada en Windows (p. ej. «Puntero sin
/// aceleración» activada = la aceleración está desactivada). OffTarget null = solo se revierte con «Deshacer».
/// </summary>
public sealed record OptimizationDef(TweakId Tweak, string? Param, string Title, string Description, string Benefit, string OnTarget, string? OffTarget);

/// <summary>
/// Tarjeta de una optimización. Separa lo que hay en Windows (<see cref="Detected"/>, leído del sistema) de lo que pide
/// el usuario con el interruptor (<see cref="Requested"/>). Nunca se marca como aplicada sin haberlo leído de Windows.
/// </summary>
public sealed class OptimizationItem(OptimizationDef def) : INotifyPropertyChanged
{
    private bool? _detected;
    private bool _requested;
    private string _detectedText = "Leyendo…";
    private string? _unavailable, _error, _appliedNote;
    private bool _rebootPending;
    private string? _detectedRaw;

    public OptimizationDef Def => def;
    public string Title => def.Title;
    public string Description => def.Description;
    public string Benefit => def.Benefit;
    public bool RequiresReboot { get; private set; }
    public string ScopeText { get; private set; } = "";
    internal ITweak? Tweak { get; private set; }
    internal string? DetectedRaw => _detectedRaw;

    /// <summary>Estado real en Windows: true = aplicada, false = no, null = no se pudo leer.</summary>
    public bool? Detected => _detected;
    public string DetectedText => _detectedText;

    /// <summary>Lo que pide el interruptor. Empieza igual que el estado detectado.</summary>
    public bool Requested
    {
        get => _requested;
        set
        {
            if (value == _requested) return;
            // Desactivar solo si existe un valor «desactivado» permitido; si no, se revierte con Deshacer.
            if (!value && Detected == true && def.OffTarget is null) { Notify(); return; }
            _requested = value;
            _error = null;
            _appliedNote = null;
            Notify();
        }
    }

    public bool IsPending => _unavailable is null && Detected is not null && Requested != Detected;
    public bool CanToggle => _unavailable is null && Detected is not null && (def.OffTarget is not null || Detected != true || Requested != Detected);
    public string? AppliedNote => _appliedNote;

    /// <summary>reading | on | off | pending | reboot | error | unavailable.</summary>
    public string State =>
        _unavailable is not null ? "unavailable"
        : _error is not null ? "error"
        : Detected is null ? "reading"
        : IsPending ? "pending"
        : _rebootPending ? "reboot"
        : Detected == true ? "on" : "off";

    public string Badge => State switch
    {
        "unavailable" => "NO DISPONIBLE",
        "error" => "ERROR",
        "reading" => "LEYENDO",
        "pending" => Requested ? "SE ACTIVARÁ" : "SE DESACTIVARÁ",
        "reboot" => "PENDIENTE DE REINICIO",
        "on" => "ACTIVADO",
        _ => "DESACTIVADO",
    };

    public string Tone => State switch
    {
        "error" => "bad",
        "pending" => "accent",
        "reboot" => "warn",
        "on" => "good",
        _ => "neutral",
    };

    public string StateIcon => State switch
    {
        "unavailable" => "\uE733",
        "error" => "\uEA39",
        "reading" => "\uE895",
        "pending" => "\uE9E9",
        "reboot" => "\uE777",
        "on" => "\uE73E",
        _ => "\uE711",
    };

    public string Message => State switch
    {
        "unavailable" => _unavailable!,
        "error" => _error!,
        "reading" => "Consultando el estado real en Windows…",
        "pending" => "Cambio solicitado: se aplicará al pulsar «Aplicar cambios marcados».",
        "reboot" => "Reinicia Windows para completar el cambio.",
        "on" => _appliedNote ?? "Configuración aplicada correctamente.",
        _ => "Esta configuración no está aplicada.",
    };

    public string? UndoHint => def.OffTarget is null && Detected == true && !IsPending
        ? "Para volver al valor anterior, usa «Deshacer» en el historial." : null;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Lee el estado real (en segundo plano).</summary>
    internal void Read()
    {
        try
        {
            var t = Tweaks.Create(def.Tweak, def.Param);
            Tweak = t;
            RequiresReboot = t.RequiresReboot;
            ScopeText = t.Scope == TweakScope.Machine ? "Sistema (servicio)" : "Tu usuario";
            _unavailable = t.Unavailable(def.OnTarget);
            _detectedRaw = t.ReadRaw();
            _detected = _unavailable is null ? t.Matches(_detectedRaw, def.OnTarget) : null;
            _detectedText = "Detectado: " + t.Display(_detectedRaw);
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            _detected = null;
            _detectedText = "No se pudo leer el estado";
            _error ??= "No se pudo leer el estado actual: " + e.Message;
        }
    }

    /// <summary>Tras leer: el interruptor vuelve a mostrar el estado real.</summary>
    internal void Sync(bool rebootPending)
    {
        _rebootPending = rebootPending;
        _requested = Detected == true;
        Notify();
    }

    internal void SetResult(string? error, string? appliedNote)
    {
        _error = error;
        _appliedNote = appliedNote;
        Notify();
    }

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

/// <summary>Optimizaciones de Windows una a una, con su estado real y aplicación con confirmación y registro para deshacer.</summary>
public sealed class OptimizationsViewModel : INotifyPropertyChanged
{
    private static readonly ProfileDefinition Manual = new() { Id = "optimizaciones", Name = "Optimizaciones" };

    private readonly ProfilesViewModel _profiles;
    private readonly ProfileApplier _applier = new(new PipeServiceGateway(), new ChangeJournal(ChangeJournal.UserPath));
    private string _status = "Leyendo el estado de Windows…";
    private bool _isBusy, _selfChange;

    public OptimizationsViewModel(ProfilesViewModel profiles)
    {
        _profiles = profiles;
        ApplyCommand = new RelayCommand(ApplyAsync, () => !IsBusy && Items.Any(i => i.IsPending));
        RefreshCommand = new RelayCommand(RefreshAsync, () => !IsBusy);
        profiles.HistoryChanged += () => { if (!IsBusy && !_selfChange) _ = RefreshAsync(); };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<OptimizationItem> Items { get; } = [];
    public ICommand ApplyCommand { get; }
    public ICommand RefreshCommand { get; }
    public ProfilesViewModel Profiles => _profiles;

    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }
    public int PendingCount => Items.Count(i => i.IsPending);
    public string Summary => Items.Count == 0 ? "" :
        $"{Items.Count(i => i.State is "on" or "reboot")} de {Items.Count(i => i.State != "unavailable")} activadas · {PendingCount} cambio(s) pendiente(s)";

    private static List<OptimizationDef> Definitions()
    {
        var list = new List<OptimizationDef>
        {
            new(TweakId.PowerPlan, null, "Plan de energía de alto rendimiento",
                "Mantiene la CPU lista para subir de frecuencia sin esperas.",
                "Respuesta más rápida en juegos y tareas pesadas, a cambio de algo más de consumo.", "high", "balanced"),
            new(TweakId.GameMode, null, "Modo de juego",
                "Windows da prioridad al juego en primer plano y aplaza tareas como Windows Update.",
                "Menos interrupciones mientras juegas.", "on", "off"),
            new(TweakId.Hags, null, "Programación de GPU acelerada (HAGS)",
                "La tarjeta gráfica gestiona su propia memoria de vídeo.",
                "Puede reducir la latencia y la carga de la CPU en GPU y drivers recientes. Requiere reiniciar.", "on", "off"),
            new(TweakId.MouseAcceleration, null, "Puntero sin aceleración",
                "Desactiva «Mejorar la precisión del puntero».",
                "El puntero se mueve siempre lo mismo para el mismo gesto: más precisión en juegos.", "off", "on"),
            new(TweakId.UsbSelectiveSuspend, null, "USB siempre activo (con corriente)",
                "Windows no apaga puertos USB inactivos.",
                "Evita desconexiones de ratones, auriculares o DAC. En portátiles gasta algo más de batería.", "off", "on"),
            new(TweakId.FastStartup, null, "Inicio rápido de Windows",
                "Al apagar, Windows guarda parte del sistema para arrancar antes.",
                "Arranque más rápido. Desactívalo si tienes arranque dual o problemas al encender.", "on", "off"),
            new(TweakId.SleepTimeoutAc, null, "No suspender con corriente",
                "El equipo no entra en suspensión solo mientras está enchufado.",
                "Útil para renders, descargas o servidores. Gasta más energía en reposo.", "never", null),
            new(TweakId.HibernateTimeoutAc, null, "No hibernar con corriente",
                "El equipo no hiberna solo mientras está enchufado.",
                "Útil para equipos que deben estar siempre disponibles.", "never", null),
            new(TweakId.ObsGpuPreference, null, "OBS en la GPU de alto rendimiento",
                "Configuración > Gráficos: OBS Studio usa la tarjeta gráfica dedicada.",
                "Evita que OBS capture con la GPU integrada en equipos con dos GPU.", "high", null),
        };
        try
        {
            foreach (var d in Displays.List())
                list.Add(new(TweakId.RefreshRate, d.DeviceName, $"Frecuencia máxima: {d.Name}",
                    $"Pantalla {d.DeviceName.TrimStart('\\', '.')} a {d.Width}×{d.Height}: admite hasta {d.MaxHz} Hz.",
                    "Movimiento más fluido si la pantalla y el cable lo admiten (DisplayPort o HDMI 2.0+).", "max", null));
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }
        return list;
    }

    /// <summary>Lee el estado real de cada optimización (al abrir la sección y tras cada cambio).</summary>
    public async Task RefreshAsync()
    {
        Status = "Leyendo el estado de Windows…";
        if (Items.Count == 0)
            foreach (var d in Definitions()) Items.Add(new OptimizationItem(d));
        var items = Items.ToList();
        var history = await Task.Run(() =>
        {
            foreach (var i in items) i.Read();
            return _applier.History();
        });
        var boot = DateTimeOffset.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        foreach (var i in items)
        {
            var action = i.Def.Tweak.ToString();
            var pending = i.RequiresReboot && history.SelectMany(t => t.Changes)
                .Any(c => c.Action == action && c.RequiresReboot && c.Time > boot);
            i.Sync(pending);
            i.PropertyChanged -= OnItemChanged;
            i.PropertyChanged += OnItemChanged;
        }
        Status = $"Estado leído a las {DateTime.Now:HH:mm:ss}.";
        Raise();
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e) => Raise();

    private void Raise()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PendingCount)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ApplyAsync()
    {
        var pending = Items.Where(i => i.IsPending && i.Tweak is not null).ToList();
        if (pending.Count == 0) return;
        var plan = pending.Select(i =>
        {
            var target = i.Requested ? i.Def.OnTarget : i.Def.OffTarget!;
            var t = i.Tweak!;
            return new PlanItem(t.Id, t.Name, t.Scope, target, i.DetectedRaw, t.Display(i.DetectedRaw), t.DisplayTarget(target),
                false, false, null, t.RequiresReboot, null, i.Def.Param);
        }).ToList();

        var rp = _profiles.CreateRestorePoint;
        var text = "Se van a aplicar estos cambios en Windows:\n\n" +
                   string.Join("\n", plan.Select(p => $"• {p.Name}: {p.CurrentText} → {p.TargetText}" + (p.RequiresReboot ? " (requiere reinicio)" : ""))) +
                   (rp ? "\n\nAntes se creará un punto de restauración del sistema." : "\n\nNO se creará punto de restauración (lo has desmarcado).") +
                   "\nCada cambio queda registrado para deshacerlo con un clic. ¿Continuar?";
        if (MessageBox.Show(text, "Aplicar optimizaciones", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            Status = "Cancelado: no se ha cambiado nada.";
            return;
        }

        IsBusy = true;
        ApplyOutcome result;
        try
        {
            var progress = new Progress<string>(s => Status = s);
            result = await Task.Run(() => _applier.Apply(Manual, plan, progress, rp));
            if (result.RestorePointFailed && ProfilesViewModel.AskContinueWithoutRestorePoint(result.Message))
                result = await Task.Run(() => _applier.Apply(Manual, plan, progress, createRestorePoint: false));
        }
        finally { IsBusy = false; }

        // Volver a leer Windows: solo se da por aplicado lo que el sistema confirma.
        var requested = pending.ToDictionary(i => i, i => i.Requested);
        await RefreshAsync();
        var time = DateTime.Now.ToString("HH:mm");
        foreach (var (item, wanted) in requested)
        {
            if (item.Detected == wanted)
                item.SetResult(null, wanted ? $"Cambio aplicado y comprobado a las {time}." : null);
            else if (!result.RestorePointFailed || result.Changes.Count > 0)
                item.SetResult(result.Success ? "Windows todavía no refleja el cambio. Vuelve a leer el estado o reinicia." : result.Message, null);
        }
        Status = result.Message;
        _selfChange = true;
        _profiles.ReloadHistory();
        _selfChange = false;
        _ = _profiles.RefreshAsync();
        if (!result.RestorePointFailed)
            MessageBox.Show(result.Message, result.Success ? "Optimizaciones aplicadas" : "No se completó", MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
