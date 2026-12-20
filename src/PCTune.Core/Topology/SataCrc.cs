using System.Management;
using System.Text.Json;
using PCTune.Core.Scanning;

namespace PCTune.Core.Topology;

/// <summary>
/// Contador SMART 199 (UDMA CRC Error Count) de los discos SATA. Un valor que sube indica problema de
/// cable o puerto, no del disco. Leer SMART requiere administrador: sin él se informa y se sigue.
/// El último valor se guarda en %LOCALAPPDATA%\PCTune para saber si el contador sigue aumentando.
/// </summary>
internal static class SataCrc
{
    private const byte CrcAttributeId = 199;

    public static List<SataCrcReading> Read()
    {
        // Con el servicio en marcha, SMART llega por él (sin necesidad de que la app sea administradora).
        if (Monitoring.ServiceClient.TryRequest<List<Health.DiskHealthInfo>>(Monitoring.SensorPipe.HealthCommand) is { } fromService)
        {
            var hist = LoadHistory();
            var result = fromService.Where(d => d.Bus == Models.DiskBusType.Sata).Select(d =>
            {
                var key = string.IsNullOrEmpty(d.Serial) ? d.Name : d.Serial;
                ulong? prev = hist.TryGetValue(key, out var p) ? p : null;
                if (d.CrcErrors is { } c) hist[key] = c;
                return new SataCrcReading(d.Name, d.CrcErrors, prev, d.CrcErrors is null ? SmartReadStatus.NotAvailable : SmartReadStatus.Ok);
            }).ToList();
            SaveHistory(hist);
            return result;
        }

        var disks = Wmi.Query("SELECT FriendlyName, Model, SerialNumber, BusType FROM MSFT_PhysicalDisk", Wmi.Storage)
            .Where(d => Wmi.U16(d, "BusType") == 11) // SATA
            .Select(d => (Name: Wmi.Str(d, "FriendlyName") ?? Wmi.Str(d, "Model") ?? "Disco SATA", Model: Wmi.Str(d, "Model") ?? "", Serial: Wmi.Str(d, "SerialNumber") ?? ""))
            .ToList();
        if (disks.Count == 0) return [];

        List<(string Instance, byte[] Data)> smart;
        try
        {
            smart = Wmi.Query("SELECT InstanceName, VendorSpecific FROM MSStorageDriver_ATAPISmartData", @"root\WMI")
                .Select(m => (Wmi.Str(m, "InstanceName") ?? "", Wmi.Raw(m, "VendorSpecific") as byte[] ?? []))
                .ToList();
        }
        catch (ManagementException e) when (e.ErrorCode == ManagementStatus.AccessDenied)
        {
            return disks.Select(d => new SataCrcReading(d.Name, null, null, SmartReadStatus.AccessDenied)).ToList();
        }
        catch (UnauthorizedAccessException)
        {
            return disks.Select(d => new SataCrcReading(d.Name, null, null, SmartReadStatus.AccessDenied)).ToList();
        }

        var history = LoadHistory();
        var readings = new List<SataCrcReading>();
        foreach (var d in disks)
        {
            var entry = smart.FirstOrDefault(s => MatchesModel(s.Instance, d.Model));
            var count = entry.Data is { Length: > 0 } ? ParseAttribute(entry.Data, CrcAttributeId) : null;
            var key = string.IsNullOrEmpty(d.Serial) ? d.Name : d.Serial;
            ulong? previous = history.TryGetValue(key, out var p) ? p : null;
            if (count is not null) history[key] = count.Value;
            readings.Add(new SataCrcReading(d.Name, count, previous, count is null ? SmartReadStatus.NotAvailable : SmartReadStatus.Ok));
        }
        SaveHistory(history);
        return readings;
    }

    /// <summary>Tabla de atributos SMART: 2 bytes de versión y 30 entradas de 12 bytes (id, flags[2], actual, peor, raw[6], reservado).</summary>
    internal static ulong? ParseAttribute(byte[] data, byte id)
    {
        for (int offset = 2; offset + 12 <= data.Length && offset < 2 + 30 * 12; offset += 12)
        {
            if (data[offset] != id) continue;
            ulong raw = 0;
            for (int i = 5; i >= 0; i--) raw = (raw << 8) | data[offset + 5 + i];
            return raw;
        }
        return null;
    }

    /// <summary>InstanceName tipo "SCSI\Disk&amp;Ven_TOSHIBA&amp;Prod_HDWD120\4&amp;..."; se exige que aparezcan todas las palabras del modelo.</summary>
    internal static bool MatchesModel(string instanceName, string model)
    {
        if (string.IsNullOrWhiteSpace(model)) return false;
        var inst = Normalize(instanceName);
        return model.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(t => inst.Contains(Normalize(t)));
    }

    private static string Normalize(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static string HistoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCTune", "sata-crc.json");

    private static Dictionary<string, ulong> LoadHistory()
    {
        try
        {
            return File.Exists(HistoryPath)
                ? JsonSerializer.Deserialize<Dictionary<string, ulong>>(File.ReadAllText(HistoryPath)) ?? []
                : [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    private static void SaveHistory(Dictionary<string, ulong> history)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
            File.WriteAllText(HistoryPath, JsonSerializer.Serialize(history));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
