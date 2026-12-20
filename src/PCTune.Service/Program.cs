using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using PCTune.Core.Health;
using PCTune.Core.Monitoring;
using PCTune.Core.Privileged;
using PCTune.Sensors;
using PCTune.Service;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "PCTune Service");
builder.Logging.AddProvider(new FileLoggerProvider());
builder.Services.AddSingleton<SensorCache>();
builder.Services.AddHostedService<PipeServer>();
var host = builder.Build();

// Modo prueba (solo en consola): "PCTune.Service.exe --prueba 60" se cierra solo a los 60 s.
var testIndex = Array.IndexOf(args, "--prueba");
if (testIndex >= 0 && testIndex + 1 < args.Length && int.TryParse(args[testIndex + 1], out var testSeconds) && testSeconds > 0)
{
    var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
    _ = Task.Delay(TimeSpan.FromSeconds(testSeconds)).ContinueWith(_ => lifetime.StopApplication(), TaskScheduler.Default);
}
host.Run();

/// <summary>Lecturas de sensores compartidas entre clientes (como mucho una lectura real cada 500 ms).</summary>
internal sealed class SensorCache(ILogger<SensorCache> logger) : IDisposable
{
    private readonly Lazy<LhmSensorSource> _source = new(() =>
    {
        var source = new LhmSensorSource();
        // Diagnóstico de LibreHardwareMonitor (drivers y chips detectados) junto al registro del servicio.
        try
        {
            Directory.CreateDirectory(FileLoggerProvider.Directory);
            File.WriteAllText(Path.Combine(FileLoggerProvider.Directory, "lhm-report.txt"), source.DiagnosticReport());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        logger.LogInformation("Sensores iniciados.");
        return source;
    });
    private readonly object _lock = new();
    private SensorReading? _last;

    public SensorReading Read()
    {
        lock (_lock)
        {
            if (_last is null || DateTimeOffset.Now - _last.Time > TimeSpan.FromMilliseconds(500))
                _last = _source.Value.Read() with { Source = "Servicio PCTune (todos los sensores)" };
            return _last;
        }
    }

    public void Dispose()
    {
        if (_source.IsValueCreated) _source.Value.Dispose();
    }
}

/// <summary>
/// Named pipe local. Solo acepta comandos de la lista cerrada (<see cref="SensorPipe.AllowedCommands"/>;
/// las acciones de <see cref="PrivilegedAction"/> se añadirán en la etapa 5). Rechaza todo lo demás
/// y no acepta conexiones por red.
/// </summary>
internal sealed class PipeServer(SensorCache sensors, ILogger<PipeServer> logger) : BackgroundService
{
    private const int MaxClients = 8;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        logger.LogInformation("PCTune Service escuchando en \\\\.\\pipe\\{Pipe}. Comandos: {Commands}",
            SensorPipe.PipeName, string.Join(", ", SensorPipe.AllowedCommands));

        while (!ct.IsCancellationRequested)
        {
            var server = NamedPipeServerStreamAcl.Create(SensorPipe.PipeName, PipeDirection.InOut, MaxClients,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, Security());
            try
            {
                await server.WaitForConnectionAsync(ct);
            }
            catch (OperationCanceledException)
            {
                await server.DisposeAsync();
                break;
            }
            _ = Task.Run(async () =>
            {
                try { await HandleAsync(server, ct); }
                catch (Exception e) { logger.LogError(e, "Error atendiendo a un cliente."); }
            }, ct);
        }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe;
        using var reader = new StreamReader(pipe);
        await using var writer = new StreamWriter(pipe) { AutoFlush = true };
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null) break;
                line = line.Trim();
                if (line.Length > SensorPipe.MaxRequestLength || !SensorPipe.AllowedCommands.Contains(line))
                {
                    logger.LogWarning("Comando rechazado (no está en la lista cerrada).");
                    await writer.WriteLineAsync("{\"error\":\"comando no permitido\"}");
                    continue;
                }
                var json = line == SensorPipe.HealthCommand
                    ? JsonSerializer.Serialize(DiskHealthReader.Full(), SensorPipe.Json)
                    : JsonSerializer.Serialize(sensors.Read(), SensorPipe.Json);
                await writer.WriteLineAsync(json);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // cliente desconectado
        }
    }

    /// <summary>Usuarios autenticados de este equipo pueden leer/escribir; nada por red.</summary>
    private static PipeSecurity Security()
    {
        var s = new PipeSecurity();
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        s.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return s;
    }
}
