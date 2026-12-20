using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PCTune.Core.Stress;

/// <summary>Una carga de trabajo que el vigilante (<see cref="StressRunner"/>) controla y puede cortar.</summary>
public interface IStressWorkload
{
    string Name { get; }
    StressKind Kind { get; }
    /// <summary>Se ejecuta hasta que se cancela (o hasta que termina por sí misma).</summary>
    Task RunAsync(CancellationToken ct);
    int Errors { get; }
    List<string> ErrorDetails { get; }
    Dictionary<string, double> Scores { get; }
    Dictionary<string, string> ScoreUnits { get; }
    /// <summary>true si el resultado de errores es fiable (prueba integrada o herramienta cuyo informe se lee).</summary>
    bool ReportsErrors { get; }
}

/// <summary>
/// Estrés de CPU integrado: multiplica matrices (con instrucciones SIMD) en todos los hilos y compara cada
/// resultado con uno de referencia. Un resultado distinto es un error de cálculo: síntoma de inestabilidad
/// (XMP/EXPO, undervolt, overclock o temperatura).
/// </summary>
public sealed class CpuStressWorkload(int threads = 0, bool benchmark = false, TimeSpan? singleThreadPart = null) : IStressWorkload
{
    private const int N = 128;
    private readonly double[] _a = Matrix(1), _bT = Transposed(Matrix(2));
    private double _expected;
    private long _iterations;
    private int _errors;

    public string Name => benchmark ? "Benchmark de CPU (PCTune)" : "Estrés de CPU (PCTune)";
    public StressKind Kind => StressKind.Cpu;
    public int Errors => _errors;
    public List<string> ErrorDetails { get; } = [];
    public Dictionary<string, double> Scores { get; } = [];
    public Dictionary<string, string> ScoreUnits { get; } = [];
    public bool ReportsErrors => true;
    public long Iterations => Interlocked.Read(ref _iterations);

    public async Task RunAsync(CancellationToken ct)
    {
        _expected = Checksum(new double[N * N]);
        int count = threads > 0 ? threads : Environment.ProcessorCount;

        if (benchmark && singleThreadPart is { } st)
        {
            var single = await Measure(1, st, ct);
            Scores["CPU un núcleo"] = Math.Round(single, 1);
            ScoreUnits["CPU un núcleo"] = "matrices/s";
        }

        var sw = Stopwatch.StartNew();
        Interlocked.Exchange(ref _iterations, 0);
        var workers = Enumerable.Range(0, count).Select(_ => Task.Factory.StartNew(() => Loop(ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try { await Task.WhenAll(workers); }
        catch (OperationCanceledException) { }
        if (benchmark && sw.Elapsed.TotalSeconds > 1)
        {
            Scores["CPU multinúcleo"] = Math.Round(Iterations / sw.Elapsed.TotalSeconds, 1);
            ScoreUnits["CPU multinúcleo"] = "matrices/s";
        }
    }

    private async Task<double> Measure(int threadCount, TimeSpan duration, CancellationToken outer)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        cts.CancelAfter(duration);
        Interlocked.Exchange(ref _iterations, 0);
        var sw = Stopwatch.StartNew();
        var workers = Enumerable.Range(0, threadCount).Select(_ => Task.Factory.StartNew(() => Loop(cts.Token), cts.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try { await Task.WhenAll(workers); }
        catch (OperationCanceledException) { }
        outer.ThrowIfCancellationRequested();
        return Iterations / sw.Elapsed.TotalSeconds;
    }

    private void Loop(CancellationToken ct)
    {
        var c = new double[N * N];
        while (!ct.IsCancellationRequested)
        {
            var sum = Checksum(c);
            if (sum != _expected)
            {
                var n = Interlocked.Increment(ref _errors);
                if (n <= 20) lock (ErrorDetails) ErrorDetails.Add($"{DateTime.Now:HH:mm:ss} Error de cálculo en el hilo {Environment.CurrentManagedThreadId}: {sum:R} ≠ {_expected:R}");
            }
            Interlocked.Increment(ref _iterations);
        }
    }

    /// <summary>C = A·B y suma de C. Mismo código y mismos datos: el resultado debe ser idéntico siempre.</summary>
    private double Checksum(double[] c)
    {
        var vs = Vector<double>.Count;
        for (int i = 0; i < N; i++)
            for (int j = 0; j < N; j++)
            {
                var acc = Vector<double>.Zero;
                var row = _a.AsSpan(i * N, N);
                var col = _bT.AsSpan(j * N, N);
                int k = 0;
                for (; k <= N - vs; k += vs) acc += new Vector<double>(row[k..]) * new Vector<double>(col[k..]);
                double s = Vector.Sum(acc);
                for (; k < N; k++) s += row[k] * col[k];
                c[i * N + j] = s;
            }
        double total = 0;
        foreach (var v in c) total += v;
        return total;
    }

    private static double[] Matrix(int seed)
    {
        var rnd = new Random(seed);
        return Enumerable.Range(0, N * N).Select(_ => rnd.NextDouble() * 2 - 1).ToArray();
    }

    private static double[] Transposed(double[] m)
    {
        var t = new double[N * N];
        for (int i = 0; i < N; i++)
            for (int j = 0; j < N; j++) t[j * N + i] = m[i * N + j];
        return t;
    }
}

/// <summary>
/// Benchmark de disco integrado: escritura y lectura secuencial sin caché de Windows y lectura aleatoria 4K,
/// sobre un archivo temporal en la carpeta que elige el usuario (se borra al terminar).
/// </summary>
public sealed class DiskBenchmarkWorkload(string folder, long sizeBytes = 1L << 30) : IStressWorkload
{
    private const int Block = 1 << 20;
    private const int Small = 4096;
    private const FileOptions NoBuffering = (FileOptions)0x20000000;

    public string Name => $"Benchmark de disco (PCTune) en {folder}";
    public StressKind Kind => StressKind.Disk;
    public int Errors { get; private set; }
    public List<string> ErrorDetails { get; } = [];
    public Dictionary<string, double> Scores { get; } = [];
    public Dictionary<string, string> ScoreUnits { get; } = [];
    public bool ReportsErrors => true;

    public Task RunAsync(CancellationToken ct) => Task.Run(() => Run(ct), ct);

    private unsafe void Run(CancellationToken ct)
    {
        var path = Path.Combine(folder, $"pctune-benchmark-{Guid.NewGuid():N}.tmp");
        var buffer = (byte*)NativeMemory.AlignedAlloc(Block, Small);
        try
        {
            new Random(42).NextBytes(new Span<byte>(buffer, Block));
            var blocks = sizeBytes / Block;

            using (var h = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, FileOptions.WriteThrough | NoBuffering, sizeBytes))
            {
                var sw = Stopwatch.StartNew();
                for (long i = 0; i < blocks; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    RandomAccess.Write(h, new ReadOnlySpan<byte>(buffer, Block), i * Block);
                }
                Score("Escritura secuencial", sizeBytes / 1e6 / sw.Elapsed.TotalSeconds, "MB/s");
            }

            using (var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None, NoBuffering))
            {
                var sw = Stopwatch.StartNew();
                for (long i = 0; i < blocks; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (RandomAccess.Read(h, new Span<byte>(buffer, Block), i * Block) != Block)
                    {
                        Errors++;
                        ErrorDetails.Add($"Lectura incompleta en el bloque {i}.");
                    }
                }
                Score("Lectura secuencial", sizeBytes / 1e6 / sw.Elapsed.TotalSeconds, "MB/s");

                var rnd = new Random(7);
                long ops = 0;
                sw.Restart();
                while (sw.Elapsed < TimeSpan.FromSeconds(10))
                {
                    ct.ThrowIfCancellationRequested();
                    var offset = rnd.NextInt64(sizeBytes / Small) * Small;
                    RandomAccess.Read(h, new Span<byte>(buffer, Small), offset);
                    ops++;
                }
                Score("Lectura aleatoria 4K", ops / sw.Elapsed.TotalSeconds, "IOPS");
            }
        }
        catch (IOException e)
        {
            Errors++;
            ErrorDetails.Add("Error de entrada/salida: " + e.Message);
        }
        finally
        {
            NativeMemory.AlignedFree(buffer);
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    private void Score(string name, double value, string unit)
    {
        Scores[name] = Math.Round(value, 1);
        ScoreUnits[name] = unit;
    }
}

/// <summary>
/// Herramienta externa (Prime95, FurMark…). Se ejecuta dentro de un Job Object para poder terminarla con todos
/// sus procesos. Si la herramienta deja un informe que PCTune sabe leer, se cuentan sus errores.
/// </summary>
public sealed partial class ExternalToolWorkload(StressTool tool, string exePath, TimeSpan duration) : IStressWorkload
{
    private long _resultsOffset;
    private readonly List<double> _fps = [];

    public string Name => tool.Name;
    public StressKind Kind => tool.Kind;
    public int Errors { get; private set; }
    public List<string> ErrorDetails { get; } = [];
    public Dictionary<string, double> Scores { get; } = [];
    public Dictionary<string, string> ScoreUnits { get; } = [];
    public bool ReportsErrors => tool.Results == "prime95";
    public bool ExitedEarly { get; private set; }

    public async Task RunAsync(CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(exePath)!;
        var results = Path.Combine(dir, "results.txt");
        if (tool.Results == "prime95" && File.Exists(results)) _resultsOffset = new FileInfo(results).Length;

        var args = tool.Args.Replace("{seconds}", ((int)duration.TotalSeconds).ToString(CultureInfo.InvariantCulture));
        var psi = new ProcessStartInfo(exePath, args) { WorkingDirectory = dir, UseShellExecute = false };
        if (tool.Results == "furmark")
        {
            psi.RedirectStandardOutput = true;
            psi.CreateNoWindow = false;
        }

        using var job = new ProcessJob();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"No se pudo iniciar {tool.Name}.");
        job.Add(p);
        if (psi.RedirectStandardOutput)
        {
            p.OutputDataReceived += (_, e) => { if (ParseFps(e.Data) is { } fps) lock (_fps) _fps.Add(fps); };
            p.BeginOutputReadLine();
        }

        var sw = Stopwatch.StartNew();
        try
        {
            await p.WaitForExitAsync(ct);
            ExitedEarly = sw.Elapsed < duration - TimeSpan.FromSeconds(15);
        }
        catch (OperationCanceledException)
        {
            job.Terminate();
        }
        finally
        {
            if (tool.Results == "prime95") ReadPrime95(results);
            lock (_fps)
                if (_fps.Count > 5)
                {
                    Scores["GPU (FurMark)"] = Math.Round(_fps.Skip(_fps.Count / 5).Average(), 1); // sin los primeros segundos
                    ScoreUnits["GPU (FurMark)"] = "fps";
                }
        }
    }

    /// <summary>Solo las líneas añadidas a results.txt durante esta prueba.</summary>
    private void ReadPrime95(string path)
    {
        if (!File.Exists(path)) return;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (fs.Length < _resultsOffset) _resultsOffset = 0;
        fs.Seek(_resultsOffset, SeekOrigin.Begin);
        using var reader = new StreamReader(fs);
        foreach (var line in reader.ReadToEnd().Split('\n'))
            if (Prime95Error(line))
            {
                Errors++;
                if (ErrorDetails.Count < 20) ErrorDetails.Add("Prime95: " + line.Trim());
            }
    }

    internal static bool Prime95Error(string line) =>
        line.Contains("FATAL ERROR", StringComparison.OrdinalIgnoreCase) || line.Contains("Hardware failure", StringComparison.OrdinalIgnoreCase)
        || line.Contains("ILLEGAL SUMOUT", StringComparison.OrdinalIgnoreCase) || line.Contains("SUM(INPUTS) != SUM(OUTPUTS)", StringComparison.OrdinalIgnoreCase);

    /// <summary>Línea de --print-render-speed de FurMark que contenga un valor de FPS.</summary>
    internal static double? ParseFps(string? line)
    {
        if (line is null) return null;
        var m = FpsRegex().Match(line);
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && v < 100000 ? v : null;
    }

    [GeneratedRegex(@"(?:fps|framerate)\s*[:=]\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex FpsRegex();
}
