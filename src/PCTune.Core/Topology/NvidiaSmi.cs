using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace PCTune.Core.Topology;

/// <summary>
/// Lectura en vivo del enlace PCIe de GPUs NVIDIA con nvidia-smi (se instala con el driver en System32).
/// Aporta el dato que Windows no da sin privilegios: la generación máxima del slot (hostmax).
/// </summary>
public static class NvidiaSmi
{
    internal sealed record Gpu(int Bus, int GenCurrent, int? HostMaxGen, int WidthCurrent);

    internal static List<Gpu> Query() =>
        Run("--query-gpu=pci.bus_id,pcie.link.gen.current,pcie.link.gen.hostmax,pcie.link.width.current --format=csv,noheader,nounits") is { } csv ? Parse(csv) : [];

    /// <summary>Tamaño total de BAR1 de la primera GPU NVIDIA en MiB (≥ 1024 = Resizable BAR activo), o null.</summary>
    public static int? Bar1TotalMiB() =>
        Run("-q -d MEMORY") is { } text ? ParseBar1(text) : null;

    internal static int? ParseBar1(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"BAR1 Memory Usage\s+Total\s*:\s*(\d+)\s*MiB");
        return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }

    private static string? Run(string args)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(exe)) return null;

        var psi = new ProcessStartInfo(exe, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        try
        {
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                return null;
            }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>Formato: "00000000:29:00.0, 3, 3, 8".</summary>
    internal static List<Gpu> Parse(string csv)
    {
        var list = new List<Gpu>();
        foreach (var line in csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = line.Split(',', StringSplitOptions.TrimEntries);
            if (f.Length < 4) continue;
            var busPart = f[0].Split(':');
            if (busPart.Length < 3 || !int.TryParse(busPart[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var bus)) continue;
            if (!int.TryParse(f[1], out var gen) || !int.TryParse(f[3], out var width)) continue;
            list.Add(new Gpu(bus, gen, int.TryParse(f[2], out var host) ? host : null, width));
        }
        return list;
    }
}
