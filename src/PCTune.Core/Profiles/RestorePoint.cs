using System.Management;
using Microsoft.Win32;

namespace PCTune.Core.Profiles;

/// <summary>
/// Punto de restauración del sistema (requiere privilegios: lo crea PCTune.Service).
/// Windows solo permite uno cada 24 h por defecto; PCTune levanta ese límite solo durante la
/// creación y deja el valor como estaba.
/// </summary>
public static class RestorePoint
{
    private const string FrequencyKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string FrequencyValue = "SystemRestorePointCreationFrequency";

    public static (bool Ok, string Message) Create(string description)
    {
        description = Sanitize(description);
        using var key = Registry.LocalMachine.CreateSubKey(FrequencyKey, writable: true);
        var previous = key.GetValue(FrequencyValue);
        key.SetValue(FrequencyValue, 0, RegistryValueKind.DWord);
        try
        {
            var before = LatestSequence();
            using var cls = new ManagementClass(new ManagementScope(@"\\.\root\default"), new ManagementPath("SystemRestore"), null);
            using var input = cls.GetMethodParameters("CreateRestorePoint");
            input["Description"] = description;
            input["RestorePointType"] = 12u;  // MODIFY_SETTINGS
            input["EventType"] = 100u;        // BEGIN_SYSTEM_CHANGE
            using var output = cls.InvokeMethod("CreateRestorePoint", input, null);
            var rc = Convert.ToUInt32(output["ReturnValue"]);
            if (rc != 0)
                return (false, $"Windows no pudo crear el punto de restauración (código {rc}). Comprueba que la protección del sistema está activada en la unidad C: (Panel de control > Recuperación > Configurar Restaurar sistema).");
            if (LatestSequence() <= before)
                return (false, "Windows no creó el punto de restauración. Probablemente la protección del sistema está desactivada en la unidad C:.");
            return (true, $"Punto de restauración creado: {description}");
        }
        catch (ManagementException e)
        {
            return (false, $"No se pudo crear el punto de restauración: {e.Message}");
        }
        finally
        {
            if (previous is null) key.DeleteValue(FrequencyValue, throwOnMissingValue: false);
            else key.SetValue(FrequencyValue, previous, RegistryValueKind.DWord);
        }
    }

    private static uint LatestSequence()
    {
        using var searcher = new ManagementObjectSearcher(@"root\default", "SELECT SequenceNumber FROM SystemRestore");
        uint max = 0;
        foreach (var o in searcher.Get())
            using (o) max = Math.Max(max, Convert.ToUInt32(o["SequenceNumber"]));
        return max;
    }

    internal static string Sanitize(string s)
    {
        var clean = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length switch { 0 => "PCTune", > 64 => clean[..64], _ => clean };
    }
}
