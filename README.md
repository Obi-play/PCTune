# PCTune

Aplicación para Windows 10 y 11 que escanea el hardware del PC, comprueba drivers, aplica perfiles de rendimiento reversibles según el uso y guía paso a paso en los ajustes de BIOS que no se pueden cambiar desde Windows.

> **Estado:** en desarrollo, las 8 funciones previstas están implementadas. Versión 0.8.0.

## Principios de seguridad

- PCTune **nunca escribe en la BIOS**: solo lee su estado y guía al usuario.
- Antes de cualquier cambio en Windows: pide permiso, crea un punto de restauración (recomendado; el usuario puede desactivarlo) y registra el cambio para deshacerlo con un clic.
- La interfaz se ejecuta **sin privilegios**. Un servicio aparte con permisos de administrador solo ejecuta una lista cerrada de acciones.
- Los drivers se descargan solo de fuentes oficiales y se verifica su firma. Los firmwares de disco y BIOS no se instalan: se enlaza a la herramienta del fabricante.
- Sin overclock ni subidas de voltaje.

## Interfaz

Tema oscuro con iluminación ambiental morada y cian, barra lateral agrupada (General, Optimización, Sistema), pantalla de carga con el progreso real del arranque y una tarjeta por optimización con su estado real leído de Windows. Detalles en [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md#interfaz).

## Funciones

| # | Función | Estado |
|---|---------|--------|
| 1 | Escáner de hardware: CPU, GPU, placa y BIOS, RAM, discos, UEFI/Legacy, Secure Boot, TPM, virtualización y drivers | ✅ Hecho |
| 2 | Topología PCIe/USB: enlace actual frente a máximo (también bajo carga), CPU o chipset, USB lentos, errores CRC SATA | ✅ Hecho |
| 3 | Monitor de temperaturas con gráficas, histórico de 30 días, alertas y detección de throttling | ✅ Hecho |
| 4 | Salud: SMART, desgaste de SSD, batería, errores WHEA y del visor de eventos | ✅ Hecho |
| 5 | 12 perfiles de uso: cambios de Windows reversibles con un clic, ajustes de BIOS recomendados, comprobaciones y cambios guiados | ✅ Hecho |
| 6 | Guía de BIOS en PDF: solo los ajustes que faltan según el perfil y la placa (MSI, ASUS, Gigabyte, ASRock o genérica), con casillas, reinicio directo a la BIOS y advertencias | ✅ Hecho |
| 7 | Pruebas de estrés (integrada de CPU, Prime95, y-cruncher, FurMark, TestMem5, MemTest86, CrystalDiskMark, fio) con corte por temperatura, detección de throttling y errores WHEA, resultados guardados y benchmark antes/después | ✅ Hecho |
| 8 | Drivers y periféricos: fuentes oficiales y Windows Update, frecuencia del monitor, aceleración del ratón, salida de audio, suspensión selectiva de USB y limpieza de drivers antiguos o sin uso (con copia y deshacer) | ✅ Hecho |

Perfiles previstos: Gaming competitivo, Gaming AAA, Streaming, Edición de vídeo/foto, Render 3D, Programación, Oficina, Portátil con batería, Silencioso, Servidor/homelab, IA/ML y Equipo antiguo.

## Requisitos

- Windows 10 (21H2 o posterior) o Windows 11, x64.
- [.NET 10 SDK](https://dotnet.microsoft.com/download) para compilar.
- Para la temperatura de CPU y placa: el servicio de PCTune y [PawnIO](https://pawnio.eu) (`winget install namazso.PawnIO`), el driver firmado que usa LibreHardwareMonitor.

## Instalar

```powershell
dotnet publish src/PCTune.App -c Release -r win-x64 --self-contained false -o publish/app
dotnet publish src/PCTune.Service -c Release -o publish/service
.\scripts\instalar-app.ps1        # como administrador: Archivos de programa + menú Inicio + Aplicaciones instaladas
.\scripts\instalar-servicio.ps1   # como administrador: servicio con inicio automático
```

Para quitarlos: `scripts\desinstalar-app.ps1` y `scripts\desinstalar-servicio.ps1`. También se puede desinstalar la app desde Configuración > Aplicaciones. Tus datos (historial de cambios y resultados) se conservan en `%LOCALAPPDATA%\PCTune`.

## Servicio con privilegios

La interfaz nunca pide permisos de administrador. Los sensores que los necesitan los lee `PCTune.Service`, que la app consulta por un named pipe local de solo lectura.

```powershell
dotnet publish src/PCTune.Service -c Release -o publish/service
.\scripts\instalar-servicio.ps1      # como administrador; lo copia a Archivos de programa
.\scripts\desinstalar-servicio.ps1   # para quitarlo
```

Sin el servicio, la app sigue funcionando y muestra los sensores accesibles sin privilegios (GPU, por ejemplo).

## Compilar y ejecutar

```powershell
dotnet build PCTune.sln
dotnet run --project src/PCTune.App          # interfaz gráfica
dotnet run --project src/PCTune.Cli          # informe en consola
dotnet run --project src/PCTune.Cli -- --json  # informe en JSON
dotnet run --project src/PCTune.Cli -- topologia --carga 30  # enlaces PCIe/USB, midiendo 30 s bajo carga
dotnet run --project src/PCTune.Cli -- pci-raw  # árbol PCI en bruto (para ampliar data/chipsets.json)
dotnet run --project src/PCTune.Cli -- sensores --segundos 5  # sensores, throttling y alertas
dotnet run --project src/PCTune.Cli -- salud  # discos (SMART con el servicio), batería y visor de eventos
dotnet run --project src/PCTune.Cli -- perfil gaming-competitivo  # vista previa de un perfil (no cambia nada)
dotnet run --project src/PCTune.Cli -- bios-pdf gaming-competitivo --salida guia.pdf  # guía de BIOS en PDF
dotnet run --project src/PCTune.Cli -- estres --segundos 300  # estrés de CPU integrado con corte por temperatura
dotnet run --project src/PCTune.Cli -- benchmark [--gpu] --etiqueta antes  # benchmark para comparar antes/después
dotnet run --project src/PCTune.Cli -- drivers [--windows-update]  # fuentes oficiales y análisis del almacén de drivers
dotnet run --project src/PCTune.Cli -- perifericos  # pantallas, ratón, USB y salidas de audio
dotnet test
```

## Estructura

```
src/
  PCTune.Core/      Núcleo de escaneo y análisis (sin privilegios)
  PCTune.App/       Interfaz WPF (sin privilegios)
  PCTune.Cli/       Herramienta de consola
  PCTune.Sensors/   Lectura de sensores con LibreHardwareMonitor
  PCTune.Pdf/       Guía de BIOS en PDF con QuestPDF
  PCTune.Service/   Servicio con privilegios (lista cerrada de acciones)
tests/              Pruebas unitarias
data/               JSON de perfiles, placas y chipsets
docs/               Arquitectura y guía de contribución
```

Más detalles en [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) y [docs/CONTRIBUTING.md](docs/CONTRIBUTING.md).

## Licencia

[MIT](LICENSE). Usa [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0) como biblioteca y [QuestPDF](https://www.questpdf.com) (licencia Community) para los PDF.
