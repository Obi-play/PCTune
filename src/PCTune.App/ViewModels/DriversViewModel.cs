using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using PCTune.Core.Drivers;
using PCTune.Core.Models;
using PCTune.Core.Peripherals;
using PCTune.Core.Profiles;

namespace PCTune.App.ViewModels;

public sealed record DriverSourceRow(string Category, string Device, string Installed, string Vendor, string? Hint, ICommand OpenCommand);

public sealed record WuRow(string Title, string Class, string Date);

public sealed class PackageRow(DriverPackageStatus s) : INotifyPropertyChanged
{
    private bool _selected;
    public DriverPackageStatus Status => s;
    public string Published => s.Package.PublishedName;
    public string Original => s.Package.OriginalName;
    public string Provider => s.Package.Provider;
    public string Class => s.Package.Class;
    public string Date => s.Package.Date?.ToString("d", CultureInfo.CurrentCulture) ?? "—";
    public string Version => s.Package.Version ?? "—";
    public string Reason => s.Reason switch
    {
        CleanupReason.OldVersion => "Versión antigua",
        CleanupReason.DeviceGone => "Dispositivo desconectado hace tiempo",
        CleanupReason.Unused => "Sin uso (periférico)",
        _ => "Se conserva",
    };
    public string Explanation => s.Explanation + (s.Devices.Count > 0 ? " Dispositivos: " + string.Join(", ", s.Devices) : "");
    public bool CanSelect => s.Reason != CleanupReason.None;
    public bool IsSelected { get => _selected; set { _selected = value && CanSelect; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Actualizar drivers (fuentes oficiales y Windows Update), ajustes de periféricos y limpieza del almacén de drivers.</summary>
public sealed class DriversViewModel : INotifyPropertyChanged
{
    private readonly Func<HardwareReport?> _hardware;
    private readonly Action _historyChanged;
    private readonly ProfileApplier _applier = new(new PipeServiceGateway(), new ChangeJournal(ChangeJournal.UserPath));
    private List<PackageRow> _allPackages = [];
    private string _status = "Esperando al escaneo de hardware…";
    private string _wuStatus = "Pulsa «Buscar» para consultar Windows Update.";
    private bool _isBusy;
    private bool _showAll;
    private bool _createRestorePoint = Services.AppSettings.Current.RestorePointByDefault;
    private AudioOutput? _audio;

    public DriversViewModel(Func<HardwareReport?> hardware, Action historyChanged)
    {
        _hardware = hardware;
        _historyChanged = historyChanged;
        SearchWuCommand = new RelayCommand(SearchWuAsync, () => !IsBusy);
        OptionalUpdatesCommand = new RelayCommand(() => { Open("ms-settings:windowsupdate-optionalupdates"); return Task.CompletedTask; });
        ApplyPeripheralsCommand = new RelayCommand(ApplyPeripheralsAsync, () => !IsBusy && Peripherals.Any(p => p.IsSelected));
        SetAudioCommand = new RelayCommand(SetAudioAsync, () => !IsBusy && AudioSelected is { IsDefault: false });
        SoundPanelCommand = new RelayCommand(() => { Open("mmsys.cpl"); return Task.CompletedTask; });
        ScanStoreCommand = new RelayCommand(ScanStoreAsync, () => !IsBusy);
        SelectOldCommand = new RelayCommand(() => { foreach (var p in Packages) p.IsSelected = p.Status.Reason == CleanupReason.OldVersion; CommandManager.InvalidateRequerySuggested(); return Task.CompletedTask; });
        RemoveCommand = new RelayCommand(RemoveAsync, () => !IsBusy && Packages.Any(p => p.IsSelected));
        UndoCleanupCommand = new RelayCommand(UndoCleanupAsync, () => !IsBusy && LastCleanup() is not null);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand SearchWuCommand { get; }
    public ICommand OptionalUpdatesCommand { get; }
    public ICommand ApplyPeripheralsCommand { get; }
    public ICommand SetAudioCommand { get; }
    public ICommand SoundPanelCommand { get; }
    public ICommand ScanStoreCommand { get; }
    public ICommand SelectOldCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand UndoCleanupCommand { get; }

    public ObservableCollection<DriverSourceRow> Sources { get; } = [];
    public ObservableCollection<WuRow> WindowsUpdate { get; } = [];
    public ObservableCollection<PlanItemRow> Peripherals { get; } = [];
    public ObservableCollection<AudioOutput> AudioOutputs { get; } = [];
    public ObservableCollection<PackageRow> Packages { get; } = [];

    public string Status { get => _status; private set => Set(ref _status, value); }
    public string WuStatus { get => _wuStatus; private set => Set(ref _wuStatus, value); }
    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) CommandManager.InvalidateRequerySuggested(); } }
    public bool CreateRestorePoint { get => _createRestorePoint; set => Set(ref _createRestorePoint, value); }
    public bool ShowAll { get => _showAll; set { if (Set(ref _showAll, value)) FilterPackages(); } }
    public string StoreSummary { get; private set; } = "";

    public AudioOutput? AudioSelected
    {
        get => _audio;
        set { if (Set(ref _audio, value)) { PropertyChanged?.Invoke(this, new(nameof(AudioFormat))); CommandManager.InvalidateRequerySuggested(); } }
    }

    public string AudioFormat => AudioSelected is { } a
        ? $"Formato: {a.SampleRate} Hz · {a.BitsPerSample} bits · {a.Channels} canales" + (a.IsDefault ? " · predeterminada" : "")
        : "";

    /// <summary>Se llama al terminar el escaneo de hardware.</summary>
    public async Task RefreshAsync()
    {
        if (_hardware() is { } hw)
        {
            var sources = await Task.Run(() => DriverUpdates.Sources(hw, DriverLinks.LoadDefault()));
            Reset(Sources, sources.Select(s => new DriverSourceRow(s.Category, s.Device,
                Join(s.InstalledVersion, s.InstalledDate?.ToString("d", CultureInfo.CurrentCulture)), s.Vendor, s.Hint,
                new RelayCommand(() => { Open(s.Url); return Task.CompletedTask; }))));
        }
        await RefreshPeripheralsAsync();
        if (_allPackages.Count == 0) await ScanStoreAsync();
    }

    private async Task RefreshPeripheralsAsync()
    {
        var hw = _hardware();
        var items = await Task.Run(() => PeripheralsPlanner.Build(hw));
        Reset(Peripherals, items.Select(i => new PlanItemRow(i)));
        foreach (var r in Peripherals) r.PropertyChanged += (_, _) => CommandManager.InvalidateRequerySuggested();
        var outputs = await Task.Run(AudioDevices.Outputs);
        Reset(AudioOutputs, outputs);
        AudioSelected = AudioOutputs.FirstOrDefault(o => o.IsDefault) ?? AudioOutputs.FirstOrDefault();
    }

    private async Task SearchWuAsync()
    {
        IsBusy = true;
        WuStatus = "Consultando Windows Update… (puede tardar un minuto)";
        try
        {
            var list = await Task.Run(DriverUpdates.SearchWindowsUpdate);
            Reset(WindowsUpdate, list.Select(u => new WuRow(u.Title, u.Class ?? "—", u.Date?.ToString("d", CultureInfo.CurrentCulture) ?? "—")));
            WuStatus = list.Count == 0
                ? "Windows Update no tiene drivers nuevos para este equipo."
                : $"{list.Count} driver(s) disponibles. Se instalan desde Windows Update > Actualizaciones opcionales (firmados por Microsoft).";
        }
        catch (InvalidOperationException e) { WuStatus = e.Message; }
        finally { IsBusy = false; }
    }

    private async Task ApplyPeripheralsAsync()
    {
        var items = Peripherals.Where(p => p.IsSelected).Select(p => p.Item).ToList();
        await ApplyAsync(items, "Periféricos");
        await RefreshPeripheralsAsync();
    }

    private async Task SetAudioAsync()
    {
        if (AudioSelected is not { } target) return;
        await ApplyAsync([PeripheralsPlanner.AudioItem(target, AudioOutputs.FirstOrDefault(o => o.IsDefault))], "Periféricos");
        await RefreshPeripheralsAsync();
    }

    private async Task ApplyAsync(List<PlanItem> items, string title)
    {
        var text = "Se van a aplicar estos cambios:\n\n" + string.Join("\n", items.Select(i => $"• {i.Name}: {i.CurrentText} → {i.TargetText}")) +
                   (CreateRestorePoint ? "\n\nAntes se creará un punto de restauración." : "\n\nNO se creará punto de restauración.") +
                   "\nCada cambio queda registrado y se puede deshacer desde Perfiles > Historial. ¿Continuar?";
        if (MessageBox.Show(text, "Confirmar cambios", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        IsBusy = true;
        try
        {
            var progress = new Progress<string>(s => Status = s);
            var rp = CreateRestorePoint;
            var result = await Task.Run(() => _applier.Apply(PeripheralsPlanner.Pseudo, items, progress, rp));
            if (result.RestorePointFailed && AskWithoutRestorePoint(result.Message))
                result = await Task.Run(() => _applier.Apply(PeripheralsPlanner.Pseudo, items, progress, false));
            Status = result.Message;
            if (!result.RestorePointFailed)
                MessageBox.Show(result.Message, result.Success ? title : "No se completó", MessageBoxButton.OK, result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
            _historyChanged();
        }
    }

    private async Task ScanStoreAsync()
    {
        IsBusy = true;
        Status = "Analizando el almacén de drivers…";
        try
        {
            var all = await Task.Run(() => DriverStore.Analyze());
            _allPackages = all.Select(s => new PackageRow(s)).ToList();
            foreach (var r in _allPackages) r.PropertyChanged += (_, _) => CommandManager.InvalidateRequerySuggested();
            StoreSummary = $"{all.Count} paquetes de terceros · {all.Count(s => s.Reason == CleanupReason.OldVersion)} versiones antiguas · " +
                           $"{all.Count(s => s.Reason == CleanupReason.DeviceGone)} de dispositivos desconectados hace más de 180 días · " +
                           $"{all.Count(s => s.Reason == CleanupReason.Unused)} de periféricos sin uso. Los que usa un dispositivo conectado nunca se proponen.";
            PropertyChanged?.Invoke(this, new(nameof(StoreSummary)));
            FilterPackages();
            Status = "";
        }
        finally { IsBusy = false; }
    }

    private void FilterPackages() =>
        Reset(Packages, _allPackages.Where(p => ShowAll || p.CanSelect).OrderByDescending(p => p.Status.Reason == CleanupReason.OldVersion).ThenBy(p => p.Class));

    private async Task RemoveAsync()
    {
        var selected = Packages.Where(p => p.IsSelected).ToList();
        var text = $"Se van a quitar {selected.Count} paquete(s) de driver:\n\n" +
                   string.Join("\n", selected.Take(25).Select(p => $"• {p.Original} ({p.Provider}, {p.Date}) — {p.Reason}")) +
                   (selected.Count > 25 ? $"\n… y {selected.Count - 25} más" : "") +
                   "\n\nAntes de quitar cada uno, el servicio guarda una copia para poder restaurarlo con «Deshacer». " +
                   "Windows se negará a quitar cualquiera que esté en uso." +
                   (CreateRestorePoint ? "\nTambién se creará un punto de restauración." : "\nNO se creará punto de restauración.") + "\n\n¿Continuar?";
        if (MessageBox.Show(text, "Quitar drivers", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            var names = selected.Select(p => p.Published).ToList();
            var progress = new Progress<string>(s => Status = s);
            var rp = CreateRestorePoint;
            var result = await Task.Run(() => _applier.RemoveDrivers(names, progress, rp));
            if (result.RestorePointFailed && AskWithoutRestorePoint(result.Message))
                result = await Task.Run(() => _applier.RemoveDrivers(names, progress, false));
            Status = result.Message;
            if (!result.RestorePointFailed)
                MessageBox.Show(result.Message, result.Success ? "Drivers quitados" : "No se completó", MessageBoxButton.OK, result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
            _historyChanged();
        }
        _allPackages = [];
        await ScanStoreAsync();
    }

    private ChangeTransaction? LastCleanup() =>
        _applier.History().FirstOrDefault(t => t.CanUndo && t.Profile == ProfileApplier.DriverCleanupName);

    private async Task UndoCleanupAsync()
    {
        if (LastCleanup() is not { } tx) return;
        var count = tx.Changes.Count(c => c.Action == "RemoveDriverPackage" && c.RevertedAt is null);
        if (MessageBox.Show($"Se van a restaurar {count} paquete(s) de driver desde sus copias. ¿Continuar?", "Deshacer limpieza",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        IsBusy = true;
        try
        {
            var rp = CreateRestorePoint;
            var result = await Task.Run(() => _applier.Undo(tx, new Progress<string>(s => Status = s), rp));
            if (result.RestorePointFailed && AskWithoutRestorePoint(result.Message))
                result = await Task.Run(() => _applier.Undo(tx, new Progress<string>(s => Status = s), false));
            Status = result.Message;
        }
        finally
        {
            IsBusy = false;
            _historyChanged();
        }
        _allPackages = [];
        await ScanStoreAsync();
    }

    private static bool AskWithoutRestorePoint(string message)
    {
        var ask = message + "\n\n¿Continuar SIN punto de restauración? Los cambios quedan registrados y se pueden deshacer desde PCTune." +
                  "\n\n• Sí: continuar.\n• No: abrir Protección del sistema para activarla.\n• Cancelar: no hacer nada.";
        switch (MessageBox.Show(ask, "No se pudo crear el punto de restauración", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel))
        {
            case MessageBoxResult.Yes: return true;
            case MessageBoxResult.No: Open("SystemPropertiesProtection"); return false;
            default: return false;
        }
    }

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Win32Exception) { }
    }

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
