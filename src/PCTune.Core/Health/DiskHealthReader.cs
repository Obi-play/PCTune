using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using PCTune.Core.Models;
using PCTune.Core.Scanning;
using PCTune.Core.Topology;

namespace PCTune.Core.Health;

/// <summary>
/// Lee la salud de los discos: estado general (sin privilegios) y, con privilegios, SMART (SATA),
/// registro de salud NVMe y contadores de fiabilidad de Windows. Todo es solo lectura.
/// Lo usa PCTune.Service (comando "health") y la app cuando se ejecuta elevada.
/// </summary>
public static class DiskHealthReader
{
    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Discos con el estado general de Windows. Sin privilegios.</summary>
    public static List<DiskHealthInfo> Basic() =>
        Wmi.Query("SELECT DeviceId, FriendlyName, Model, SerialNumber, MediaType, BusType, HealthStatus FROM MSFT_PhysicalDisk", Wmi.Storage)
            .Select(d => new DiskHealthInfo
            {
                DeviceId = Wmi.Str(d, "DeviceId") ?? "",
                Name = Wmi.Str(d, "FriendlyName") ?? Wmi.Str(d, "Model") ?? "Disco",
                Serial = Wmi.Str(d, "SerialNumber"),
                Media = HardwareMappers.DiskMediaFromMsft(Wmi.U16(d, "MediaType")),
                Bus = HardwareMappers.DiskBusFromMsft(Wmi.U16(d, "BusType")),
                WindowsHealth = HardwareMappers.DiskHealthFromMsft(Wmi.U16(d, "HealthStatus")),
                Source = "Estado general de Windows",
            })
            .OrderBy(d => int.TryParse(d.DeviceId, out var n) ? n : int.MaxValue)
            .ToList();

    /// <summary>Lectura completa. Requiere privilegios de administrador.</summary>
    public static List<DiskHealthInfo> Full()
    {
        var disks = Basic();
        AddReliabilityCounters(disks);
        AddSataSmart(disks);
        foreach (var d in disks.Where(d => d.Bus == DiskBusType.Nvme))
            AddNvmeHealthLog(d);
        return disks;
    }

    private static void AddReliabilityCounters(List<DiskHealthInfo> disks)
    {
        try
        {
            foreach (var c in Wmi.Query("SELECT DeviceId, Wear, PowerOnHours, Temperature, ReadErrorsUncorrected, WriteErrorsUncorrected FROM MSFT_StorageReliabilityCounter", Wmi.Storage))
            {
                var disk = disks.FirstOrDefault(d => d.DeviceId == Wmi.Str(c, "DeviceId"));
                if (disk is null) continue;
                if (Wmi.U32(c, "Wear") is { } wear && disk.Media == DiskMediaType.Ssd) disk.WearPercent ??= (int)wear;
                disk.PowerOnHours ??= Wmi.U32(c, "PowerOnHours");
                if (Wmi.U32(c, "Temperature") is > 0 and < 150 and var t) disk.TemperatureC ??= (int)t;
                var uncorrected = (Wmi.U64(c, "ReadErrorsUncorrected") ?? 0) + (Wmi.U64(c, "WriteErrorsUncorrected") ?? 0);
                if (uncorrected > 0) disk.Uncorrectable ??= uncorrected;
                disk.Source = "Contadores de fiabilidad de Windows";
            }
        }
        catch (ManagementException) { }
    }

    private static void AddSataSmart(List<DiskHealthInfo> disks)
    {
        var sata = disks.Where(d => d.Bus is DiskBusType.Sata or DiskBusType.Ata).ToList();
        if (sata.Count == 0) return;
        try
        {
            var smart = Wmi.Query("SELECT InstanceName, VendorSpecific FROM MSStorageDriver_ATAPISmartData", @"root\WMI")
                .Select(m => (Instance: Wmi.Str(m, "InstanceName") ?? "", Data: Wmi.Raw(m, "VendorSpecific") as byte[] ?? [])).ToList();
            var predict = Wmi.Query("SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus", @"root\WMI")
                .Select(m => (Instance: Wmi.Str(m, "InstanceName") ?? "", Fail: Wmi.Bool(m, "PredictFailure"))).ToList();

            foreach (var d in sata)
            {
                var data = smart.FirstOrDefault(s => SataCrc.MatchesModel(s.Instance, d.Name)).Data;
                if (data is { Length: > 0 })
                {
                    ulong? A(byte id) => SataCrc.ParseAttribute(data, id);
                    d.Reallocated = A(5);
                    d.PowerOnHours = A(9) is { } h ? h & 0xFFFFFFFF : d.PowerOnHours; // algunos fabricantes usan los bytes altos para minutos
                    d.Uncorrectable = Max(A(187), A(198)) ?? d.Uncorrectable;
                    d.Pending = A(197);
                    d.CrcErrors = A(199);
                    if (A(194) is { } t && (t & 0xFF) is > 0 and < 150) d.TemperatureC = (int)(t & 0xFF);
                    d.Source = "SMART";
                }
                var p = predict.FirstOrDefault(s => SataCrc.MatchesModel(s.Instance, d.Name));
                if (p.Instance is { Length: > 0 }) d.PredictFailure = p.Fail;
            }
        }
        catch (ManagementException) { }
    }

    private static ulong? Max(ulong? a, ulong? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);

    // ---- Registro de salud NVMe (log page 0x02) mediante IOCTL_STORAGE_QUERY_PROPERTY ----

    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const int ProtocolSpecificDataSize = 40;
    private const int HealthLogSize = 512;

    private static void AddNvmeHealthLog(DiskHealthInfo d)
    {
        if (!int.TryParse(d.DeviceId, out var number)) return;
        using var h = CreateFileW($@"\\.\PhysicalDrive{number}", 0xC0000000 /* lectura y escritura */, 0x3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) return;

        var buffer = new byte[8 + ProtocolSpecificDataSize + HealthLogSize];
        Write(buffer, 0, 50);                       // PropertyId = StorageDeviceProtocolSpecificProperty
        Write(buffer, 4, 0);                        // QueryType = PropertyStandardQuery
        Write(buffer, 8 + 0, 3);                    // ProtocolType = NVMe
        Write(buffer, 8 + 4, 2);                    // DataType = NVMeDataTypeLogPage
        Write(buffer, 8 + 8, 2);                    // log page 0x02: SMART / Health Information
        Write(buffer, 8 + 16, ProtocolSpecificDataSize);
        Write(buffer, 8 + 20, HealthLogSize);

        if (!DeviceIoControl(h, IoctlStorageQueryProperty, buffer, (uint)buffer.Length, buffer, (uint)buffer.Length, out _, IntPtr.Zero)) return;
        ApplyNvmeHealthLog(d, buffer.AsSpan(8 + ProtocolSpecificDataSize, HealthLogSize));
    }

    /// <summary>Interpreta el registro de salud NVMe (especificación NVMe, figura "SMART / Health Information").</summary>
    internal static void ApplyNvmeHealthLog(DiskHealthInfo d, ReadOnlySpan<byte> log)
    {
        d.NvmeCriticalWarning = log[0];
        var kelvin = BitConverter.ToUInt16(log[1..3]);
        if (kelvin > 273 && kelvin < 273 + 150) d.TemperatureC = kelvin - 273;
        d.AvailableSparePercent = log[3];
        d.AvailableSpareThreshold = log[4];
        d.WearPercent = log[5];
        var unitsWritten = BitConverter.ToUInt64(log[48..56]);           // unidades de 512 000 bytes
        d.TerabytesWrittenTimes100 = unitsWritten * 512_000UL / 10_000_000_000UL;
        d.PowerOnHours = BitConverter.ToUInt64(log[128..136]);
        d.UnsafeShutdowns = BitConverter.ToUInt64(log[144..152]);
        d.MediaErrors = BitConverter.ToUInt64(log[160..168]);
        d.Source = "Registro de salud NVMe";
    }

    private static void Write(byte[] b, int offset, int value) => BitConverter.TryWriteBytes(b.AsSpan(offset), value);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] inBuffer, uint inSize, byte[] outBuffer, uint outSize, out uint returned, IntPtr overlapped);
}
