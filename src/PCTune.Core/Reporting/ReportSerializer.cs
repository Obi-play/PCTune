using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using PCTune.Core.Models;

namespace PCTune.Core.Reporting;

public static class ReportSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ToJson(HardwareReport report) => JsonSerializer.Serialize(report, Options);

    public static string ToJson<T>(T report) => JsonSerializer.Serialize(report, Options);

    public static HardwareReport? FromJson(string json) => JsonSerializer.Deserialize<HardwareReport>(json, Options);
}
