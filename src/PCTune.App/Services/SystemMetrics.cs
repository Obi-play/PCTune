using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCTune.App.Services;

/// <summary>Lectura instantánea del uso del equipo. null = Windows no da ese dato.</summary>
public sealed record UsageSample(double? CpuPercent, double? CpuMHz, double? GpuPercent, ulong RamTotal, ulong RamAvailable)
{
    public ulong RamUsed => RamTotal - RamAvailable;
    public double RamPercent => RamTotal == 0 ? 0 : RamUsed * 100.0 / RamTotal;
}

/// <summary>
/// Uso de CPU, frecuencia, uso de GPU y memoria con los contadores de rendimiento de Windows (PDH), los mismos
/// que usa el Administrador de tareas. No requiere privilegios ni dependencias. Solo lectura.
/// </summary>
public sealed class SystemMetrics : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhFmtNoCap100 = 0x00008000;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    private IntPtr _query;
    private IntPtr _cpuUtility, _cpuPerformance, _cpuBase, _gpu3d;
    private bool _primed;

    public SystemMetrics()
    {
        if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return; }
        _cpuUtility = Add(@"\Processor Information(_Total)\% Processor Utility");
        _cpuPerformance = Add(@"\Processor Information(_Total)\% Processor Performance");
        _cpuBase = Add(@"\Processor Information(_Total)\Processor Frequency");
        _gpu3d = Add(@"\GPU Engine(*engtype_3D)\Utilization Percentage");
    }

    private IntPtr Add(string path) => PdhAddEnglishCounter(_query, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;

    /// <summary>Una muestra (los contadores de porcentaje necesitan dos lecturas: la primera devuelve null).</summary>
    public UsageSample Sample()
    {
        double? cpu = null, mhz = null, gpu = null;
        if (_query != IntPtr.Zero && PdhCollectQueryData(_query) == 0)
        {
            if (_primed)
            {
                cpu = Value(_cpuUtility) is { } u ? Math.Clamp(u, 0, 100) : null;
                if (Value(_cpuPerformance) is { } perf && Value(_cpuBase) is { } baseMHz && baseMHz > 0) mhz = baseMHz * perf / 100.0;
                gpu = Sum(_gpu3d) is { } g ? Math.Clamp(g, 0, 100) : null;
            }
            _primed = true;
        }

        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        GlobalMemoryStatusEx(ref mem);
        return new UsageSample(cpu, mhz, gpu, mem.TotalPhys, mem.AvailPhys);
    }

    private static double? Value(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        return PdhGetFormattedCounterValue(counter, PdhFmtDouble | PdhFmtNoCap100, out _, out var v) == 0 && v.CStatus == 0 ? v.Double : null;
    }

    /// <summary>Suma de todas las instancias de un contador con comodín (p. ej. el motor 3D de cada proceso).</summary>
    private static double? Sum(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        uint size = 0, count = 0;
        var r = PdhGetFormattedCounterArray(counter, PdhFmtDouble, ref size, ref count, IntPtr.Zero);
        if (r != PdhMoreData || size == 0) return count == 0 && r == 0 ? 0 : null;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, PdhFmtDouble, ref size, ref count, buffer) != 0) return null;
            var itemSize = Marshal.SizeOf<FmtItem>();
            double total = 0;
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<FmtItem>(buffer + i * itemSize);
                if (item.Value.CStatus == 0) total += item.Value.Double;
            }
            return total;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) PdhCloseQuery(_query);
        _query = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct FmtValue
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double Double;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FmtItem
    {
        public IntPtr Name;
        public FmtValue Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out FmtValue value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr buffer);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}

public sealed record ProcessUsage(string Name, double CpuPercent, ulong MemoryBytes);

/// <summary>Procesos que más CPU usan entre dos lecturas (los protegidos del sistema se omiten).</summary>
public sealed class ProcessSampler
{
    private Dictionary<int, TimeSpan> _last = [];
    private long _lastTicks;

    /// <summary>
    /// null = esta lectura solo sirve de referencia (la primera, o tras más de 5 s sin leer: el uso quedaría
    /// repartido entre todo ese tiempo y saldría casi a cero).
    /// </summary>
    public List<ProcessUsage>? Top(int count)
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = _lastTicks == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_lastTicks, now);
        var valid = elapsed > TimeSpan.Zero && elapsed <= TimeSpan.FromSeconds(5);
        var current = new Dictionary<int, TimeSpan>();
        var rows = new List<ProcessUsage>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == 0) continue; // Proceso inactivo del sistema
                    var cpu = p.TotalProcessorTime;
                    current[p.Id] = cpu;
                    var percent = elapsed > TimeSpan.Zero && _last.TryGetValue(p.Id, out var before)
                        ? (cpu - before).TotalMilliseconds / elapsed.TotalMilliseconds / Environment.ProcessorCount * 100
                        : 0;
                    rows.Add(new ProcessUsage(p.ProcessName, Math.Max(0, percent), (ulong)p.WorkingSet64));
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        }
        _last = current;
        _lastTicks = now;
        if (!valid) return null;
        // Agrupar por nombre (navegadores y similares abren muchos procesos)
        return rows.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessUsage(g.Key, g.Sum(r => r.CpuPercent), (ulong)g.Sum(r => (long)r.MemoryBytes)))
            .OrderByDescending(r => r.CpuPercent).ThenByDescending(r => r.MemoryBytes)
            .Take(count).ToList();
    }
}
