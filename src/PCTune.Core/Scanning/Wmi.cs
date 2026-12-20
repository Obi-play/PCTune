using System.Globalization;
using System.Management;

namespace PCTune.Core.Scanning;

/// <summary>Acceso de solo lectura a WMI con conversiones tolerantes a valores nulos o ausentes.</summary>
internal static class Wmi
{
    public const string Cimv2 = @"root\CIMV2";
    public const string Storage = @"root\Microsoft\Windows\Storage";

    public static List<ManagementBaseObject> Query(string wql, string scope = Cimv2)
    {
        var options = new System.Management.EnumerationOptions
        {
            Timeout = TimeSpan.FromSeconds(60),
            ReturnImmediately = true,
            Rewindable = false,
        };
        using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql), options);
        using var results = searcher.Get();
        var list = new List<ManagementBaseObject>();
        foreach (var item in results)
            list.Add(item);
        return list;
    }

    public static object? Raw(ManagementBaseObject mo, string property)
    {
        try { return mo[property]; }
        catch (ManagementException) { return null; }
    }

    public static string? Str(ManagementBaseObject mo, string property) => Raw(mo, property) switch
    {
        null => null,
        string s => string.IsNullOrWhiteSpace(s) ? null : s.Trim(),
        var o => o.ToString(),
    };

    public static ulong? U64(ManagementBaseObject mo, string p) => Num(mo, p, v => Convert.ToUInt64(v, CultureInfo.InvariantCulture));
    public static uint? U32(ManagementBaseObject mo, string p) => Num(mo, p, v => Convert.ToUInt32(v, CultureInfo.InvariantCulture));
    public static int? I32(ManagementBaseObject mo, string p) => Num(mo, p, v => Convert.ToInt32(v, CultureInfo.InvariantCulture));
    public static ushort? U16(ManagementBaseObject mo, string p) => Num(mo, p, v => Convert.ToUInt16(v, CultureInfo.InvariantCulture));
    public static bool? Bool(ManagementBaseObject mo, string p) => Raw(mo, p) as bool?;
    public static ushort[]? U16Array(ManagementBaseObject mo, string p) => Raw(mo, p) as ushort[];

    public static DateTime? Date(ManagementBaseObject mo, string p)
    {
        var s = Str(mo, p);
        if (s is null) return null;
        try { return ManagementDateTimeConverter.ToDateTime(s); }
        catch (Exception) { return null; }
    }

    private static T? Num<T>(ManagementBaseObject mo, string p, Func<object, T> convert) where T : struct
    {
        var v = Raw(mo, p);
        if (v is null) return null;
        try { return convert(v); }
        catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; }
    }
}
