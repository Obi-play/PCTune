using System.Text.Json;
using System.Text.RegularExpressions;
using PCTune.Core.Models;

namespace PCTune.Core.Bios;

/// <summary>Un paso en la BIOS: ruta de menús, opción y valor que hay que poner.</summary>
public sealed class BiosStep
{
    public List<string> Path { get; set; } = [];
    public string Option { get; set; } = "";
    public string Value { get; set; } = "";
}

public sealed class SettingGuide
{
    public List<BiosStep>? Steps { get; set; }
    public SettingGuide? Amd { get; set; }
    public SettingGuide? Intel { get; set; }

    /// <summary>Pasos para la plataforma; si no hay específicos, los generales del fabricante.</summary>
    public List<BiosStep>? For(CpuVendor vendor) =>
        (vendor == CpuVendor.Amd ? Amd?.Steps : vendor == CpuVendor.Intel ? Intel?.Steps : null) ?? Steps ?? Amd?.Steps ?? Intel?.Steps;
}

public sealed class ModelOverride
{
    public string Match { get; set; } = "";
    public Dictionary<string, SettingGuide> Settings { get; set; } = [];
}

/// <summary>Guía de un fabricante de placa (data/boards/*.json).</summary>
public sealed class BoardGuide
{
    public int Schema { get; set; } = 1;
    public string Vendor { get; set; } = "";
    public string Match { get; set; } = "";
    public string BiosKey { get; set; } = "";
    public string BootMenuKey { get; set; } = "";
    public string AdvancedMode { get; set; } = "";
    public string SaveKey { get; set; } = "";
    public Dictionary<string, SettingGuide> Settings { get; set; } = [];
    public List<ModelOverride> Models { get; set; } = [];
}

public sealed class BoardDatabase
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public List<BoardGuide> Vendors { get; } = [];
    public BoardGuide Generic { get; private set; } = new() { Vendor = "Genérica" };

    public static BoardDatabase Load(string? directory = null)
    {
        var dir = directory ?? Path.Combine(AppContext.BaseDirectory, "data", "boards");
        var db = new BoardDatabase();
        if (!Directory.Exists(dir)) return db;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f))
        {
            var guide = JsonSerializer.Deserialize<BoardGuide>(File.ReadAllText(file), Options);
            if (guide is null) continue;
            if (Path.GetFileNameWithoutExtension(file).Equals("generic", StringComparison.OrdinalIgnoreCase)) db.Generic = guide;
            else db.Vendors.Add(guide);
        }
        return db;
    }

    /// <summary>Fabricante de la placa detectada, o la guía genérica (Known = false) si no está en la base de datos.</summary>
    public (BoardGuide Guide, bool Known) Resolve(BoardInfo? board, ComputerInfo? computer)
    {
        var text = $"{board?.Manufacturer} {computer?.Manufacturer}";
        foreach (var v in Vendors)
            if (v.Match.Length > 0 && Safe(text, v.Match)) return (v, true);
        return (Generic, false);
    }

    /// <summary>Pasos de un ajuste: modelo concreto → fabricante → guía genérica.</summary>
    public List<BiosStep> StepsFor(BoardGuide guide, string? model, string settingId, CpuVendor vendor)
    {
        if (model is not null)
            foreach (var m in guide.Models)
                if (Safe(model, m.Match) && m.Settings.TryGetValue(settingId, out var ms) && ms.For(vendor) is { } modelSteps)
                    return modelSteps;
        if (guide.Settings.TryGetValue(settingId, out var s) && s.For(vendor) is { } steps) return steps;
        return Generic.Settings.TryGetValue(settingId, out var g) ? g.For(vendor) ?? [] : [];
    }

    private static bool Safe(string input, string pattern)
    {
        try { return Regex.IsMatch(input, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)); }
        catch (ArgumentException) { return false; }
    }
}
