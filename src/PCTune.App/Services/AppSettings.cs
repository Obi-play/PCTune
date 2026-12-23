using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;

namespace PCTune.App.Services;

/// <summary>
/// Preferencias de la interfaz (solo de este usuario): %LOCALAPPDATA%\PCTune\ajustes.json.
/// No contienen nada del sistema: los cambios de Windows siguen pasando por el servicio y el registro de cambios.
/// </summary>
public sealed class AppSettings : INotifyPropertyChanged
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCTune", "ajustes.json");

    public static AppSettings Current { get; } = Load();

    private bool _reduceAnimations;
    private bool _restorePointByDefault = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Quitar transiciones y efectos (además de lo que diga Windows).</summary>
    public bool ReduceAnimations { get => _reduceAnimations; set => Set(ref _reduceAnimations, value); }

    /// <summary>Casilla «Crear punto de restauración» marcada al abrir la app.</summary>
    public bool RestorePointByDefault { get => _restorePointByDefault; set => Set(ref _restorePointByDefault, value); }

    /// <summary>Windows tiene desactivadas las animaciones (Accesibilidad &gt; Efectos visuales).</summary>
    public static bool WindowsAnimationsOff => !SystemParameters.ClientAreaAnimation;

    /// <summary>Animaciones permitidas: ni el usuario ni Windows las han desactivado.</summary>
    public bool AnimationsEnabled => !ReduceAnimations && !WindowsAnimationsOff;

    public static string DataFolder => Path.GetDirectoryName(FilePath)!;

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var dto = JsonSerializer.Deserialize<Dto>(File.ReadAllText(FilePath));
                if (dto is not null) return new AppSettings { _reduceAnimations = dto.ReduceAnimations, _restorePointByDefault = dto.RestorePointByDefault };
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new AppSettings();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new Dto(ReduceAnimations, RestorePointByDefault), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Save();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name == nameof(ReduceAnimations)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AnimationsEnabled)));
    }

    private sealed record Dto(bool ReduceAnimations, bool RestorePointByDefault);
}
