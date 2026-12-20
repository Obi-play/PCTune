using System.Diagnostics;
using PCTune.Core.Topology.Interop;

namespace PCTune.Core.Drivers;

/// <summary>Operaciones sobre el almacén de drivers (las ejecuta PCTune.Service). Interfaz para poder probar sin tocar el sistema.</summary>
public interface IDriverStoreOps
{
    /// <summary>Motivo por el que no se puede quitar, o null.</summary>
    string? CheckRemovable(string publishedName);
    /// <summary>Exporta el paquete a <paramref name="backupDir"/> y lo elimina. Devuelve el nombre original.</summary>
    string Remove(string publishedName, string backupDir);
    /// <summary>Vuelve a instalar el paquete desde la copia.</summary>
    void Restore(string backupDir);
}

/// <summary>
/// Implementación con pnputil. Nunca usa /force: si Windows considera que el paquete está en uso, se niega.
/// Antes de borrar se exporta el paquete completo para poder restaurarlo.
/// </summary>
public sealed class PnpUtilDriverOps : IDriverStoreOps
{
    public static string BackupRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PCTune", "copias-drivers");

    public string? CheckRemovable(string publishedName)
    {
        if (!DriverStore.IsValidPublishedName(publishedName)) return "Nombre de paquete no válido.";
        var package = DriverStore.Packages().FirstOrDefault(p => p.PublishedName.Equals(publishedName, StringComparison.OrdinalIgnoreCase));
        if (package is null) return "El paquete no está en el almacén de drivers.";
        if (DriverCleanup.ProtectedClasses.Contains(package.Class)) return $"Clase protegida ({package.Class}): PCTune no la quita.";
        var inUse = DeviceTree.EnumerateDriverUse()
            .Where(d => d.IsPresent && string.Equals(d.InfPath, publishedName, StringComparison.OrdinalIgnoreCase))
            .Select(d => d.Name).FirstOrDefault();
        return inUse is null ? null : $"Lo usa un dispositivo conectado ({inUse}).";
    }

    public string Remove(string publishedName, string backupDir)
    {
        var original = DriverStore.Packages().First(p => p.PublishedName.Equals(publishedName, StringComparison.OrdinalIgnoreCase)).OriginalName;
        Directory.CreateDirectory(backupDir);
        var (exportCode, exportOut) = PnpUtil($"/export-driver {publishedName} \"{backupDir}\"");
        if (exportCode != 0 || !Directory.EnumerateFiles(backupDir, "*.inf", SearchOption.AllDirectories).Any())
            throw new InvalidOperationException($"No se pudo hacer la copia del paquete (pnputil {exportCode}). No se ha borrado nada. {exportOut}");
        // /uninstall solo afecta a dispositivos desconectados: ya se comprobó que ninguno conectado lo usa.
        var (code, output) = PnpUtil($"/delete-driver {publishedName} /uninstall");
        if (code is not (0 or 3010))
            throw new InvalidOperationException($"Windows no permitió borrar el paquete (pnputil {code}). La copia queda en {backupDir}. {output}");
        return original;
    }

    public void Restore(string backupDir)
    {
        var inf = Directory.EnumerateFiles(backupDir, "*.inf", SearchOption.AllDirectories).FirstOrDefault()
                  ?? throw new InvalidOperationException("La copia del paquete no está completa.");
        var (code, output) = PnpUtil($"/add-driver \"{inf}\" /install");
        if (code is not (0 or 3010 or 259)) // 259: ningún dispositivo conectado lo necesita ahora (queda en el almacén)
            throw new InvalidOperationException($"No se pudo restaurar el paquete (pnputil {code}). {output}");
    }

    private static (int Code, string Output) PnpUtil(string args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo ejecutar pnputil.");
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(120_000)) { try { p.Kill(); } catch (InvalidOperationException) { } throw new TimeoutException("pnputil no respondió."); }
        var text = output.Result.Trim();
        return (p.ExitCode, text.Length > 300 ? text[^300..] : text);
    }
}
