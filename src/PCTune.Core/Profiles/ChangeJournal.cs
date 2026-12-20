using System.Text.Json;
using System.Text.Json.Serialization;

namespace PCTune.Core.Profiles;

/// <summary>
/// Registro de cambios en JSON. Hay dos: el de la app (%LOCALAPPDATA%\PCTune\cambios.json, ajustes del usuario)
/// y el del servicio (%ProgramData%\PCTune\cambios.json, ajustes del sistema; los usuarios pueden leerlo).
/// </summary>
public sealed class ChangeJournal(string path)
{
    public static string UserPath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCTune", "cambios.json");
    public static string MachinePath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PCTune", "cambios.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _lock = new();

    public string Path => path;

    public List<ChangeRecord> Load()
    {
        lock (_lock)
        {
            try
            {
                return File.Exists(path)
                    ? JsonSerializer.Deserialize<List<ChangeRecord>>(File.ReadAllText(path), Options) ?? []
                    : [];
            }
            catch (JsonException) { return []; }
            catch (IOException) { return []; }
        }
    }

    public void Add(ChangeRecord record) => Update(list => list.Add(record));

    public void MarkReverted(string id) => Update(list =>
    {
        if (list.FirstOrDefault(r => r.Id == id) is { } r) r.RevertedAt = DateTimeOffset.Now;
    });

    private void Update(Action<List<ChangeRecord>> change)
    {
        lock (_lock)
        {
            var list = Load();
            change(list);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, Options));
            File.Move(tmp, path, overwrite: true); // escritura atómica: el registro nunca queda a medias
        }
    }
}
