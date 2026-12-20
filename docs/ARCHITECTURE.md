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

## Topología PCIe/USB (etapa 2, sin privilegios salvo SMART)

Flujo: **leer → comparar → medir bajo carga → causa probable → recomendación** (`TopologyScanner` + `TopologyAnalyzer`).

| Dato | Fuente |
|------|--------|
| Enlace actual y máximo del dispositivo | `DEVPKEY_PciDevice_CurrentLinkSpeed/Width` y `MaxLinkSpeed/Width` (SetupAPI) |
| Árbol de dispositivos | `DEVPKEY_Device_Parent` |
| Máximo del slot | nvidia-smi (`pcie.link.gen.hostmax`) en NVIDIA; si no, `data/chipsets.json` |
| CPU o chipset | Reglas por plataforma + `data/chipsets.json` ("probablemente" si no hay datos) |
| USB | IOCTLs de concentrador (`IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX(_V2)`, `..._PORT_CONNECTOR_PROPERTIES`) |
| CRC SATA | SMART 199 vía `MSStorageDriver_ATAPISmartData` (requiere administrador; pasará al servicio en la etapa 4) |

Limitaciones conocidas:

- Windows no expone las propiedades de enlace en los puentes (puertos raíz), así que el máximo del slot no se puede leer directamente sin privilegios.
- Algunas GPU anuncian x16 aunque solo tienen 8 carriles cableados (RTX 4060/5060…). `narrowGpus` en `chipsets.json` lo corrige.
- En reposo, las GPU bajan la generación del enlace. La medición bajo carga lee los enlaces cada segundo durante 30 s y se queda con el máximo.
- Un conector USB 3 tiene dos puertos lógicos (USB 2 y SuperSpeed). Para saber si el conector admite USB 3 se usan los puertos "compañeros".

## Datos en JSON

`/data` contiene la configuración editable sin tocar el código: perfiles, ajustes por fabricante de placa y la base de datos de chipsets. Ver [data/README.md](../data/README.md).
