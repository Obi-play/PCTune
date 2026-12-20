using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace PCTune.Service;

internal static class ServiceSecurity
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>
    /// ¿El proceso cliente del pipe pertenece a una cuenta administradora? Se acepta el grupo aunque esté en
    /// modo "solo denegar" (app sin elevar de un administrador). Un usuario estándar no puede pedir cambios.
    /// El PID lo da Windows (GetNamedPipeClientProcessId), no el cliente, y solo se lee su token: no se suplanta.
    /// </summary>
    public static (bool Ok, string Reason) ClientIsAdministratorAccount(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid))
            return (false, $"no se pudo identificar el proceso cliente (error {Marshal.GetLastWin32Error()})");

        var process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero) return (false, $"no se pudo abrir el proceso {pid} (error {Marshal.GetLastWin32Error()})");
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token))
                return (false, $"no se pudo leer el token del proceso {pid} (error {Marshal.GetLastWin32Error()})");
            try
            {
                return TokenHasGroup(token, Administrators) ? (true, "") : (false, $"el proceso {pid} no es de una cuenta administradora");
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);


    private static bool TokenHasGroup(IntPtr token, SecurityIdentifier sid)
    {
        GetTokenInformation(token, 2 /* TokenGroups */, IntPtr.Zero, 0, out var size);
        if (size == 0) return false;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (!GetTokenInformation(token, 2, buffer, size, out _)) return false;
            var count = Marshal.ReadInt32(buffer);
            var entrySize = Marshal.SizeOf<SidAndAttributes>();
            var first = buffer + IntPtr.Size; // GroupCount (DWORD) alineado al tamaño de puntero
            for (int i = 0; i < count; i++)
            {
                var entry = Marshal.PtrToStructure<SidAndAttributes>(first + i * entrySize);
                if (new SecurityIdentifier(entry.Sid) == sid) return true;
            }
            return false;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>
    /// Carpeta %ProgramData%\PCTune con permisos propios: SYSTEM y administradores control total, usuarios solo
    /// lectura. Así nadie sin privilegios puede plantar un registro de cambios falso que el servicio use para deshacer.
    /// </summary>
    public static void SecureDataDirectory(string path)
    {
        var dir = Directory.CreateDirectory(path);
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.SetOwner(Administrators);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        dir.SetAccessControl(acl);
        // Los archivos existentes pierden sus permisos explícitos y heredan los de la carpeta.
        foreach (var file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            var fs = file.GetAccessControl();
            fs.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
            foreach (FileSystemAccessRule rule in fs.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
                fs.RemoveAccessRuleSpecific(rule);
            fs.SetOwner(Administrators);
            file.SetAccessControl(fs);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, uint length, out uint returnLength);
}
