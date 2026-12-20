using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PCTune.Core.Monitoring;

namespace PCTune.Core.Profiles;

/// <summary>
/// Un ajuste reversible. Trabaja con el valor "bruto" (lo que hay realmente en el registro o en el plan de
/// energía) para poder volver exactamente al estado anterior. null = el valor no existía.
/// </summary>
public interface ITweak
{
    TweakId Id { get; }
    TweakScope Scope { get; }
    string Name { get; }
    bool RequiresReboot { get; }
    IReadOnlyCollection<string> AllowedTargets { get; }

    string? ReadRaw();
    /// <summary>Valor bruto que corresponde a un objetivo permitido ("on", "high", "never"...).</summary>
    string? ToRaw(string target);
    bool Matches(string? raw, string target);
    string Display(string? raw);
    string DisplayTarget(string target);
    /// <summary>Motivo por el que no se puede aplicar ese objetivo en este equipo, o null.</summary>
    string? Unavailable(string target);
    /// <summary>Solo valores con el formato esperado (para deshacer de forma segura).</summary>
    bool IsValidRaw(string? raw);
    void WriteRaw(string? raw);
}

public static class Tweaks
{
    /// <param name="param">Parámetro del ajuste: ruta de OBS (ObsGpuPreference) o pantalla (RefreshRate).</param>
    public static ITweak Create(TweakId id, string? param = null) => id switch
    {
        TweakId.PowerPlan => new PowerPlanTweak(),
        TweakId.Hags => new RegistryDwordTweak(id, TweakScope.Machine, "Programación de GPU acelerada por hardware (HAGS)", Registry.LocalMachine,
            @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", on: 2, off: 1, absentText: "Predeterminado de Windows", reboot: true),
        TweakId.FastStartup => new RegistryDwordTweak(id, TweakScope.Machine, "Inicio rápido de Windows", Registry.LocalMachine,
            @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", on: 1, off: 0, absentText: "Activado (predeterminado)", reboot: false, absentIsOn: true),
        TweakId.SleepTimeoutAc => new PowerTimeoutTweak(id, "Suspensión con corriente", "STANDBYIDLE"),
        TweakId.HibernateTimeoutAc => new PowerTimeoutTweak(id, "Hibernación con corriente", "HIBERNATEIDLE"),
        TweakId.GameMode => new RegistryDwordTweak(id, TweakScope.User, "Modo de juego", Registry.CurrentUser,
            @"Software\Microsoft\GameBar", "AutoGameModeEnabled", on: 1, off: 0, absentText: "Activado (predeterminado)", reboot: false, absentIsOn: true),
        TweakId.ObsGpuPreference => new GpuPreferenceTweak(param ?? ObsPath() ?? ""),
        TweakId.RefreshRate => new Peripherals.RefreshRateTweak(param ?? throw new ArgumentException("Falta la pantalla.")),
        TweakId.MouseAcceleration => new Peripherals.MouseAccelerationTweak(),
        TweakId.DefaultAudioOutput => new Peripherals.DefaultAudioTweak(),
        TweakId.UsbSelectiveSuspend => new Peripherals.UsbSelectiveSuspendTweak(),
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    /// <summary>Ruta de obs64.exe si OBS Studio está instalado.</summary>
    public static string? ObsPath()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\OBS Studio");
        var dirs = new[] { key?.GetValue(null) as string, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "obs-studio") };
        return dirs.Where(d => !string.IsNullOrEmpty(d))
            .Select(d => Path.Combine(d!, "bin", "64bit", "obs64.exe"))
            .FirstOrDefault(File.Exists);
    }

    internal static string RunPowercfg(string args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo ejecutar powercfg.");
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(15_000)) { try { p.Kill(); } catch (InvalidOperationException) { } throw new TimeoutException("powercfg no respondió."); }
        if (p.ExitCode != 0) throw new InvalidOperationException($"powercfg {args} terminó con código {p.ExitCode}.");
        return output.Result;
    }
}

/// <summary>DWORD del registro con dos estados (on/off). null = el valor no existe.</summary>
internal sealed class RegistryDwordTweak(TweakId id, TweakScope scope, string name, RegistryKey hive, string path, string valueName,
    int on, int off, string absentText, bool reboot, bool absentIsOn = false) : ITweak
{
    public TweakId Id => id;
    public TweakScope Scope => scope;
    public string Name => name;
    public bool RequiresReboot => reboot;
    public IReadOnlyCollection<string> AllowedTargets { get; } = ["on", "off"];

    public string? ReadRaw()
    {
        using var key = hive.OpenSubKey(path);
        return key?.GetValue(valueName) is int v ? v.ToString(CultureInfo.InvariantCulture) : null;
    }

    public string? ToRaw(string target) => target switch
    {
        "on" => on.ToString(CultureInfo.InvariantCulture),
        "off" => off.ToString(CultureInfo.InvariantCulture),
        _ => throw new ArgumentException($"Valor no permitido: {target}"),
    };

    public bool Matches(string? raw, string target) =>
        raw is null ? (absentIsOn ? target == "on" : false) : raw == ToRaw(target);

    public string Display(string? raw) => raw is null ? absentText
        : raw == on.ToString(CultureInfo.InvariantCulture) ? "Activado"
        : raw == off.ToString(CultureInfo.InvariantCulture) ? "Desactivado"
        : $"Valor {raw}";

    public string DisplayTarget(string target) => target == "on" ? "Activado" : "Desactivado";

    public string? Unavailable(string target) => null;

    public bool IsValidRaw(string? raw) => raw is null || int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    public void WriteRaw(string? raw)
    {
        if (!IsValidRaw(raw)) throw new ArgumentException("Valor no válido.");
        using var key = hive.CreateSubKey(path, writable: true);
        if (raw is null) key.DeleteValue(valueName, throwOnMissingValue: false);
        else key.SetValue(valueName, int.Parse(raw, CultureInfo.InvariantCulture), RegistryValueKind.DWord);
    }
}

/// <summary>Plan de energía activo. Valor bruto: GUID del plan.</summary>
internal sealed partial class PowerPlanTweak : ITweak
{
    public static readonly IReadOnlyDictionary<string, string> Plans = new Dictionary<string, string>
    {
        ["balanced"] = "381b4222-f694-41f0-9685-ff5bb260df2e",
        ["high"] = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
        ["saver"] = "a1841308-3541-4fab-bc81-f71556f20b4a",
    };

    private static readonly Dictionary<string, string> Names = new()
    {
        ["balanced"] = "Equilibrado",
        ["high"] = "Alto rendimiento",
        ["saver"] = "Economizador",
    };

    public TweakId Id => TweakId.PowerPlan;
    public TweakScope Scope => TweakScope.Machine;
    public string Name => "Plan de energía";
    public bool RequiresReboot => false;
    public IReadOnlyCollection<string> AllowedTargets => [.. Plans.Keys];

    public string? ReadRaw() => GuidRegex().Match(Tweaks.RunPowercfg("/getactivescheme")) is { Success: true } m ? m.Value.ToLowerInvariant() : null;

    public string? ToRaw(string target) => Plans.TryGetValue(target, out var g) ? g : throw new ArgumentException($"Plan no permitido: {target}");

    public bool Matches(string? raw, string target) => raw == ToRaw(target);

    public string Display(string? raw)
    {
        var key = Plans.FirstOrDefault(p => p.Value == raw).Key;
        return key is not null ? Names[key] : raw is null ? "Desconocido" : "Plan personalizado";
    }

    public string DisplayTarget(string target) => Names.GetValueOrDefault(target, target);

    /// <summary>Muchos portátiles con Modern Standby solo tienen el plan Equilibrado.</summary>
    public string? Unavailable(string target) =>
        Tweaks.RunPowercfg("/list").Contains(ToRaw(target)!, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"El plan \"{DisplayTarget(target)}\" no existe en este equipo (habitual en portátiles con Modern Standby).";

    public bool IsValidRaw(string? raw) => raw is not null && GuidRegex().IsMatch(raw) && raw.Length == 36;

    public void WriteRaw(string? raw)
    {
        if (!IsValidRaw(raw)) throw new ArgumentException("GUID de plan no válido.");
        Tweaks.RunPowercfg($"/setactive {raw}");
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidRegex();
}

/// <summary>Tiempo de suspensión o hibernación con corriente (en el plan activo). Valor bruto: segundos.</summary>
internal sealed partial class PowerTimeoutTweak(TweakId id, string name, string setting) : ITweak
{
    public TweakId Id => id;
    public TweakScope Scope => TweakScope.Machine;
    public string Name => name;
    public bool RequiresReboot => false;
    public IReadOnlyCollection<string> AllowedTargets => ["never"];

    /// <summary>La salida de powercfg /q está traducida: se toman los dos últimos valores hexadecimales (índice AC y DC).</summary>
    public string? ReadRaw()
    {
        var hex = HexRegex().Matches(Tweaks.RunPowercfg($"/q SCHEME_CURRENT SUB_SLEEP {setting}"));
        return hex.Count >= 2 ? Convert.ToUInt32(hex[^2].Groups[1].Value, 16).ToString(CultureInfo.InvariantCulture) : null;
    }

    public string? ToRaw(string target) => target == "never" ? "0"
        : int.TryParse(target, out var minutes) && minutes is > 0 and <= 600 ? (minutes * 60).ToString(CultureInfo.InvariantCulture)
        : throw new ArgumentException($"Valor no permitido: {target}");

    public bool Matches(string? raw, string target) => raw == ToRaw(target);

    public string Display(string? raw) => raw switch
    {
        null => "Desconocido",
        "0" => "Nunca",
        _ when uint.TryParse(raw, out var s) => s % 60 == 0 ? $"{s / 60} min" : $"{s} s",
        _ => raw,
    };

    public string DisplayTarget(string target) => target == "never" ? "Nunca" : $"{target} min";

    public string? Unavailable(string target) => null;

    public bool IsValidRaw(string? raw) => uint.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var s) && s <= 86_400 * 7;

    public void WriteRaw(string? raw)
    {
        if (!IsValidRaw(raw)) throw new ArgumentException("Tiempo no válido.");
        Tweaks.RunPowercfg($"/setacvalueindex SCHEME_CURRENT SUB_SLEEP {setting} {raw}");
        Tweaks.RunPowercfg("/setactive SCHEME_CURRENT");
    }

    [GeneratedRegex(@"0x([0-9a-fA-F]{8})")]
    private static partial Regex HexRegex();
}

/// <summary>Preferencia de GPU de Windows (Configuración > Gráficos) para un ejecutable. "high" = GPU de alto rendimiento.</summary>
internal sealed class GpuPreferenceTweak(string exePath) : ITweak
{
    private const string KeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string High = "GpuPreference=2;";

    public TweakId Id => TweakId.ObsGpuPreference;
    public TweakScope Scope => TweakScope.User;
    public string Name => "OBS en la GPU de alto rendimiento";
    public bool RequiresReboot => false;
    public IReadOnlyCollection<string> AllowedTargets => ["high"];
    public string ExePath => exePath;

    public string? ReadRaw()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return exePath.Length == 0 ? null : key?.GetValue(exePath) as string;
    }

    public string? ToRaw(string target) => target == "high" ? High : throw new ArgumentException($"Valor no permitido: {target}");

    public bool Matches(string? raw, string target) => raw?.Contains("GpuPreference=2", StringComparison.OrdinalIgnoreCase) == true;

    public string Display(string? raw) => raw is null ? "Predeterminado de Windows"
        : raw.Contains("GpuPreference=2") ? "Alto rendimiento"
        : raw.Contains("GpuPreference=1") ? "Ahorro de energía"
        : "Predeterminado de Windows";

    public string DisplayTarget(string target) => "Alto rendimiento";

    public string? Unavailable(string target) => exePath.Length == 0 || !File.Exists(exePath) ? "OBS Studio no está instalado." : null;

    public bool IsValidRaw(string? raw) => raw is null || (raw.Length < 200 && raw.StartsWith("GpuPreference=", StringComparison.Ordinal));

    public void WriteRaw(string? raw)
    {
        if (!IsValidRaw(raw) || exePath.Length == 0) throw new ArgumentException("Valor no válido.");
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
        if (raw is null) key.DeleteValue(exePath, throwOnMissingValue: false);
        else key.SetValue(exePath, raw, RegistryValueKind.String);
    }
}
