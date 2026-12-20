# Arquitectura

## Por qué WPF

WPF funciona igual en Windows 10 y 11 sin depender del runtime de Windows App SDK ni de empaquetado MSIX, y es maduro para tablas, gráficas y herramientas de sistema. Con .NET 9 o posterior admite el tema Fluent (`ThemeMode="System"`), que sigue el modo claro u oscuro de Windows.

## Componentes

```
┌──────────────────────┐      named pipe (etapa 5)    ┌────────────────────────┐
│ PCTune.App (WPF)     │ ───────────────────────────▶ │ PCTune.Service         │
│ asInvoker, sin admin │    solo PrivilegedAction     │ LocalSystem, lista     │
└─────────┬────────────┘                              │ cerrada + registro de  │
          │                                           │ cambios (deshacer)     │
          ▼                                           └────────────────────────┘
┌──────────────────────┐
│ PCTune.Core          │  escaneo (WMI, registro, APIs Win32), análisis, informes
└──────────────────────┘
          ▲
┌─────────┴────────────┐
│ PCTune.Cli           │  mismo núcleo, salida en texto o JSON
└──────────────────────┘
```

- **PCTune.Core** solo lee. Cada sección del escaneo es independiente: si una falla, se anota en `HardwareReport.Issues` y el resto continúa.
- **PCTune.Service** ejecutará únicamente valores del enum `PrivilegedAction`. Cualquier otra petición se rechaza. Nunca escribe en la BIOS, ni hace overclock ni cambia voltajes.
- **Deshacer** (etapa 5): cada acción guarda su estado previo y su inversa en un registro local, y antes de aplicar se crea un punto de restauración.

## Fuentes de datos del escáner (etapa 1, todas sin privilegios)

| Dato | Fuente |
|------|--------|
| CPU | `Win32_Processor` |
| GPU | `Win32_VideoController`; VRAM de 64 bits desde `HardwareInformation.qwMemorySize` en el registro |
| Placa y BIOS | `Win32_BaseBoard`, `Win32_BIOS` |
| RAM | `Win32_PhysicalMemory`, `Win32_PhysicalMemoryArray` (tipo según el código SMBIOS) |
| Discos | `MSFT_PhysicalDisk` (con `Win32_DiskDrive` como alternativa) |
| UEFI/Legacy | `GetFirmwareType` (kernel32) |
| Secure Boot | `HKLM\SYSTEM\CurrentControlSet\Control\SecureBoot\State` |
| TPM | `Tbsi_GetDeviceInfo` (tbs.dll); `Win32_Tpm` requiere administrador |
| Virtualización | `Win32_Processor.VirtualizationFirmwareEnabled`, `Win32_ComputerSystem.HypervisorPresent` |
| Drivers | `Win32_PnPSignedDriver` |
| Dispositivos con error | `Win32_PnPEntity.ConfigManagerErrorCode` |

Nota: con un hipervisor activo (Hyper-V, VBS o WSL2), Windows informa `VirtualizationFirmwareEnabled = false` aunque la virtualización esté activada. PCTune lo interpreta como "Activada (hipervisor en ejecución)".

## Datos en JSON

`/data` contiene la configuración editable sin tocar el código: perfiles, ajustes por fabricante de placa y la base de datos de chipsets. Ver [data/README.md](../data/README.md).
