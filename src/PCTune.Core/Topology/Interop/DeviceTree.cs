using System.Runtime.InteropServices;
using System.Text;

namespace PCTune.Core.Topology.Interop;

/// <summary>Claves de propiedades de dispositivo (devpkey.h). Lectura sin privilegios.</summary>
internal static class DevKeys
{
    private static readonly Guid DeviceFmt = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private static readonly Guid PciFmt = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");

    public static readonly DevPropKey DeviceDesc = new(DeviceFmt, 2);
    public static readonly DevPropKey HardwareIds = new(DeviceFmt, 3);
    public static readonly DevPropKey Class = new(DeviceFmt, 9);
    public static readonly DevPropKey Driver = new(DeviceFmt, 11);
    public static readonly DevPropKey FriendlyName = new(DeviceFmt, 14);
    public static readonly DevPropKey LocationInfo = new(DeviceFmt, 15);
    public static readonly DevPropKey InstanceId = new(new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"), 256);
    public static readonly DevPropKey Parent = new(new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), 8);
    public static readonly DevPropKey BusReportedDeviceDesc = new(new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 4);

    public static readonly DevPropKey PciDeviceType = new(PciFmt, 1);
    public static readonly DevPropKey PciBaseClass = new(PciFmt, 3);
    public static readonly DevPropKey PciSubClass = new(PciFmt, 4);
    public static readonly DevPropKey PciCurrentLinkSpeed = new(PciFmt, 9);
    public static readonly DevPropKey PciCurrentLinkWidth = new(PciFmt, 10);
    public static readonly DevPropKey PciMaxLinkSpeed = new(PciFmt, 11);
    public static readonly DevPropKey PciMaxLinkWidth = new(PciFmt, 12);
}

[StructLayout(LayoutKind.Sequential)]
internal struct DevPropKey(Guid fmtid, uint pid)
{
    public Guid Fmtid = fmtid;
    public uint Pid = pid;
}

/// <summary>Instantánea de un nodo del árbol de dispositivos de Windows.</summary>
internal sealed class DeviceNode
{
    public required string InstanceId { get; init; }
    public string? ParentId { get; init; }
    public string? FriendlyName { get; init; }
    public string? DeviceDesc { get; init; }
    public string? BusReportedName { get; init; }
    public string? Class { get; init; }
    public string? Driver { get; init; }
    public string? LocationInfo { get; init; }
    public IReadOnlyList<string> HardwareIds { get; init; } = [];
    public Dictionary<uint, uint> PciProps { get; } = [];

    public string Name => FriendlyName ?? DeviceDesc ?? BusReportedName ?? InstanceId;
}

/// <summary>Enumeración del árbol de dispositivos con SetupAPI (sin privilegios de administrador).</summary>
internal static class DeviceTree
{
    private const uint DigcfPresent = 0x2, DigcfAllClasses = 0x4, DigcfDeviceInterface = 0x10;
    private const uint DevpropTypeUint32 = 0x7;
    private static readonly IntPtr InvalidHandle = new(-1);

    private static readonly DevPropKey[] PciUintKeys =
    [
        DevKeys.PciDeviceType, DevKeys.PciBaseClass, DevKeys.PciSubClass,
        DevKeys.PciCurrentLinkSpeed, DevKeys.PciCurrentLinkWidth, DevKeys.PciMaxLinkSpeed, DevKeys.PciMaxLinkWidth,
    ];

    /// <summary>Todos los dispositivos presentes de un enumerador ("PCI", "USB"...). Para PCI se leen también las propiedades de enlace.</summary>
    public static List<DeviceNode> Enumerate(string enumerator)
    {
        var set = SetupDiGetClassDevsW(IntPtr.Zero, enumerator, IntPtr.Zero, DigcfPresent | DigcfAllClasses);
        if (set == InvalidHandle) return [];
        try
        {
            var list = new List<DeviceNode>();
            var data = new SpDevinfoData { CbSize = (uint)Marshal.SizeOf<SpDevinfoData>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var node = Read(set, ref data);
                if (node is null) continue;
                if (enumerator.Equals("PCI", StringComparison.OrdinalIgnoreCase))
                    foreach (var key in PciUintKeys)
                        if (GetUInt32(set, ref data, key) is { } v) node.PciProps[key.Pid] = v;
                list.Add(node);
            }
            return list;
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    /// <summary>Dispositivo con su paquete de driver y fechas de conexión (incluidos los no conectados ahora).</summary>
    public sealed record DriverUse(string InstanceId, string Name, string? Class, string? InfPath, bool IsPresent, DateTime? LastArrival, DateTime? LastRemoval);

    private static readonly DevPropKey InfPathKey = new(new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), 5);
    private static readonly DevPropKey IsPresentKey = new(new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 5);
    private static readonly DevPropKey LastArrivalKey = new(new Guid("83da6326-97a6-4088-9453-a1923f573b29"), 102);
    private static readonly DevPropKey LastRemovalKey = new(new Guid("83da6326-97a6-4088-9453-a1923f573b29"), 103);

    /// <summary>Todos los dispositivos que Windows recuerda (también los desconectados), con su INF y fechas.</summary>
    public static List<DriverUse> EnumerateDriverUse()
    {
        var set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DigcfAllClasses); // sin DIGCF_PRESENT
        if (set == InvalidHandle) return [];
        try
        {
            var list = new List<DriverUse>();
            var data = new SpDevinfoData { CbSize = (uint)Marshal.SizeOf<SpDevinfoData>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var node = Read(set, ref data);
                if (node is null) continue;
                var present = GetRaw(set, ref data, IsPresentKey, out _) is { Length: > 0 } p && p[0] != 0;
                list.Add(new DriverUse(node.InstanceId, node.Name, node.Class, GetString(set, ref data, InfPathKey), present,
                    GetFileTime(set, ref data, LastArrivalKey), GetFileTime(set, ref data, LastRemovalKey)));
            }
            return list;
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    private static DateTime? GetFileTime(IntPtr set, ref SpDevinfoData data, DevPropKey key)
    {
        var raw = GetRaw(set, ref data, key, out var type);
        if (raw is not { Length: >= 8 } || type != 0x10) return null; // DEVPROP_TYPE_FILETIME
        var ft = BitConverter.ToInt64(raw, 0);
        return ft > 0 ? DateTime.FromFileTimeUtc(ft).ToLocalTime() : null;
    }

    /// <summary>Rutas de interfaz de un GUID de interfaz (p. ej. concentradores USB) junto al nodo del dispositivo.</summary>
    public static List<(string Path, DeviceNode Node)> EnumerateInterfaces(Guid interfaceGuid)
    {
        var set = SetupDiGetClassDevsW(ref interfaceGuid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == InvalidHandle) return [];
        try
        {
            var result = new List<(string, DeviceNode)>();
            var ifData = new SpDeviceInterfaceData { CbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref interfaceGuid, i, ref ifData); i++)
            {
                var devInfo = new SpDevinfoData { CbSize = (uint)Marshal.SizeOf<SpDevinfoData>() };
                SetupDiGetDeviceInterfaceDetailW(set, ref ifData, IntPtr.Zero, 0, out var required, ref devInfo);
                if (required == 0) continue;
                var buffer = Marshal.AllocHGlobal((int)required);
                try
                {
                    // cbSize de SP_DEVICE_INTERFACE_DETAIL_DATA_W: 8 en x64, 6 en x86.
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref ifData, buffer, required, out _, ref devInfo)) continue;
                    var path = Marshal.PtrToStringUni(buffer + 4);
                    var node = Read(set, ref devInfo);
                    if (path is not null && node is not null) result.Add((path, node));
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            return result;
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    private static DeviceNode? Read(IntPtr set, ref SpDevinfoData data)
    {
        var id = GetString(set, ref data, DevKeys.InstanceId);
        if (id is null) return null;
        return new DeviceNode
        {
            InstanceId = id,
            ParentId = GetString(set, ref data, DevKeys.Parent),
            FriendlyName = GetString(set, ref data, DevKeys.FriendlyName),
            DeviceDesc = GetString(set, ref data, DevKeys.DeviceDesc),
            BusReportedName = GetString(set, ref data, DevKeys.BusReportedDeviceDesc),
            Class = GetString(set, ref data, DevKeys.Class),
            Driver = GetString(set, ref data, DevKeys.Driver),
            LocationInfo = GetString(set, ref data, DevKeys.LocationInfo),
            HardwareIds = GetStringList(set, ref data, DevKeys.HardwareIds),
        };
    }

    private static byte[]? GetRaw(IntPtr set, ref SpDevinfoData data, DevPropKey key, out uint type)
    {
        SetupDiGetDevicePropertyW(set, ref data, ref key, out type, null, 0, out var required, 0);
        if (required == 0) return null;
        var buffer = new byte[required];
        return SetupDiGetDevicePropertyW(set, ref data, ref key, out type, buffer, required, out _, 0) ? buffer : null;
    }

    private static string? GetString(IntPtr set, ref SpDevinfoData data, DevPropKey key)
    {
        var raw = GetRaw(set, ref data, key, out _);
        if (raw is null) return null;
        var s = Encoding.Unicode.GetString(raw).TrimEnd('\0').Trim();
        return s.Length == 0 ? null : s;
    }

    private static List<string> GetStringList(IntPtr set, ref SpDevinfoData data, DevPropKey key)
    {
        var raw = GetRaw(set, ref data, key, out _);
        return raw is null ? [] : Encoding.Unicode.GetString(raw).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private static uint? GetUInt32(IntPtr set, ref SpDevinfoData data, DevPropKey key)
    {
        var raw = GetRaw(set, ref data, key, out var type);
        return raw is { Length: >= 4 } && type == DevpropTypeUint32 ? BitConverter.ToUInt32(raw, 0) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData { public uint CbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData { public uint CbSize; public Guid InterfaceClassGuid; public uint Flags; public IntPtr Reserved; }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SpDevinfoData data);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid interfaceGuid, uint index, ref SpDeviceInterfaceData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SpDeviceInterfaceData data, IntPtr detail, uint size, out uint required, ref SpDevinfoData devInfo);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SpDevinfoData data, ref DevPropKey key, out uint propertyType, byte[]? buffer, uint bufferSize, out uint requiredSize, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
}
