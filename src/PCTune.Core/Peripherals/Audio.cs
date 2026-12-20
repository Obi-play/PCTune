using System.Runtime.InteropServices;
using PCTune.Core.Profiles;

namespace PCTune.Core.Peripherals;

public sealed record AudioOutput(string Id, string Name, bool IsDefault, int? SampleRate, int? BitsPerSample, int? Channels);

/// <summary>
/// Salidas de audio (Core Audio / MMDevice). La lectura usa APIs documentadas. Para cambiar la salida
/// predeterminada se usa IPolicyConfig, la interfaz que usa el propio panel de Sonido de Windows.
/// La frecuencia de muestreo se cambia de forma guiada en el panel de Sonido.
/// </summary>
public static class AudioDevices
{
    public static List<AudioOutput> Outputs()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            string? defaultId = null;
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out var def) == 0)
            {
                def.GetId(out defaultId);
                Marshal.ReleaseComObject(def);
            }
            if (enumerator.EnumAudioEndpoints(0, 0x1, out var collection) != 0) return [];
            collection.GetCount(out var count);
            var list = new List<AudioOutput>();
            for (uint i = 0; i < count; i++)
            {
                collection.Item(i, out var device);
                try
                {
                    device.GetId(out var id);
                    device.OpenPropertyStore(0, out var store);
                    var name = ReadString(store, FriendlyName) ?? id;
                    var format = ReadBlob(store, DeviceFormat);
                    int? rate = null, bits = null, channels = null;
                    if (format is { Length: >= 16 })
                    {
                        channels = BitConverter.ToUInt16(format, 2);
                        rate = (int)BitConverter.ToUInt32(format, 4);
                        bits = BitConverter.ToUInt16(format, 14);
                    }
                    list.Add(new AudioOutput(id, name, id == defaultId, rate, bits, channels));
                    Marshal.ReleaseComObject(store);
                }
                finally { Marshal.ReleaseComObject(device); }
            }
            Marshal.ReleaseComObject(collection);
            return list;
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    internal static void SetDefault(string id)
    {
        var policy = (IPolicyConfig)new PolicyConfigCom();
        try
        {
            foreach (var role in new[] { 0, 1, 2 }) // consola, multimedia y comunicaciones
                Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, role));
        }
        finally { Marshal.ReleaseComObject(policy); }
    }

    private static readonly PropertyKey FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    private static readonly PropertyKey DeviceFormat = new(new Guid("f19f064d-082c-4e27-bc73-6882a1bb8e4c"), 0);

    private static string? ReadString(IPropertyStore store, PropertyKey key)
    {
        var k = key;
        if (store.GetValue(ref k, out var pv) != 0) return null;
        try { return pv.vt == 31 ? Marshal.PtrToStringUni(pv.pointer) : null; }
        finally { PropVariantClear(ref pv); }
    }

    private static byte[]? ReadBlob(IPropertyStore store, PropertyKey key)
    {
        var k = key;
        if (store.GetValue(ref k, out var pv) != 0) return null;
        try
        {
            if (pv.vt != 65 || pv.blobSize <= 0) return null; // VT_BLOB
            var data = new byte[pv.blobSize];
            Marshal.Copy(pv.blobData, data, 0, pv.blobSize);
            return data;
        }
        finally { PropVariantClear(ref pv); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid fmtid, int pid)
    {
        public Guid Fmtid = fmtid;
        public int Pid = pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointer;
        [FieldOffset(8)] public int blobSize;
        [FieldOffset(16)] public IntPtr blobData;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pv);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom;

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigCom;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    /// <summary>Solo se usa SetDefaultEndpoint; los métodos anteriores ocupan su lugar en la tabla virtual.</summary>
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        [PreserveSig] int SetEndpointVisibility(IntPtr a, int b);
    }
}

/// <summary>Salida de audio predeterminada. Valor bruto: identificador del dispositivo.</summary>
internal sealed class DefaultAudioTweak : ITweak
{
    public TweakId Id => TweakId.DefaultAudioOutput;
    public TweakScope Scope => TweakScope.User;
    public string Name => "Salida de audio predeterminada";
    public bool RequiresReboot => false;
    public IReadOnlyCollection<string> AllowedTargets => AudioDevices.Outputs().Select(o => o.Id).ToList();

    public string? ReadRaw() => AudioDevices.Outputs().FirstOrDefault(o => o.IsDefault)?.Id;
    public string? ToRaw(string target) => AllowedTargets.Contains(target) ? target : throw new ArgumentException("Dispositivo de audio no encontrado.");
    public bool Matches(string? raw, string target) => raw == target;
    public string Display(string? raw) => AudioDevices.Outputs().FirstOrDefault(o => o.Id == raw)?.Name ?? "Desconocida";
    public string DisplayTarget(string target) => Display(target);
    public string? Unavailable(string target) => AllowedTargets.Contains(target) ? null : "Dispositivo de audio no conectado.";
    public bool IsValidRaw(string? raw) => raw is not null && raw.StartsWith("{0.0.0.", StringComparison.Ordinal) && raw.Length < 200;
    public void WriteRaw(string? raw)
    {
        if (!IsValidRaw(raw)) throw new ArgumentException("Dispositivo no válido.");
        AudioDevices.SetDefault(raw!);
    }
}
