using System.Globalization;
using System.Text;

namespace PCTune.Core.Monitoring;

/// <summary>
/// Histórico persistente de temperaturas: un CSV por día en %LOCALAPPDATA%\PCTune\historial,
/// una fila por sensor cada <see cref="Interval"/>. Se conservan <see cref="RetentionDays"/> días.
/// </summary>
public sealed class HistoryStore(string? directory = null)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    public const int RetentionDays = 30;

    private readonly string _dir = directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCTune", "historial");
    private DateTimeOffset _lastWrite = DateTimeOffset.MinValue;

    public string Directory => _dir;

    /// <summary>Guarda las temperaturas si ha pasado el intervalo. Errores de disco se ignoran (el histórico no es crítico).</summary>
    public void Append(SensorReading reading)
    {
        if (reading.Time - _lastWrite < Interval) return;
        _lastWrite = reading.Time;
        try
        {
            System.IO.Directory.CreateDirectory(_dir);
            var path = FileFor(reading.Time.LocalDateTime);
            var newFile = !File.Exists(path);
            var sb = new StringBuilder();
            if (newFile) sb.AppendLine("hora;id;componente;sensor;valor");
            foreach (var s in reading.Sensors.Where(s => s.Kind == SensorKind.Temperature && s.Value is not null))
                sb.Append(reading.Time.ToString("o", CultureInfo.InvariantCulture)).Append(';')
                  .Append(Clean(s.Id)).Append(';').Append(Clean(s.Component)).Append(';').Append(Clean(s.Name)).Append(';')
                  .AppendLine(s.Value!.Value.ToString("0.0", CultureInfo.InvariantCulture));
            File.AppendAllText(path, sb.ToString());
            if (newFile) Cleanup();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Carga el histórico desde <paramref name="from"/>. Devuelve puntos y metadatos por sensor.</summary>
    public Dictionary<string, (string Component, string Name, List<TimePoint> Points)> Load(DateTimeOffset from)
    {
        var result = new Dictionary<string, (string Component, string Name, List<TimePoint> Points)>();
        for (var day = from.LocalDateTime.Date; day <= DateTime.Today; day = day.AddDays(1))
        {
            var path = FileFor(day);
            if (!File.Exists(path)) continue;
            IEnumerable<string> lines;
            try { lines = File.ReadLines(path).Skip(1).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

            foreach (var line in lines)
            {
                var f = line.Split(';');
                if (f.Length < 5) continue;
                if (!DateTimeOffset.TryParse(f[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) || t < from) continue;
                if (!float.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
                if (!result.TryGetValue(f[1], out var entry)) result[f[1]] = entry = (f[2], f[3], new List<TimePoint>());
                entry.Points.Add(new TimePoint(t, v));
            }
        }
        return result;
    }

    private string FileFor(DateTime day) => Path.Combine(_dir, $"temperaturas-{day:yyyy-MM-dd}.csv");

    private void Cleanup()
    {
        var limit = DateTime.Today.AddDays(-RetentionDays);
        foreach (var file in System.IO.Directory.EnumerateFiles(_dir, "temperaturas-*.csv"))
        {
            var name = Path.GetFileNameWithoutExtension(file)["temperaturas-".Length..];
            if (DateTime.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d < limit)
                try { File.Delete(file); } catch (IOException) { }
        }
    }

    private static string Clean(string s) => s.Replace(';', ',').Replace('\n', ' ').Replace('\r', ' ');
}
