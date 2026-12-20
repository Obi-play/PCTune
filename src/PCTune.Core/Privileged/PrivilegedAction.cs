namespace PCTune.Core.Privileged;

/// <summary>
/// Lista CERRADA de acciones que el servicio con privilegios (PCTune.Service) puede ejecutar.
/// El servicio rechaza cualquier petición que no esté aquí. Nunca incluye escritura en la BIOS,
/// overclock ni cambios de voltaje. Se amplía en la etapa 5 (perfiles + deshacer), y cada acción
/// tendrá su inversa registrada para poder deshacerla.
/// </summary>
public enum PrivilegedAction
{
    None = 0,

    /// <summary>Crear un punto de restauración del sistema antes de cualquier cambio.</summary>
    CreateRestorePoint = 1,
}
