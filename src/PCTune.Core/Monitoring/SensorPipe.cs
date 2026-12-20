using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PCTune.Core.Monitoring;

/// <summary>
/// Protocolo entre la app (sin privilegios) y PCTune.Service: una línea de texto por petición y una línea JSON por respuesta.
/// El servicio solo acepta los comandos de <see cref="AllowedCommands"/>; los de solo lectura no cambian nada.
/// </summary>
public static class SensorPipe
{
    public const string PipeName = "PCTune.Service.v1";
    public const string SensorsCommand = "sensors";
    public const string HealthCommand = "health";
    public static readonly IReadOnlySet<string> AllowedCommands = new HashSet<string> { SensorsCommand, HealthCommand };
    public const int MaxRequestLength = 64;
    public const int MaxChangeRequestLength = 1024;

    public static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };
}

/// <summary>Cliente del servicio. Si el servicio no está en marcha, <see cref="TryConnect"/> devuelve null.</summary>
public sealed class ServiceSensorSource : ISensorSource
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;

    private ServiceSensorSource(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        _reader = new StreamReader(pipe, leaveOpen: true);
        _writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
    }

    public string Description => "Servicio PCTune (todos los sensores)";

    public static ServiceSensorSource? TryConnect(int timeoutMs = 500)
    {
        var pipe = new NamedPipeClientStream(".", SensorPipe.PipeName, PipeDirection.InOut);
        try
        {
            pipe.Connect(timeoutMs);
            return new ServiceSensorSource(pipe);
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            pipe.Dispose();
            return null;
        }
    }

    public SensorReading Read()
    {
        _writer.WriteLine(SensorPipe.SensorsCommand);
        var line = _reader.ReadLine() ?? throw new IOException("El servicio cerró la conexión.");
        return JsonSerializer.Deserialize<SensorReading>(line, SensorPipe.Json)
               ?? throw new IOException("Respuesta del servicio no válida.");
    }

    public void Dispose()
    {
        _reader.Dispose();
        try { _writer.Dispose(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { } // el servicio ya cerró la conexión
        _pipe.Dispose();
    }
}
