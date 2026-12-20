using System.IO.Pipes;
using System.Text.Json;

namespace PCTune.Core.Monitoring;

/// <summary>Petición puntual al servicio (una conexión por petición). Devuelve null si el servicio no está en marcha.</summary>
public static class ServiceClient
{
    /// <summary>
    /// Envía una petición de cambio. El servicio solo puede identificar al cliente (nivel Identification),
    /// nunca actuar en su nombre. Devuelve null si el servicio no está en marcha.
    /// </summary>
    public static Profiles.ServiceResponse? Send(Profiles.ServiceRequest request, int connectTimeoutMs = 1000)
    {
        using var pipe = new NamedPipeClientStream(".", SensorPipe.PipeName, PipeDirection.InOut, PipeOptions.None,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        try
        {
            pipe.Connect(connectTimeoutMs);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
            writer.WriteLine(JsonSerializer.Serialize(request, SensorPipe.Json));
            var line = reader.ReadLine(); // crear un punto de restauración puede tardar un minuto
            return line is null ? null : JsonSerializer.Deserialize<Profiles.ServiceResponse>(line, SensorPipe.Json);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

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
