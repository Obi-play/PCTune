# Datos de configuración

Archivos JSON que permiten añadir placas, chipsets y ajustes sin tocar el código. Admiten comentarios `//`.

| Ruta | Contenido | Etapa |
|------|-----------|-------|
| `alerts.json` | Umbrales de alerta de temperatura por componente y sensor | 3 ✅ |
| `events.json` | Eventos del registro System que se resumen en la pestaña Salud (proveedor, IDs, gravedad, recomendación) | 4 ✅ |
| `chipsets.json` | Chipsets, puertos de CPU y GPUs con menos carriles, para estimar de dónde cuelga cada dispositivo | 2 ✅ |
| `profiles.json` | Los 12 perfiles: cambios de Windows (lista cerrada), ajustes de BIOS, comprobaciones y cambios guiados | 5 ✅ |
| `boards/*.json` | Nombres y rutas de menú de BIOS por fabricante y modelo de placa | 6 |

## alerts.json

Se aplica la **primera** regla que encaje, así que van de la más específica a la más general.

```jsonc
{
  "sustainSeconds": 5,   // segundos sobre el umbral antes de avisar (ignora picos)
  "hysteresis": 3,       // grados por debajo del umbral de aviso para dar la alerta por terminada
  "rules": [
    { "component": "Gpu", "sensor": "Hot ?Spot|Memory|Junction", "warning": 95, "critical": 105 },
    { "component": "Storage", "idPattern": "nvme", "warning": 70, "critical": 80 }
  ]
}
```

`component`: `Cpu`, `Gpu`, `Storage`, `Motherboard` o `Memory`. `sensor` e `idPattern` son expresiones regulares opcionales sobre el nombre y el identificador del sensor.

## chipsets.json

```jsonc
{
  "schema": 1,
  "amd": {
    "chipsetSwitchVendors": ["1022"],      // un conmutador PCIe de estos fabricantes = chipset
    "chipsets": [{
      "name": "AMD serie 400 (B450 / X470)",
      "upstreamDeviceIds": ["43C6"],       // Device ID del puerto de subida del chipset
      "downstreamMaxGen": 2,               // generación PCIe de los puertos del chipset
      "cpuSlotsMaxGen": 3,                 // generación de los slots de la CPU en estas placas
      "verified": true                     // false => la app dirá "probablemente"
    }]
  },
  "intel": {
    "cpuRootPorts": [{ "deviceId": "460D", "name": "PEG x16 de la CPU (12.ª gen)", "maxGen": 5, "verified": false }]
  },
  "narrowGpus": [{ "pattern": "RTX 4060( Ti)?\\b", "lanes": 8 }]  // expresión regular sobre el nombre
}
```

### Cómo añadir tu chipset

1. Ejecuta `pctune-cli pci-raw` y busca el puerto `tipo=9` (puerto de subida de conmutador) que cuelga de un puerto raíz.
2. Añade su Device ID en `upstreamDeviceIds` con el nombre del chipset y las generaciones de tu placa (están en el manual).
3. Marca `verified: true` solo si lo has comprobado en un equipo real, y abre un PR.

### Reglas que aplica PCTune

- **AMD:** todos los puertos raíz están en la CPU. Lo que cuelga de un conmutador de AMD es chipset: "Chipset" si está en la base de datos y verificado, "Probablemente chipset" si no.
- **Intel:** un puerto raíz que esté en `cpuRootPorts` es de la CPU; cualquier otro es "probablemente chipset (PCH)".
- **Máximo del slot:** nvidia-smi para GPUs NVIDIA; si no, esta base de datos; si no hay datos, "Desconocido".
