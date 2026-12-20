using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PCTune.Core.Topology.Interop;

namespace PCTune.Core.Health;

/// <summary>
/// Baterías mediante IOCTL_BATTERY_QUERY_INFORMATION (sin privilegios): capacidad de diseño, capacidad
/// a plena carga y ciclos. Un SAI conectado por USB también puede aparecer como batería.
/// </summary>
internal static class BatteryReader
{
    private static readonly Guid BatteryInterface = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
    private const uint IoctlBatteryQueryTag = 0x294040;
    private const uint IoctlBatteryQueryInformation = 0x294044;
    private const uint CapacityRelative = 0x40000000;

    public static List<BatteryInfo> Read()
    {
        var list = new List<BatteryInfo>();
        foreach (var (path, node) in DeviceTree.EnumerateInterfaces(BatteryInterface))
        {
            using var h = CreateFileW(path, 0xC0000000, 0x3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) continue;

            var tagBuffer = new byte[4];
            if (!DeviceIoControl(h, IoctlBatteryQueryTag, tagBuffer, 4, tagBuffer, 4, out _, IntPtr.Zero)) continue;
            var tag = BitConverter.ToUInt32(tagBuffer);
            if (tag == 0) continue; // sin batería en esa ranura

            // BATTERY_QUERY_INFORMATION: BatteryTag, InformationLevel (0 = BatteryInformation), AtRate
            var query = new byte[12];
            BitConverter.TryWriteBytes(query.AsSpan(0), tag);
            var info = new byte[36];
            if (!DeviceIoControl(h, IoctlBatteryQueryInformation, query, 12, info, 36, out _, IntPtr.Zero)) continue;

            var parsed = Parse(node.Name, info);
            if (parsed is not null) list.Add(parsed);
        }
        return list;
    }

    /// <summary>BATTERY_INFORMATION: Capabilities, Technology, Reserved[3], Chemistry[4], Designed, FullCharged, Alert1, Alert2, CriticalBias, CycleCount.</summary>
    internal static BatteryInfo? Parse(string name, byte[] info)
    {
        var capabilities = BitConverter.ToUInt32(info, 0);
        if ((capabilities & CapacityRelative) != 0) return null; // capacidades en unidades relativas: no comparables
        var chemistry = Encoding.ASCII.GetString(info, 8, 4).TrimEnd('\0', ' ');
        var designed = BitConverter.ToUInt32(info, 12);
        var full = BitConverter.ToUInt32(info, 16);
        var cycles = BitConverter.ToUInt32(info, 32);
        if (designed == 0) return null;
        return new BatteryInfo(name, designed, full, cycles > 0 ? cycles : null, chemistry.Length > 0 ? chemistry : null);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] inBuffer, uint inSize, byte[] outBuffer, uint outSize, out uint returned, IntPtr overlapped);
}
