# Datos de configuración

Archivos JSON que permiten añadir placas, chipsets y ajustes sin tocar el código.

| Ruta | Contenido | Etapa |
|------|-----------|-------|
| `chipsets.json` | Líneas PCIe de CPU y chipset por plataforma, para estimar de dónde cuelga cada dispositivo | 2 |
| `profiles/*.json` | Cambios de Windows y ajustes de BIOS recomendados por perfil | 5 |
| `boards/*.json` | Nombres y rutas de menú de BIOS por fabricante y modelo de placa | 6 |

Los esquemas se definirán y documentarán aquí cuando se implemente cada etapa.
