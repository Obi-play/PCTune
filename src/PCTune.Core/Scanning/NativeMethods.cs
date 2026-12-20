using System.Runtime.InteropServices;
using PCTune.Core.Models;

namespace PCTune.Core.Scanning;

/// <summary>APIs de Windows que funcionan sin privilegios de administrador.</summary>
internal static class NativeMethods
{
    private enum FirmwareType : uint { Unknown = 0, Bios = 1, Uefi = 2 }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFirmwareType(out FirmwareType firmwareType);

    [StructLayout(LayoutKind.Sequential)]
    private struct TpmDeviceInfo
    {
        public uint StructVersion;
        public uint TpmVersion;        // 1 = TPM 1.2, 2 = TPM 2.0
        public uint TpmInterfaceType;
        public uint TpmImpRevision;
    }

    private const uint TbsSuccess = 0;
    private const uint TbsTpmNotFound = 0x8028400F;

    [DllImport("tbs.dll")]
    private static extern uint Tbsi_GetDeviceInfo(uint size, out TpmDeviceInfo info);

    /// <summary>Modo de arranque real (UEFI o Legacy/CSM).</summary>
    public static BootMode GetBootMode()
    {
        try
        {
            if (GetFirmwareType(out var t))
                return t switch { FirmwareType.Uefi => BootMode.Uefi, FirmwareType.Bios => BootMode.Legacy, _ => BootMode.Unknown };
        }
        catch (EntryPointNotFoundException) { }
        return BootMode.Unknown;
    }

    /// <summary>Presencia y versión del TPM mediante TBS (no requiere administrador, a diferencia de Win32_Tpm).</summary>
    public static TpmState GetTpm()
    {
        try
        {
            var rc = Tbsi_GetDeviceInfo((uint)Marshal.SizeOf<TpmDeviceInfo>(), out var info);
            if (rc == TbsTpmNotFound) return new TpmState(false, null);
            if (rc != TbsSuccess) return new TpmState(null, null);
            return new TpmState(true, info.TpmVersion switch { 1 => "1.2", 2 => "2.0", _ => null });
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return new TpmState(null, null);
        }
    }
}
