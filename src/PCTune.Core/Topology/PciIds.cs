using System.Text.RegularExpressions;

namespace PCTune.Core.Topology;

/// <summary>Vendor ID y Device ID de un identificador PCI (PCI\VEN_10DE&amp;DEV_2D04&amp;...).</summary>
public sealed partial record PciIds(string Vendor, string Device)
{
    public static PciIds? Parse(string? instanceOrHardwareId)
    {
        if (instanceOrHardwareId is null) return null;
        var m = IdRegex().Match(instanceOrHardwareId);
        return m.Success ? new PciIds(m.Groups[1].Value.ToUpperInvariant(), m.Groups[2].Value.ToUpperInvariant()) : null;
    }

    [GeneratedRegex(@"VEN_([0-9A-Fa-f]{4})&DEV_([0-9A-Fa-f]{4})")]
    private static partial Regex IdRegex();
}
