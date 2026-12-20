# Guía de contribución

## Reglas que no se negocian

1. Nunca escribir en la BIOS ni en firmware.
2. Nada de overclock ni cambios de voltaje.
3. La interfaz y el núcleo no piden privilegios. Una acción nueva que los necesite se añade a `PrivilegedAction`, con su inversa para deshacerla.
4. Todo cambio en Windows: permiso del usuario, punto de restauración (activado por defecto; el usuario puede desmarcarlo) y registro para deshacerlo.
5. Drivers solo de fuentes oficiales y con firma verificada.
6. Toda descarga o archivo que genere PCTune (herramientas, drivers, PDF, informes) pregunta antes al usuario dónde guardarlo (diálogo de guardar o de carpeta). Nunca se guarda en una ruta fija sin preguntar.
7. Si no se puede crear el punto de restauración, no se cambia nada hasta que el usuario elija: continuar sin él (queda anotado en el historial), activar la protección del sistema él mismo (PCTune solo abre la ventana) o cancelar.

## Flujo

- Una rama por cambio y commits pequeños con mensajes claros en español.
- `dotnet build` sin errores y `dotnet test` en verde antes de abrir un PR.
- La lógica que no depende del hardware (mapeos, análisis) va en funciones puras con su test.

## Añadir datos sin tocar el código

- **Placa nueva**: añade sus ajustes en `data/boards/<fabricante>.json`.
- **Chipset nuevo**: añádelo a `data/chipsets.json`.
- **Ajuste de perfil**: edita `data/profiles/<perfil>.json`.

Los esquemas se documentan en [data/README.md](../data/README.md) a medida que se implementa cada etapa.

## Estilo

- C# con `Nullable` activado; textos de usuario en español.
- Si un dato es una estimación, la interfaz debe decirlo (por ejemplo, "probablemente").
