using System.IO.Pipes;
using System.Text.Json;

namespace PCTune.Core.Monitoring;

/// <summary>Petición puntual al servicio (una conexión por petición). Devuelve null si el servicio no está en marcha.</summary>
public static class ServiceClient
{
    public static T? TryRequest<T>(string command, int connectTimeoutMs = 500) where T : class
    {
        if (!SensorPipe.AllowedCommands.Contains(command)) throw new ArgumentException($"Comando no permitido: {command}");
        using var pipe = new NamedPipeClientStream(".", SensorPipe.PipeName, PipeDirection.InOut);
        try
        {
            pipe.Connect(connectTimeoutMs);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            writer.WriteLine(command);
            var line = reader.ReadLine();
            return line is null || line.StartsWith("{\"error\"", StringComparison.Ordinal)
                ? null
                : JsonSerializer.Deserialize<T>(line, SensorPipe.Json);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
