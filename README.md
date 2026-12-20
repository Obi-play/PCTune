# PCTune

Aplicación para Windows 10 y 11 que escanea el hardware del PC, comprueba drivers, aplica perfiles de rendimiento reversibles según el uso y guía paso a paso en los ajustes de BIOS que no se pueden cambiar desde Windows.

> **Estado:** en desarrollo, etapa 2 de 8 (topología PCIe/USB). Versión 0.2.0.

## Principios de seguridad

- PCTune **nunca escribe en la BIOS**: solo lee su estado y guía al usuario.
- Antes de cualquier cambio en Windows: pide permiso, crea un punto de restauración y registra el cambio para deshacerlo con un clic.
- La interfaz se ejecuta **sin privilegios**. Un servicio aparte con permisos de administrador solo ejecuta una lista cerrada de acciones.
- Los drivers se descargan solo de fuentes oficiales y se verifica su firma. Los firmwares de disco y BIOS no se instalan: se enlaza a la herramienta del fabricante.
- Sin overclock ni subidas de voltaje.

## Funciones

| # | Función | Estado |
|---|---------|--------|
| 1 | Escáner de hardware: CPU, GPU, placa y BIOS, RAM, discos, UEFI/Legacy, Secure Boot, TPM, virtualización y drivers | ✅ Hecho |
| 2 | Topología PCIe/USB: enlace actual frente a máximo (también bajo carga), CPU o chipset, USB lentos, errores CRC SATA | ✅ Hecho |
| 3 | Monitor de temperaturas con gráficas, histórico, alertas y detección de throttling | Pendiente |
| 4 | Salud: SMART, desgaste de SSD, batería, errores WHEA y del visor de eventos | Pendiente |
| 5 | Perfiles de uso con deshacer | Pendiente |
| 6 | Guía de BIOS en PDF según perfil y placa | Pendiente |
| 7 | Pruebas de estrés con corte por temperatura y benchmark antes/después | Pendiente |
| 8 | Drivers y periféricos | Pendiente |

Perfiles previstos: Gaming competitivo, Gaming AAA, Streaming, Edición de vídeo/foto, Render 3D, Programación, Oficina, Portátil con batería, Silencioso, Servidor/homelab, IA/ML y Equipo antiguo.

## Requisitos

- Windows 10 (21H2 o posterior) o Windows 11, x64.
- [.NET 10 SDK](https://dotnet.microsoft.com/download) para compilar.

## Compilar y ejecutar

```powershell
dotnet build PCTune.sln
dotnet run --project src/PCTune.App          # interfaz gráfica
dotnet run --project src/PCTune.Cli          # informe en consola
dotnet run --project src/PCTune.Cli -- --json  # informe en JSON
dotnet run --project src/PCTune.Cli -- topologia --carga 30  # enlaces PCIe/USB, midiendo 30 s bajo carga
dotnet run --project src/PCTune.Cli -- pci-raw  # árbol PCI en bruto (para ampliar data/chipsets.json)
dotnet test
```

## Estructura

```
src/
  PCTune.Core/      Núcleo de escaneo y análisis (sin privilegios)
  PCTune.App/       Interfaz WPF (sin privilegios)
  PCTune.Cli/       Herramienta de consola
  PCTune.Service/   Servicio con privilegios (lista cerrada de acciones)
tests/              Pruebas unitarias
data/               JSON de perfiles, placas y chipsets
docs/               Arquitectura y guía de contribución
```

Más detalles en [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) y [docs/CONTRIBUTING.md](docs/CONTRIBUTING.md).

## Licencia

[MIT](LICENSE)
