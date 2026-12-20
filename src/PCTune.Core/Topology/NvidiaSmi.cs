using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace PCTune.Core.Topology;

/// <summary>
/// Lectura en vivo del enlace PCIe de GPUs NVIDIA con nvidia-smi (se instala con el driver en System32).
/// Aporta el dato que Windows no da sin privilegios: la generación máxima del slot (hostmax).
/// </summary>
internal static class NvidiaSmi
{
    public sealed record Gpu(int Bus, int GenCurrent, int? HostMaxGen, int WidthCurrent);

    public static List<Gpu> Query()
    {
        var exe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(exe)) return [];

        var psi = new ProcessStartInfo(exe,
            "--query-gpu=pci.bus_id,pcie.link.gen.current,pcie.link.gen.hostmax,pcie.link.width.current --format=csv,noheader,nounits")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        try
        {
            using var p = Process.Start(psi);
            if (p is null) return [];
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                return [];
            }
            return p.ExitCode == 0 ? Parse(output.Result) : [];
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            return [];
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
