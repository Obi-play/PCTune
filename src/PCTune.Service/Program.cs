using PCTune.Core.Privileged;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "PCTune Service");
builder.Services.AddHostedService<PrivilegedWorker>();
builder.Build().Run();

/// <summary>
/// Esqueleto del servicio con privilegios. En etapas posteriores escuchará en un named pipe con ACL
/// restringida y solo aceptará valores de <see cref="PrivilegedAction"/>; todo lo demás se rechaza.
/// </summary>
internal sealed class PrivilegedWorker(ILogger<PrivilegedWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var allowed = string.Join(", ", Enum.GetNames<PrivilegedAction>().Where(n => n != nameof(PrivilegedAction.None)));
        logger.LogInformation("PCTune Service iniciado. Acciones permitidas: {Actions}. (Etapa 1: sin ejecución de acciones.)", allowed);
        await Task.Delay(Timeout.Infinite, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
    }
}
