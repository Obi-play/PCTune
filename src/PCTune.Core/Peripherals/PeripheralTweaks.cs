using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PCTune.Core.Profiles;

namespace PCTune.Core.Peripherals;

public sealed record DisplayInfo(string DeviceName, string Name, int Width, int Height, int CurrentHz, int MaxHz);

/// <summary>Pantallas conectadas y sus frecuencias disponibles (sin privilegios).</summary>
public static class Displays
{
    public static List<DisplayInfo> List()
    {
        var list = new List<DisplayInfo>();
        var adapter = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref adapter, 0); i++, adapter.cb = Marshal.SizeOf<DisplayDevice>())
        {
            if ((adapter.StateFlags & 0x1) == 0) continue; // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP
            var current = Current(adapter.DeviceName);
            if (current is null) continue;
            var monitor = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
            var name = EnumDisplayDevices(adapter.DeviceName, 0, ref monitor, 0) ? monitor.DeviceString : adapter.DeviceString;
            var max = Modes(adapter.DeviceName).Where(m => m.dmPelsWidth == current.Value.dmPelsWidth && m.dmPelsHeight == current.Value.dmPelsHeight)
                .Select(m => m.dmDisplayFrequency).DefaultIfEmpty(current.Value.dmDisplayFrequency).Max();
            list.Add(new DisplayInfo(adapter.DeviceName, name, current.Value.dmPelsWidth, current.Value.dmPelsHeight, current.Value.dmDisplayFrequency, max));
        }
        return list;
    }

    internal static DevMode? Current(string device)
    {
        var dm = NewDevMode();
        return EnumDisplaySettings(device, -1, ref dm) ? dm : null; // ENUM_CURRENT_SETTINGS
    }

    internal static IEnumerable<DevMode> Modes(string device)
    {
        var dm = NewDevMode();
        for (int i = 0; EnumDisplaySettings(device, i, ref dm); i++)
        {
            if (dm.dmBitsPerPel >= 24) yield return dm;
            dm = NewDevMode();
        }
    }

    internal static void SetMode(string device, int width, int height, int hz)
    {
        var mode = Modes(device).FirstOrDefault(m => m.dmPelsWidth == width && m.dmPelsHeight == height && m.dmDisplayFrequency == hz);
        if (mode.dmPelsWidth == 0) throw new ArgumentException($"La pantalla no admite {width}×{height} a {hz} Hz.");
        mode.dmFields = 0x80000 | 0x100000 | 0x400000 | 0x40000; // ancho, alto, frecuencia y bits por píxel
        var rc = ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, 0x1 /* CDS_UPDATEREGISTRY */, IntPtr.Zero);
        if (rc != 0) throw new InvalidOperationException($"Windows no aceptó el modo de pantalla (código {rc}).");
    }

    private static DevMode NewDevMode() => new() { dmSize = (short)Marshal.SizeOf<DevMode>() };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice dd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode dm);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsEx(string device, ref DevMode dm, IntPtr hwnd, uint flags, IntPtr param);
}

/// <summary>Frecuencia de una pantalla (valor bruto "ancho x alto @ Hz"). Mantiene la resolución.</summary>
internal sealed partial class RefreshRateTweak(string device) : ITweak
{
    public TweakId Id => TweakId.RefreshRate;
    public TweakScope Scope => TweakScope.User;
    public string Name => "Frecuencia de actualización de la pantalla";
    public bool RequiresReboot => false;
    public IReadOnlyCollection<string> AllowedTargets => ["max"];

    public string? ReadRaw() => Displays.Current(device) is { } c ? $"{c.dmPelsWidth}x{c.dmPelsHeight}@{c.dmDisplayFrequency}" : null;

    public string? ToRaw(string target)
    {
        if (target != "max") throw new ArgumentException($"Valor no permitido: {target}");
        var d = Displays.List().FirstOrDefault(x => x.DeviceName == device) ?? throw new ArgumentException("Pantalla no encontrada.");
        return $"{d.Width}x{d.Height}@{d.MaxHz}";
    }

    public bool Matches(string? raw, string target) => raw is not null && raw == ToRaw(target);
    public string Display(string? raw) => raw is not null && Parse(raw) is { } p ? $"{p.Hz} Hz ({p.W}×{p.H})" : "Desconocida";
    public string DisplayTarget(string target) => Display(ToRaw(target));
    public string? Unavailable(string target) => Displays.List().Any(x => x.DeviceName == device) ? null : "Pantalla no conectada.";
    public bool IsValidRaw(string? raw) => raw is not null && Parse(raw) is not null;

    public void WriteRaw(string? raw)
    {
        var p = raw is null ? null : Parse(raw);
        if (p is null) throw new ArgumentException("Modo no válido.");
        Displays.SetMode(device, p.Value.W, p.Value.H, p.Value.Hz);
    }

    internal static (int W, int H, int Hz)? Parse(string raw)
    {
        var m = ModeRegex().Match(raw);
        return m.Success ? (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)) : null;
    }

    [GeneratedRegex(@"^(\d{3,5})x(\d{3,5})@(\d{2,3})$")]
    private static partial Regex ModeRegex();
}

/// <summary>«Mejorar la precisión del puntero» (aceleración). Valor bruto "velocidad,umbral1,umbral2".</summary>
internal sealed partial class MouseAccelerationTweak : ITweak
{
    private const string Key = @"Control Panel\Mouse";

    public TweakId Id => TweakId.MouseAcceleration;
    public TweakScope Scope => TweakScope.User;
    public string Name => "Aceleración del ratón (Mejorar la precisión del puntero)";
    public bool RequiresReboot => false;
    public IReadOnlyCollection<string> AllowedTargets => ["on", "off"];

    public string? ReadRaw()
    {
        using var k = Registry.CurrentUser.OpenSubKey(Key);
        return k is null ? null : $"{k.GetValue("MouseSpeed") ?? "1"},{k.GetValue("MouseThreshold1") ?? "6"},{k.GetValue("MouseThreshold2") ?? "10"}";
    }

    public string? ToRaw(string target) => target switch { "off" => "0,0,0", "on" => "1,6,10", _ => throw new ArgumentException(target) };
    public bool Matches(string? raw, string target) => target == "off" ? raw?.StartsWith("0,", StringComparison.Ordinal) == true : raw?.StartsWith("0,", StringComparison.Ordinal) == false;
    public string Display(string? raw) => raw is null ? "Desconocido" : raw.StartsWith("0,", StringComparison.Ordinal) ? "Desactivada" : "Activada";
    public string DisplayTarget(string target) => target == "off" ? "Desactivada" : "Activada";
    public string? Unavailable(string target) => null;
    public bool IsValidRaw(string? raw) => raw is not null && RawRegex().IsMatch(raw);

    public void WriteRaw(string? raw)
    {
        if (!IsValidRaw(raw)) throw new ArgumentException("Valor no válido.");
        var p = raw!.Split(',');
        using (var k = Registry.CurrentUser.CreateSubKey(Key, writable: true))
        {
            k.SetValue("MouseSpeed", p[0], RegistryValueKind.String);
            k.SetValue("MouseThreshold1", p[1], RegistryValueKind.String);
            k.SetValue("MouseThreshold2", p[2], RegistryValueKind.String);
        }
        // Aplicar sin cerrar sesión: SPI_SETMOUSE con [umbral1, umbral2, aceleración].
        var values = new[] { int.Parse(p[1], CultureInfo.InvariantCulture), int.Parse(p[2], CultureInfo.InvariantCulture), int.Parse(p[0], CultureInfo.InvariantCulture) };
        SystemParametersInfo(0x0004, 0, values, 0x3);
    }

    [GeneratedRegex(@"^[0-2],\d{1,2},\d{1,2}$")]
    private static partial Regex RawRegex();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, int[] values, uint winIni);
}

/// <summary>Suspensión selectiva de USB en el plan de energía activo (lo aplica el servicio). Valor bruto: 0 o 1.</summary>
internal sealed partial class UsbSelectiveSuspendTweak : ITweak
{
    private const string Sub = "2a737441-1930-4402-8d77-b2bebba308a3";
    private const string Setting = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";

    public TweakId Id => TweakId.UsbSelectiveSuspend;
    public TweakScope Scope => TweakScope.Machine;
    public string Name => "Suspensión selectiva de USB (con corriente)";
    public bool RequiresReboot => false;
    public IReadOnlyCollection<string> AllowedTargets => ["on", "off"];

    public string? ReadRaw()
    {
        var hex = HexRegex().Matches(Tweaks.RunPowercfg($"/q SCHEME_CURRENT {Sub} {Setting}"));
        return hex.Count >= 2 ? Convert.ToUInt32(hex[^2].Groups[1].Value, 16).ToString(CultureInfo.InvariantCulture) : null;
    }

    public string? ToRaw(string target) => target switch { "on" => "1", "off" => "0", _ => throw new ArgumentException(target) };
    public bool Matches(string? raw, string target) => raw == ToRaw(target);
    public string Display(string? raw) => raw switch { "1" => "Activada", "0" => "Desactivada", _ => "Desconocida" };
    public string DisplayTarget(string target) => target == "on" ? "Activada" : "Desactivada";
    public string? Unavailable(string target) => null;
    public bool IsValidRaw(string? raw) => raw is "0" or "1";

    public void WriteRaw(string? raw)
    {
        if (!IsValidRaw(raw)) throw new ArgumentException("Valor no válido.");
        Tweaks.RunPowercfg($"/setacvalueindex SCHEME_CURRENT {Sub} {Setting} {raw}");
        Tweaks.RunPowercfg("/setactive SCHEME_CURRENT");
    }

    [GeneratedRegex(@"0x([0-9a-fA-F]{8})")]
    private static partial Regex HexRegex();
}
