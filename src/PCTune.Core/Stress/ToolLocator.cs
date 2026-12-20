using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace PCTune.Core.Stress;

public sealed record SignatureInfo(bool Signed, bool Valid, string? Signer, string Text);

/// <summary>Busca las herramientas instaladas y recuerda las que el usuario localiza a mano.</summary>
public sealed class ToolLocator(string? settingsPath = null)
{
    private readonly string _path = settingsPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCTune", "herramientas.json");

    public string? Find(StressTool tool)
    {
        if (Saved().TryGetValue(tool.Id, out var saved) && File.Exists(saved)) return saved;
        foreach (var pattern in tool.CommonPaths)
        {
            var expanded = Environment.ExpandEnvironmentVariables(pattern);
            var parent = Path.GetDirectoryName(expanded);
            var leaf = Path.GetFileName(expanded);
            if (parent is null || !Directory.Exists(parent)) continue;
            IEnumerable<string> dirs = leaf.Contains('*') ? Directory.EnumerateDirectories(parent, leaf) : [expanded];
            foreach (var dir in dirs.Where(Directory.Exists))
                foreach (var exe in tool.ExeNames)
                {
                    var direct = Path.Combine(dir, exe);
                    if (File.Exists(direct)) return direct;
                    var nested = Directory.EnumerateFiles(dir, exe, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }).FirstOrDefault();
                    if (nested is not null) return nested;
                }
        }
        return null;
    }

    /// <summary>Guarda la ruta que el usuario eligió (solo si el nombre del ejecutable es el esperado).</summary>
    public bool Remember(StressTool tool, string exePath)
    {
        if (!File.Exists(exePath) || !tool.ExeNames.Contains(Path.GetFileName(exePath), StringComparer.OrdinalIgnoreCase)) return false;
        var all = Saved();
        all[tool.Id] = exePath;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(all));
        return true;
    }

    private Dictionary<string, string> Saved()
    {
        try { return File.Exists(_path) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException) { return []; }
    }
}

/// <summary>Comprobación de firma Authenticode con WinVerifyTrust (la misma que usa Windows).</summary>
public static class SignatureVerifier
{
    public static SignatureInfo Check(string file)
    {
        string? signer = null;
        try
        {
#pragma warning disable SYSLIB0057 // la API nueva no expone el firmante de un ejecutable firmado
            using var cert = X509Certificate.CreateFromSignedFile(file);
#pragma warning restore SYSLIB0057
            signer = new X509Certificate2(cert).GetNameInfo(X509NameType.SimpleName, false);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException) { }

        if (signer is null) return new SignatureInfo(false, false, null, "Sin firma digital");
        var valid = WinVerifyTrust(file) == 0;
        return new SignatureInfo(true, valid, signer, valid ? $"Firmado por {signer}" : $"Firma de {signer} NO válida");
    }

    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private static uint WinVerifyTrust(string file)
    {
        var fileInfo = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = file };
        var filePtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(fileInfo, filePtr, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = 2,              // WTD_UI_NONE
                fdwRevocationChecks = 0,     // WTD_REVOKE_NONE (sin conexión a internet)
                dwUnionChoice = 1,           // WTD_CHOICE_FILE
                pFile = filePtr,
                dwStateAction = 0,
                dwProvFlags = 0x00000040,    // WTD_SAFER_FLAG
            };
            var action = GenericVerifyV2;
            return WinVerifyTrustNative(IntPtr.Zero, ref action, ref data);
        }
        finally { Marshal.FreeHGlobal(filePtr); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", EntryPoint = "WinVerifyTrust", CharSet = CharSet.Unicode)]
    private static extern uint WinVerifyTrustNative(IntPtr hwnd, ref Guid action, ref WinTrustData data);
}
