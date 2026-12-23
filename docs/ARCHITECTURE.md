# Arquitectura

## Interfaz

Tema oscuro propio con iluminación ambiental morada y cian. Todo lo visual está centralizado:

- `Themes/Palette.xaml`: colores (fondo `#090B12`, paneles `#171B27`, morado `#8B5CF6`, cian `#06D6F0`, estados verde/ámbar/rojo), degradados, tipografía, radios, espaciados, sombras y el acento de los controles Fluent.
- `Themes/Controls.xaml`: tema Fluent oscuro de WPF como base y encima los estilos de PC Tune (botón principal, secundario y fantasma, tarjetas, insignias de estado, interruptores, pestañas tipo píldora, barra lateral, barras de medida, tablas).
- `App.xaml`: conversores y plantillas compartidas (grupos de datos, cambios de un plan, historial con «Deshacer»).
- `Views/`: una vista (UserControl) por apartado. La lógica sigue en los ViewModels y en `PCTune.Core`.
- `Services/`: ajustes de la interfaz (`ajustes.json`), animaciones moderadas (`Motion`: se desactivan si el usuario o Windows reducen las animaciones), rejillas adaptables al ancho (`Responsive`) y lecturas de uso con los contadores de Windows (`SystemMetrics`, PDH; sin dependencias nuevas).
- Ventana con barra de título propia (`WindowChrome`: conserva arrastrar, Snap y redimensionar), esquinas redondeadas y marco oscuro en Windows 11.
- Barra lateral con 11 apartados en tres grupos: General (Inicio, Hardware, Rendimiento, Temperaturas), Optimización (Perfiles, Optimizaciones, Pruebas) y Sistema (Salud, Conexiones, Drivers y periféricos, Configuración).
- Pantalla de carga: la barra avanza por pasos reales de la inicialización (ajustes, interfaz, sensores, análisis); no simula porcentajes.
- Optimizaciones: cada tarjeta separa el estado detectado en Windows (se lee al abrir el apartado) del cambio solicitado con el interruptor. Estados: activado, desactivado, cambio pendiente, pendiente de reinicio (cambio registrado después del último arranque), error y no disponible.
- Temperaturas: Normal, Elevada (a 10-15 °C del aviso) y Alta (desde el aviso), con el umbral de cada sensor según `data/alerts.json`.
- Logotipo: la P con velocímetro del concepto de marca (`docs/logo-concepto.webp`), recortada con su transparencia en `Assets/logo.png` y `Assets/pctune.ico`.
- Las gráficas mantienen la paleta categórica validada para daltonismo sobre la superficie de las tarjetas.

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

## Monitor de temperaturas (etapa 3)

```
PCTune.App ──(pipe "PCTune.Service.v1": "sensors")──▶ PCTune.Service ──▶ LibreHardwareMonitor + PawnIO
     │  si el servicio no responde
     └──────────────▶ LibreHardwareMonitor en proceso, sin privilegios (GPU y poco más)
```

- **Named pipe**: solo usuarios autenticados de este equipo; acceso por red denegado. Cada línea es un comando; el servicio solo acepta los de su lista cerrada (`SensorPipe.AllowedCommands`, ahora únicamente `sensors`, de solo lectura). Las peticiones de más de 64 caracteres se rechazan.
- **Instalación del servicio**: `scripts/instalar-servicio.ps1` lo copia a `%ProgramFiles%\PCTune\Service`. Si el ejecutable estuviera en una carpeta del usuario, cualquiera podría sustituirlo y obtener privilegios.
- **PawnIO**: LibreHardwareMonitor 0.9.6 lo necesita para la CPU y el chip Super I/O de la placa. PCTune no lo instala por su cuenta: avisa y enlaza a la fuente oficial.
- **Histórico**: en memoria (1 h a 1 lectura/s) y en disco (`%LOCALAPPDATA%\PCTune\historial`, un CSV al día cada 10 s, 30 días).
- **Alertas**: `data/alerts.json`. Para avisar, la temperatura tiene que mantenerse `sustainSeconds` sobre el umbral; para dar la alerta por terminada, tiene que bajar `hysteresis` grados por debajo del umbral de aviso.
- **Throttling** (sin privilegios):
  - CPU: contador `Processor Information\% Performance Limit` de Windows. Por debajo de 100 % con la CPU a 85 °C o más se considera térmico; si no, límite de potencia.
  - GPU NVIDIA: `clocks_event_reasons` de nvidia-smi, en un proceso de larga duración metido en un Job Object para que no quede huérfano.
- **Gráficas** (`Controls/LineChart`): un solo eje Y, como máximo 4 series por gráfica, colores de la paleta validada para daltonismo en orden fijo por sensor, leyenda y etiqueta directa al final de cada línea, umbral con color de estado y texto, cruz con tooltip, y la tabla de sensores como vista alternativa. Los ventiladores (RPM) van en una gráfica aparte, nunca en un segundo eje.

## Salud (etapa 4)

| Dato | Fuente | Privilegios |
|------|--------|-------------|
| Estado general del disco | `MSFT_PhysicalDisk.HealthStatus` | No |
| SMART SATA (5, 9, 187, 194, 197, 198, 199) y predicción de fallo | `MSStorageDriver_ATAPISmartData` / `FailurePredictStatus` | Sí (servicio) |
| NVMe: desgaste, reserva, horas, apagados bruscos, errores de medio, TB escritos, aviso crítico | Log page 0x02 vía `IOCTL_STORAGE_QUERY_PROPERTY` | Sí (servicio) |
| Contadores de fiabilidad | `MSFT_StorageReliabilityCounter` | Sí (servicio) |
| Batería | `IOCTL_BATTERY_QUERY_INFORMATION` | No |
| WHEA, apagados inesperados, BSOD, TDR de GPU, errores de disco/NTFS/NVMe | Registro System según `data/events.json` | No |

El servicio responde al comando de solo lectura `health`. Sin servicio, la app muestra el estado general de Windows y explica por qué faltan los datos SMART. Los errores CRC SATA de la pestaña PCIe/USB también se obtienen por el servicio.

## Perfiles y deshacer (etapa 5)

```
App ── vista previa (ProfilePlanner, solo lectura) ── el usuario confirma
 │
 ├─▶ Servicio "restorepoint" ─ punto de restauración, o marca "sin punto" si el usuario lo elige
 ├─▶ Servicio "apply"        ─ ajustes del sistema (registro en %ProgramData%\PCTune\cambios.json)
 └─▶ App                     ─ ajustes del usuario (HKCU; registro en %LOCALAPPDATA%\PCTune\cambios.json)
Deshacer: los cambios de la operación en orden inverso, con el valor anterior exacto ("no existía" se borra).
```

- **Lista cerrada** (`TweakId`): plan de energía, HAGS, inicio rápido, suspensión e hibernación con corriente (servicio); modo de juego y GPU de alto rendimiento para OBS (usuario). Cada ajuste solo acepta sus objetivos permitidos.
- **Lo que NO automatiza PCTune**: Integridad de memoria y Plataforma de máquina virtual. Desactivarlas reduce la seguridad y rompe WSL2/Docker o Vanguard, así que se ofrecen como cambios guiados con aviso: PCTune abre la ventana de Windows y el usuario decide.
- **El servicio**:
  - Solo atiende peticiones de cuentas administradoras. Lee el token del proceso cliente a partir del PID que da Windows, sin suplantarlo.
  - Para deshacer usa únicamente los valores de su propio registro, nunca los que envía el cliente.
  - Su carpeta de datos tiene permisos propios: solo SYSTEM y Administradores escriben en ella.
- **Punto de restauración**: activado por defecto. Windows limita los puntos a uno cada 24 h; el servicio levanta ese límite solo durante la creación y lo deja como estaba. Si falla, el usuario elige entre seguir sin él (queda anotado), activar la protección del sistema él mismo o cancelar.
- **BIOS**: el perfil solo enumera los ajustes recomendados, filtrados por plataforma (por ejemplo, el perfil Intel Default Settings solo aparece en Intel de 13.ª/14.ª generación y CPPC solo en AMD). La guía en PDF llega en la etapa 6.

## Guía de BIOS (etapa 6)

- `BiosStatusDetector` decide qué ajustes ya están bien con lo que Windows deja ver (siempre como estimación):
  - XMP: velocidad configurada frente a la del número de pieza del kit.
  - Resizable BAR y Above 4G: tamaño de BAR1 según nvidia-smi.
  - CSM: modo de arranque más Secure Boot o ReBAR.
  - Secure Boot, TPM y virtualización: leídos de Windows.
  - AHCI: driver del controlador SATA.
  - Lo que no se puede comprobar aparece como «comprobar».
- `BiosGuideBuilder` ordena los pasos de forma segura: modo de arranque, después lo que depende de él, y XMP al final. Añade avisos según el equipo (por ejemplo, MBR2GPT si arranca en Legacy, o 4 módulos con XMP).
- `PCTune.Pdf` (QuestPDF, licencia Community) genera el PDF:
  - Resumen con casillas.
  - Cómo entrar en la BIOS, con el reinicio directo `shutdown /r /fw /t 0`.
  - Un apartado por ajuste: ruta, opción y valor.
  - Página final de advertencias.
  - Usa las fuentes de Windows (Segoe UI).
- La app siempre pregunta dónde guardar el PDF. El reinicio a la BIOS pide confirmación y Windows solicita permiso (UAC); no pasa por el servicio.

## Pruebas de estrés (etapa 7)

- **Vigilante** (`StressRunner`):
  - Lee los sensores cada segundo y corta la prueba si se supera el límite de `data/stress-tools.json`: CPU 95 °C, GPU 90 °C, punto caliente o memoria de la GPU 105 °C, discos 75 °C.
  - Registra las temperaturas máximas y el throttling.
  - Al terminar, cuenta los errores WHEA ocurridos durante la prueba.
  - Sin sensor de temperatura no deja empezar una prueba de CPU, RAM o GPU.
- **Pruebas integradas** (sin instalar nada):
  - Estrés de CPU: multiplicación de matrices SIMD en todos los hilos, comprobando cada resultado; un resultado distinto es un error de cálculo.
  - Benchmark de CPU (un núcleo y multinúcleo).
  - Benchmark de disco sin caché: secuencial y 4K aleatorio, en un archivo temporal dentro de la carpeta que elige el usuario.
- **Herramientas externas**:
  - Se detectan o el usuario las localiza; nunca se descargan solas: se abre la web oficial.
  - Antes de ejecutarlas se comprueba la firma con WinVerifyTrust y, si no es válida, se pide confirmación.
  - Se ejecutan en un Job Object para poder cortarlas con todos sus procesos.
  - Se leen los errores de `results.txt` de Prime95 y los fps de FurMark (`--print-render-speed`).
- **Veredictos**:
  - Estable: sin errores de cálculo ni WHEA.
  - Inestable: con errores de cálculo o WHEA.
  - Cortada por temperatura.
  - Sin cortes: cuando PCTune no puede leer el informe de la herramienta.
- **Benchmark antes/después**: resultados etiquetados («antes» o «después») en `%LOCALAPPDATA%\PCTune\pruebas.json`, comparados por puntuación.

## Drivers y periféricos (etapa 8)

- **Actualizar**: PCTune no descarga drivers.
  - Enlaza a la web oficial según el fabricante de la placa o el Vendor ID del dispositivo (`data/drivers.json`).
  - Consulta Windows Update con Windows Update Agent, sin privilegios. La instalación la hace Windows desde «Actualizaciones opcionales», con drivers firmados por Microsoft.
- **Periféricos** (ajustes reversibles de la lista cerrada):
  - Frecuencia de cada pantalla (`ChangeDisplaySettingsEx`, mantiene la resolución).
  - Aceleración del ratón (registro + `SPI_SETMOUSE`).
  - Salida de audio predeterminada (`IPolicyConfig`, la interfaz del panel de Sonido).
  - Suspensión selectiva de USB (plan de energía; la aplica el servicio).
  - La frecuencia de muestreo es guiada: se muestra la actual y se abre el panel de Sonido.
- **Limpieza del almacén de drivers**:
  - Lee `C:\Windows\INF\oem*.inf`, el nombre original de `HKLM\SYSTEM\DriverDatabase` (o el catálogo del INF) y qué dispositivos, conectados o no, usa cada paquete.
  - Propone: versiones antiguas (se conserva la más reciente), paquetes de dispositivos desconectados hace más de 180 días y paquetes sin uso solo si son de clases de periféricos.
  - Nunca propone paquetes en uso ni clases del sistema. Los de servicios o filtros, como la red de VirtualBox, no se proponen como «sin uso».
  - Lo ejecuta el servicio (`RemoveDriverPackage`):
    1. Vuelve a comprobar el uso.
    2. Exporta una copia con `pnputil /export-driver` a su carpeta protegida.
    3. Borra el paquete sin `/force`.
    4. Registra el cambio. Deshacer reinstala la copia, y solo desde esa carpeta.

## Datos en JSON

`/data` contiene la configuración editable sin tocar el código: perfiles, ajustes por fabricante de placa y la base de datos de chipsets. Ver [data/README.md](../data/README.md).
