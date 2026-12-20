namespace PCTune.Service;

/// <summary>
/// Registro mínimo en %ProgramData%\PCTune\logs\service.log (los usuarios pueden leerlo para diagnosticar).
/// Rota a service.old.log al superar 1 MB.
/// </summary>
internal sealed class FileLoggerProvider : ILoggerProvider
{
    public static readonly string Directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PCTune", "logs");

    private readonly object _lock = new();
    private readonly string _path = Path.Combine(Directory, "service.log");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal void Write(string line)
    {
        lock (_lock)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                if (File.Exists(_path) && new FileInfo(_path).Length > 1_000_000)
                    File.Move(_path, Path.Combine(Directory, "service.old.log"), overwrite: true);
                File.AppendAllText(_path, line + Environment.NewLine);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose() { }

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var shortCategory = category[(category.LastIndexOf('.') + 1)..];
            owner.Write($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} [{logLevel}] {shortCategory}: {formatter(state, exception)}" +
                        (exception is null ? "" : Environment.NewLine + exception));
        }
    }
}
