using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PCTune.Core.Topology.Interop;

namespace PCTune.Core.Topology;

/// <summary>
/// Recorre los concentradores USB (como USBView) y compara la velocidad negociada de cada dispositivo
/// con la que soporta. Usa IOCTLs de usbioctl.h que no requieren administrador.
/// </summary>
internal static class UsbTopology
{
    private static readonly Guid UsbHubInterface = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");

    private const uint IoctlGetNodeInformation = 0x220408;
    private const uint IoctlGetDriverKeyName = 0x220420;
    private const uint IoctlGetConnectionInfoEx = 0x220448;
    private const uint IoctlGetPortConnectorProperties = 0x220458;
    private const uint IoctlGetConnectionInfoExV2 = 0x22045C;

    public static List<UsbPortDevice> Scan(IReadOnlyDictionary<string, (Attachment Attachment, Certainty Certainty)> pciAttachments)
    {
        var usbByDriver = new Dictionary<string, DeviceNode>(StringComparer.OrdinalIgnoreCase);
        var allNodes = new Dictionary<string, DeviceNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in DeviceTree.Enumerate("USB").Concat(DeviceTree.Enumerate("PCI")).Concat(DeviceTree.Enumerate("USB4")))
        {
            allNodes.TryAdd(n.InstanceId, n);
            if (n.Driver is not null) usbByDriver.TryAdd(n.Driver, n);
        }

        var result = new List<UsbPortDevice>();
        foreach (var (path, hubNode) in DeviceTree.EnumerateInterfaces(UsbHubInterface))
        {
            var controller = FindController(hubNode, allNodes);
            var (att, cert) = controller is not null && pciAttachments.TryGetValue(controller.InstanceId, out var a) ? a : (Attachment.Unknown, Certainty.Unknown);

            using var hub = CreateFileW(path, GenericWrite, FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (hub.IsInvalid) continue;

            var ports = PortCount(hub);
            for (int port = 1; port <= ports; port++)
            {
                var info = ConnectionInfo(hub, port);
                if (info is null || !info.Value.Connected) continue;

                var v2 = ConnectionInfoV2(hub, port);
                var connector = ConnectorProperties(hub, port);
                var driverKey = DriverKeyName(hub, port);
                var node = driverKey is not null && usbByDriver.TryGetValue(driverKey, out var dn) ? dn : null;

                var speed = info.Value.Speed switch
                {
                    0 => UsbSpeed.Low,
                    1 => UsbSpeed.Full,
                    2 => UsbSpeed.High,
                    3 => v2 is { } f && (f.Flags & 0x4) != 0 ? UsbSpeed.SuperPlus : UsbSpeed.Super,
                    _ => UsbSpeed.Unknown,
                };

                // Un conector USB 3 tiene dos puertos lógicos (USB 2 y SuperSpeed) emparejados como "compañeros".
                bool? connectorUsb3 = v2 is { } p && (p.Protocols & 0x4) != 0 ? true
                    : connector is { } c && c.CompanionPort > 0 ? true
                    : v2 is not null ? false : null;

                result.Add(new UsbPortDevice(
                    Name: node?.BusReportedName ?? node?.FriendlyName ?? node?.DeviceDesc ?? $"Dispositivo {info.Value.VendorId:X4}:{info.Value.ProductId:X4}",
                    HubName: hubNode.Name,
                    Port: port,
                    Speed: speed,
                    SuperSpeedCapable: v2 is { } s1 && (s1.Flags & 0x2) != 0,
                    SuperSpeedPlusCapable: v2 is { } s2 && (s2.Flags & 0x8) != 0,
                    ConnectorSupportsUsb3: connectorUsb3,
                    IsHub: info.Value.IsHub,
                    UserConnectable: connector is { } uc ? (uc.Properties & 0x1) != 0 : null,
                    Controller: controller?.Name,
                    ControllerAttachment: att,
                    ControllerCertainty: cert,
                    VendorProduct: $"{info.Value.VendorId:X4}:{info.Value.ProductId:X4}"));
            }
        }
        return result;
    }

    private static DeviceNode? FindController(DeviceNode hub, Dictionary<string, DeviceNode> all)
    {
        var cur = hub;
        for (int i = 0; i < 16 && cur.ParentId is { } pid && all.TryGetValue(pid, out var parent); i++)
        {
            if (parent.InstanceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)) return parent;
            cur = parent;
        }
        return hub.InstanceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) ? hub : null;
    }

    private readonly record struct ConnInfo(bool Connected, byte Speed, bool IsHub, ushort VendorId, ushort ProductId);
    private readonly record struct ConnV2(uint Protocols, uint Flags);
    private readonly record struct Connector(uint Properties, ushort CompanionPort);

    private static int PortCount(SafeFileHandle hub)
    {
        // USB_NODE_INFORMATION (pack 1): NodeType(4) + USB_HUB_DESCRIPTOR: bLength, bType, bNumberOfPorts...
        var buf = new byte[128];
        return Ioctl(hub, IoctlGetNodeInformation, buf) ? buf[6] : 0;
    }

    private static ConnInfo? ConnectionInfo(SafeFileHandle hub, int port)
    {
        // USB_NODE_CONNECTION_INFORMATION_EX (pack 1)
        var buf = new byte[512];
        BitConverter.TryWriteBytes(buf.AsSpan(0), (uint)port);
        if (!Ioctl(hub, IoctlGetConnectionInfoEx, buf)) return null;
        return new ConnInfo(
            Connected: BitConverter.ToUInt32(buf, 31) == 1,
            Speed: buf[23],
            IsHub: buf[24] != 0,
            VendorId: BitConverter.ToUInt16(buf, 12),
            ProductId: BitConverter.ToUInt16(buf, 14));
    }

    private static ConnV2? ConnectionInfoV2(SafeFileHandle hub, int port)
    {
        // USB_NODE_CONNECTION_INFORMATION_EX_V2: ConnectionIndex, Length, SupportedUsbProtocols, Flags
        var buf = new byte[16];
        BitConverter.TryWriteBytes(buf.AsSpan(0), (uint)port);
        BitConverter.TryWriteBytes(buf.AsSpan(4), 16u);
        BitConverter.TryWriteBytes(buf.AsSpan(8), 0x7u); // el llamador entiende USB 1.1, 2.0 y 3.x
        if (!Ioctl(hub, IoctlGetConnectionInfoExV2, buf)) return null;
        return new ConnV2(BitConverter.ToUInt32(buf, 8), BitConverter.ToUInt32(buf, 12));
    }

    private static Connector? ConnectorProperties(SafeFileHandle hub, int port)
    {
        // USB_PORT_CONNECTOR_PROPERTIES: ConnectionIndex, ActualLength, UsbPortProperties, CompanionIndex, CompanionPortNumber...
        var buf = new byte[512];
        BitConverter.TryWriteBytes(buf.AsSpan(0), (uint)port);
        if (!Ioctl(hub, IoctlGetPortConnectorProperties, buf)) return null;
        return new Connector(BitConverter.ToUInt32(buf, 8), BitConverter.ToUInt16(buf, 14));
    }

    private static string? DriverKeyName(SafeFileHandle hub, int port)
    {
        // USB_NODE_CONNECTION_DRIVERKEY_NAME: ConnectionIndex, ActualLength, WCHAR DriverKeyName[]
        var buf = new byte[1024];
        BitConverter.TryWriteBytes(buf.AsSpan(0), (uint)port);
        if (!Ioctl(hub, IoctlGetDriverKeyName, buf)) return null;
        var len = (int)BitConverter.ToUInt32(buf, 4);
        if (len <= 8 || len > buf.Length) return null;
        return System.Text.Encoding.Unicode.GetString(buf, 8, len - 8).TrimEnd('\0');
    }

    private static bool Ioctl(SafeFileHandle h, uint code, byte[] buffer) =>
        DeviceIoControl(h, code, buffer, (uint)buffer.Length, buffer, (uint)buffer.Length, out _, IntPtr.Zero);

    private const uint GenericWrite = 0x40000000, FileShareWrite = 0x2, OpenExisting = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] inBuffer, uint inSize, byte[] outBuffer, uint outSize, out uint returned, IntPtr overlapped);
}
