using System.Diagnostics.Eventing.Reader;
using System.Text.Json;
using System.Text.Json.Serialization;
using PCTune.Core.Models;

namespace PCTune.Core.Health;

/// <summary>Reglas editables en data/events.json.</summary>
public sealed class EventRules
{
    public int Schema { get; set; } = 1;
    public List<Rule> Rules { get; set; } = [];

    public sealed class Rule
    {
        public string Category { get; set; } = "";
        public string Provider { get; set; } = "";
        public List<int> Ids { get; set; } = [];
        public string Title { get; set; } = "";
        public FindingSeverity Severity { get; set; } = FindingSeverity.Info;
        public int? WarnAt { get; set; }
        public string Recommendation { get; set; } = "";
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static EventRules Parse(string json) => JsonSerializer.Deserialize<EventRules>(json, Options) ?? new EventRules();

    public static EventRules LoadDefault(ICollection<ScanIssue>? issues = null)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "events.json");
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : new EventRules(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            issues?.Add(new ScanIssue("Reglas de eventos", e.Message));
            return new EventRules();
        }
    }

    /// <summary>Severidad final: una regla Info sube a Warning si hay al menos WarnAt eventos.</summary>
    public static FindingSeverity SeverityFor(Rule rule, int count) =>
        rule.Severity == FindingSeverity.Info && rule.WarnAt is { } n && count >= n ? FindingSeverity.Warning : rule.Severity;
}

/// <summary>Resume eventos del registro System (legible sin privilegios) según data/events.json.</summary>
internal static class EventLogScanner
{
    private const int MaxEventsPerRule = 500;

    public static List<EventGroup> Scan(EventRules rules, int days)
    {
        var groups = new List<EventGroup>();
        var ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
        foreach (var rule in rules.Rules.Where(r => r.Ids.Count > 0))
        {
            var ids = string.Join(" or ", rule.Ids.Select(id => $"EventID={id}"));
            var xpath = $"*[System[Provider[@Name='{rule.Provider.Replace("'", "")}'] and ({ids}) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
            var query = new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true };

            int count = 0;
            DateTime? last = null;
            string sample = "";
            using var reader = new EventLogReader(query);
            for (EventRecord? e = reader.ReadEvent(); e is not null && count < MaxEventsPerRule; e = reader.ReadEvent())
            {
                using (e)
                {
                    count++;
                    if (last is null)
                    {
                        last = e.TimeCreated;
                        sample = Describe(e);
                    }
                }
            }
            if (count == 0) continue;
            groups.Add(new EventGroup(rule.Category, rule.Title, EventRules.SeverityFor(rule, count), count,
                last ?? DateTime.Now, sample, rule.Recommendation));
        }
        return groups.OrderByDescending(g => g.Severity).ThenByDescending(g => g.Count).ToList();
    }

    private static string Describe(EventRecord e)
    {
        string? text = null;
        try { text = e.FormatDescription(); }
        catch (EventLogException) { }
        text ??= $"Evento {e.Id} de {e.ProviderName}";
        text = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}
