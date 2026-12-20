using System.Text.Json;
using System.Text.RegularExpressions;
using PCTune.Core.Models;

namespace PCTune.Core.Monitoring;

/// <summary>Umbrales de alerta editables en data/alerts.json.</summary>
public sealed class AlertRules
{
    public int Schema { get; set; } = 1;
    /// <summary>Segundos que la temperatura debe mantenerse sobre el umbral antes de avisar (evita picos).</summary>
    public int SustainSeconds { get; set; } = 5;
    /// <summary>Grados por debajo del umbral necesarios para dar la alerta por terminada.</summary>
    public float Hysteresis { get; set; } = 3;
    public List<Rule> Rules { get; set; } = [];

    public sealed class Rule
    {
        public ComponentKind Component { get; set; }
        /// <summary>Expresión regular sobre el nombre del sensor (opcional).</summary>
        public string? Sensor { get; set; }
        /// <summary>Expresión regular sobre el identificador del sensor (opcional), p. ej. "nvme".</summary>
        public string? IdPattern { get; set; }
        public float Warning { get; set; }
        public float Critical { get; set; }
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static AlertRules Parse(string json) => JsonSerializer.Deserialize<AlertRules>(json, Options) ?? Default();

    public static AlertRules LoadDefault()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "data", "alerts.json");
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : Default(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return Default(); }
    }

    /// <summary>Valores de reserva si falta el JSON.</summary>
    public static AlertRules Default() => new()
    {
        Rules =
        [
            new() { Component = ComponentKind.Cpu, Warning = 90, Critical = 95 },
            new() { Component = ComponentKind.Gpu, Warning = 85, Critical = 90 },
            new() { Component = ComponentKind.Storage, Warning = 55, Critical = 65 },
        ],
    };

    /// <summary>La primera regla que encaja (el orden del JSON importa: de más específica a más general).</summary>
    public Rule? Find(SensorSample s) => Rules.FirstOrDefault(r =>
        r.Component == s.ComponentKind &&
        (r.Sensor is null || Matches(s.Name, r.Sensor)) &&
        (r.IdPattern is null || Matches(s.Id, r.IdPattern)));

    private static bool Matches(string input, string pattern)
    {
        try { return Regex.IsMatch(input, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50)); }
        catch (ArgumentException) { return false; }
    }
}

/// <summary>Alertas de temperatura con tiempo mínimo sobre el umbral e histéresis.</summary>
public sealed class AlertEngine(AlertRules rules)
{
    private sealed class State
    {
        public FindingSeverity? Active;
        public FindingSeverity? Pending;
        public DateTimeOffset PendingSince;
    }

    private readonly Dictionary<string, State> _states = [];

    public AlertRules Rules => rules;

    public List<(SensorSample Sensor, FindingSeverity Severity)> Active { get; } = [];

    public List<AlertEvent> Evaluate(SensorReading reading)
    {
        var events = new List<AlertEvent>();
        Active.Clear();

        foreach (var s in reading.Sensors)
        {
            if (s.Kind != SensorKind.Temperature || s.Value is not { } v || rules.Find(s) is not { } rule) continue;
            if (!_states.TryGetValue(s.Id, out var st)) _states[s.Id] = st = new State();

            FindingSeverity? level = v >= rule.Critical ? FindingSeverity.Critical : v >= rule.Warning ? FindingSeverity.Warning : null;

            // Subida de nivel: solo si se mantiene SustainSeconds.
            if (level is { } l && (st.Active is null || l > st.Active))
            {
                if (st.Pending != l) { st.Pending = l; st.PendingSince = reading.Time; }
                if ((reading.Time - st.PendingSince).TotalSeconds >= rules.SustainSeconds)
                {
                    st.Active = l;
                    st.Pending = null;
                    events.Add(new AlertEvent(reading.Time, l, s.Component, s.Name, v, Threshold(rule, l), false));
                }
            }
            else
            {
                st.Pending = null;
            }

            // Fin de la alerta: con histéresis respecto al umbral de aviso.
            if (st.Active is { } active && v < rule.Warning - rules.Hysteresis)
            {
                events.Add(new AlertEvent(reading.Time, active, s.Component, s.Name, v, Threshold(rule, active), true));
                st.Active = null;
            }

            if (st.Active is { } a) Active.Add((s, a));
        }
        return events;
    }

    private static float Threshold(AlertRules.Rule r, FindingSeverity s) => s == FindingSeverity.Critical ? r.Critical : r.Warning;
}
