namespace PCTune.Core.Privileged;

/// <summary>
/// Lista CERRADA de acciones que el servicio con privilegios (PCTune.Service) puede ejecutar.
/// El servicio rechaza cualquier otra petición y, para cada ajuste, solo los valores permitidos.
/// Nunca incluye escritura en la BIOS, overclock ni cambios de voltaje. Los cambios delicados para
/// la seguridad (Integridad de memoria, Plataforma de máquina virtual) NO están aquí: los hace el
/// usuario con una guía.
/// </summary>
public enum PrivilegedAction
{
    None = 0,

    /// <summary>Crear un punto de restauración del sistema antes de cualquier cambio.</summary>
    CreateRestorePoint = 1,

    /// <summary>Aplicar un ajuste de ámbito Machine de <see cref="Profiles.TweakId"/> (plan de energía, HAGS,
    /// inicio rápido, suspensión e hibernación con corriente) con un valor de su lista permitida.</summary>
    ApplyTweak = 2,

    /// <summary>Deshacer un cambio usando el valor anterior guardado en el registro del propio servicio.</summary>
    RevertChange = 3,

    /// <summary>Quitar un paquete de driver de terceros que no usa ningún dispositivo conectado. Antes se exporta
    /// una copia para poder restaurarlo. Nunca con /force ni sobre clases del sistema.</summary>
    RemoveDriverPackage = 4,
}
