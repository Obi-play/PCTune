using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using PCTune.Core.Monitoring;

namespace PCTune.Sensors;

/// <summary>
/// Sensores mediante LibreHardwareMonitor. Solo lectura: PCTune no usa sus funciones de control de ventiladores.
/// La CPU y la placa (Super I/O) necesitan el driver PawnIO y privilegios; sin ellos se ven GPU y poco más.
/// </summary>
public sealed class LhmSensorSource : ISensorSource
{
    private readonly Computer _computer;
    private readonly object _lock = new();
    private readonly bool _elevated;

    public LhmSensorSource()
    {
        _elevated = IsElevated();
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMotherboardEnabled = true,
            IsStorageEnabled = true,
            IsMemoryEnabled = true,
        };
        _computer.Open();
    }

    public string Description => _elevated
        ? "Lectura directa con privilegios (todos los sensores)"
        : "Lectura local sin privilegios (sin el servicio no hay temperatura de CPU ni de placa)";

    public SensorReading Read()
    {
        var list = new List<SensorSample>();
        lock (_lock)
        {
            foreach (var hw in _computer.Hardware)
            {
                hw.Update();
                Collect(hw, hw.Name, Map(hw.HardwareType), list);
                foreach (var sub in hw.SubHardware)
                {
                    sub.Update();
                    Collect(sub, hw.Name, Map(hw.HardwareType), list);
                }
            }
        }
        var hint = !_elevated
            ? "Sin el servicio de PCTune no se ve la temperatura de la CPU ni de la placa. Para instalarlo, ejecuta scripts\\instalar-servicio.ps1 como administrador."
            : !PawnIoInstalled
                ? "Falta PawnIO, el driver firmado que LibreHardwareMonitor usa para leer la CPU y el chip de la placa. Instálalo desde https://pawnio.eu o con: winget install namazso.PawnIO"
                : null;
        return new SensorReading(DateTimeOffset.Now, list, Description, _elevated && PawnIoInstalled, hint);
    }

    /// <summary>Informe de diagnóstico de LibreHardwareMonitor (drivers, chips detectados...).</summary>
    public string DiagnosticReport()
    {
        lock (_lock) return _computer.GetReport();
    }

    private static void Collect(IHardware hw, string component, ComponentKind kind, List<SensorSample> list)
    {
        foreach (var s in hw.Sensors)
        {
            var sk = s.SensorType switch
            {
                SensorType.Temperature => SensorKind.Temperature,
                SensorType.Fan => SensorKind.Fan,
                SensorType.Load when IsMainLoad(kind, s.Name) => SensorKind.Load,
                SensorType.Power when IsMainPower(s.Name) => SensorKind.Power,
                _ => SensorKind.Other,
            };
            if (sk == SensorKind.Other) continue;
            // Los SSD publican sus umbrales ("Warning/Critical Temperature") como sensores: no son lecturas.
            if (sk == SensorKind.Temperature && (s.Name.StartsWith("Warning", StringComparison.OrdinalIgnoreCase) || s.Name.StartsWith("Critical", StringComparison.OrdinalIgnoreCase))) continue;
            // Algunos chips Super I/O reportan sondas desconectadas como -128 °C; sin privilegios,
            // la CPU devuelve 0 °C y 0 W: se tratan como "sin dato", no como lecturas reales.
            var value = s.Value is { } v && (sk != SensorKind.Temperature || v is > 0 and < 150) ? v : (float?)null;
            if (kind == ComponentKind.Cpu && sk == SensorKind.Power && value is 0) value = null;
            list.Add(new SensorSample(s.Identifier.ToString(), component, kind, s.Name, sk, value));
        }
    }

    private static bool IsMainLoad(ComponentKind kind, string name) =>
        (kind == ComponentKind.Cpu && name.Contains("Total", StringComparison.OrdinalIgnoreCase)) ||
        (kind == ComponentKind.Gpu && name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase));

    private static bool IsMainPower(string name) =>
        name.Contains("Package", StringComparison.OrdinalIgnoreCase) || name.Equals("GPU Power", StringComparison.OrdinalIgnoreCase);

    private static ComponentKind Map(HardwareType t) => t switch
    {
        HardwareType.Cpu => ComponentKind.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => ComponentKind.Gpu,
        HardwareType.Storage => ComponentKind.Storage,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => ComponentKind.Motherboard,
        HardwareType.Memory => ComponentKind.Memory,
        _ => ComponentKind.Other,
    };

    /// <summary>PawnIO completo (no solo el driver suelto que dejan otras herramientas).</summary>
    public static bool PawnIoInstalled =>
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll"));

    private static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public void Dispose()
    {
        lock (_lock) _computer.Close();
    }
}

/// <summary>Elige la mejor fuente: el servicio si está en marcha; si no, lectura local.</summary>
public static class SensorSources
{
    public static ISensorSource Connect() =>
        (ISensorSource?)ServiceSensorSource.TryConnect() ?? new LhmSensorSource();
}
