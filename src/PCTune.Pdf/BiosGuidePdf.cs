using System.Globalization;
using PCTune.Core.Bios;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace PCTune.Pdf;

/// <summary>
/// Guía de BIOS imprimible: resumen con casillas, cómo entrar en la BIOS, un apartado por ajuste
/// (ruta de menús, opción, valor) y una página final de advertencias. PCTune no cambia la BIOS: la guía la sigue el usuario.
/// </summary>
public static class BiosGuidePdf
{
    private const string Font = "Segoe UI";
    private static readonly string Accent = "#1757AC";
    private static readonly string Muted = "#666666";
    private static readonly string Line = "#C2C2C2";
    private static readonly string WarnBg = "#FFF4D6";

    static BiosGuidePdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        // Fuentes de Windows (Segoe UI y Consolas): tienen todas las tildes, «→» y «✓».
        QuestPDF.Settings.UseSystemFonts = true;
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        foreach (var file in new[] { "segoeui.ttf", "seguisb.ttf", "segoeuib.ttf", "segoeuii.ttf", "consola.ttf", "seguisym.ttf" })
        {
            var path = Path.Combine(fonts, file);
            if (File.Exists(path))
                using (var stream = File.OpenRead(path)) QuestPDF.Drawing.FontManager.RegisterFontFromStream(stream);
        }
    }

    public static void Generate(BiosGuide guide, string path) => Build(guide).GeneratePdf(path);

    public static byte[] GenerateBytes(BiosGuide guide) => Build(guide).GeneratePdf();

    private static Document Build(BiosGuide g) => Document.Create(doc =>
    {
        doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(1.8f, Unit.Centimetre);
            page.DefaultTextStyle(t => t.FontFamily(Font).FontSize(10).LineHeight(1.3f));

            page.Header().PaddingBottom(8).Row(row =>
            {
                row.RelativeItem().Text(t =>
                {
                    t.Span("PCTune · Guía de BIOS").SemiBold().FontColor(Accent);
                    t.Span($"  —  perfil {g.ProfileName}").FontColor(Muted);
                });
                row.ConstantItem(140).AlignRight().Text(g.Created.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)).FontColor(Muted);
            });

            page.Content().Column(col =>
            {
                col.Spacing(6);
                Summary(col, g);
                col.Item().PageBreak();
                EnterBios(col, g);
                foreach (var (item, index) in g.Todo.Select((x, i) => (x, i)))
                    Setting(col, item, index + 1);
                col.Item().PageBreak();
                Warnings(col, g);
            });

            page.Footer().AlignCenter().Text(t =>
            {
                t.Span("Página ").FontColor(Muted);
                t.CurrentPageNumber().FontColor(Muted);
                t.Span(" de ").FontColor(Muted);
                t.TotalPages().FontColor(Muted);
                t.Span("  ·  PCTune nunca escribe en la BIOS: estos cambios los haces tú.").FontColor(Muted);
            });
        });
    });

    private static void Summary(ColumnDescriptor col, BiosGuide g)
    {
        col.Item().Text($"Guía de BIOS para «{g.ProfileName}»").FontSize(20).SemiBold();
        col.Item().Text(t =>
        {
            t.Line($"Placa base: {g.Board}   ·   BIOS: {g.BiosVersion}");
            t.Line($"Procesador: {g.Cpu}");
            t.Span($"Fabricante en la base de datos de PCTune: {(g.BoardKnown ? g.Vendor.Vendor : "no (se usa la guía genérica)")}");
        });

        if (!g.BoardKnown)
            Note(col, "Tu placa no está en la base de datos de PCTune. Esta guía usa los nombres más habituales; en tu BIOS pueden llamarse de otra forma o estar en otro menú. Consulta el manual de la placa.");
        else
            Note(col, $"Las rutas son orientativas para placas {g.Vendor.Vendor}: los nombres y menús pueden variar según el modelo y la versión de BIOS.");

        col.Item().PaddingTop(10).Text(g.Todo.Count == 0 ? "No falta ningún ajuste de los que se pueden comprobar." : "Ajustes que revisar (márcalos al terminar)")
            .FontSize(14).SemiBold();
        foreach (var (item, i) in g.Todo.Select((x, i) => (x, i)))
        {
            col.Item().Row(row =>
            {
                row.ConstantItem(18).PaddingTop(2).Height(12).Width(12).Border(1).BorderColor("#333333");
                row.RelativeItem().Text(t =>
                {
                    t.Span($"{i + 1}. {item.Name}").SemiBold();
                    t.Span(item.Status == BiosStatus.Missing ? "  — falta" : "  — comprobar").FontColor(item.Status == BiosStatus.Missing ? "#B3261E" : Muted);
                    t.Line("");
                    t.Span(item.Evidence).FontColor(Muted).FontSize(9);
                });
            });
        }

        if (g.Done.Count > 0)
        {
            col.Item().PaddingTop(10).Text("Ya correctos (no hace falta tocarlos)").FontSize(14).SemiBold();
            foreach (var d in g.Done)
                col.Item().Text(t =>
                {
                    t.Span("✓ ").FontColor("#006C10").SemiBold();
                    t.Span(d.Name + ": ").SemiBold();
                    t.Span(d.Evidence).FontColor(Muted);
                });
        }
    }

    private static void EnterBios(ColumnDescriptor col, BiosGuide g)
    {
        col.Item().Text("Cómo entrar en la BIOS").FontSize(16).SemiBold();
        col.Item().Text(t =>
        {
            t.Line("Opción 1 (recomendada): desde PCTune, pestaña Perfiles > «Reiniciar a la BIOS…», o en una terminal de administrador:");
            t.Span("    shutdown /r /fw /t 0").FontFamily("Consolas");
            t.Line("");
            t.Line("El equipo se reinicia y entra directamente en la BIOS. Guarda antes tu trabajo.");
            t.Line($"Opción 2: reinicia y pulsa {g.Vendor.BiosKey}.");
            t.Line($"Modo avanzado: {g.Vendor.AdvancedMode}.");
            t.Line($"Guardar y salir: {g.Vendor.SaveKey}. Antes de guardar, la BIOS muestra la lista de cambios: revísala.");
        });
        Note(col, "Antes de empezar, haz una foto de cada pantalla que vayas a cambiar. Si algo va mal, podrás volver a dejarlo como estaba.");
    }

    private static void Setting(ColumnDescriptor col, GuideItem item, int number)
    {
        col.Item().PaddingTop(12).BorderTop(1).BorderColor(Line).PaddingTop(8).Row(row =>
        {
            row.ConstantItem(18).PaddingTop(4).Height(12).Width(12).Border(1).BorderColor("#333333");
            row.RelativeItem().Text($"{number}. {item.Name}").FontSize(13).SemiBold();
        });
        col.Item().Text(item.Why);
        col.Item().Text(t =>
        {
            t.Span("Estado detectado: ").SemiBold();
            t.Span(item.Evidence).FontColor(Muted);
        });

        if (item.Steps.Count == 0)
        {
            col.Item().Text("No hay pasos en la base de datos para este ajuste: búscalo por su nombre en la BIOS o en el manual.").Italic();
        }
        foreach (var (step, i) in item.Steps.Select((s, i) => (s, i)))
        {
            col.Item().PaddingLeft(10).Text(t =>
            {
                t.Span($"Paso {i + 1}: ").SemiBold();
                t.Span(step.Path.Count > 0 ? string.Join(" → ", step.Path) + " → " : "");
                t.Span(step.Option).SemiBold().FontColor(Accent);
                t.Line("");
                t.Span("Valor: ").FontColor(Muted);
                t.Span(step.Value).SemiBold();
            });
        }
        if (item.Warning is { } w) Note(col, w, warning: true);
    }

    private static void Warnings(ColumnDescriptor col, BiosGuide g)
    {
        col.Item().Text("Advertencias").FontSize(16).SemiBold();
        string[] list =
        [
            "PCTune nunca escribe en la BIOS ni actualiza firmware. Todos los cambios de esta guía los haces tú.",
            "Actualiza la BIOS solo con la herramienta y el archivo oficiales del fabricante de tu placa, con el equipo enchufado y sin cortes de luz.",
            "Si el equipo no arranca tras un cambio, entra de nuevo en la BIOS y deshazlo, o carga los valores por defecto («Load Optimized Defaults»). Si ni siquiera muestra imagen, borra la CMOS con el puente o botón «Clear CMOS» (consulta el manual) y espera; algunas placas tardan varios minutos en entrenar la memoria.",
            "No desactives CSM si Windows está instalado en modo Legacy (disco MBR): primero conviértelo con MBR2GPT.",
            "No cambies el modo SATA (AHCI/RAID) con Windows ya instalado sin preparar antes el arranque (ver el apartado AHCI).",
            "XMP/EXPO es un overclock de memoria certificado por el fabricante de la RAM, pero no está garantizado con todas las CPU y placas, y menos con 4 módulos. Haz una prueba de estabilidad de RAM y CPU después.",
            "No subas voltajes ni hagas overclock manual siguiendo esta guía: PCTune no lo recomienda.",
            "Guarda con F10 y revisa la lista de cambios que muestra la BIOS antes de confirmar.",
        ];
        foreach (var text in list)
            col.Item().Row(row =>
            {
                row.ConstantItem(14).Text("•").SemiBold();
                row.RelativeItem().Text(text);
            });

        col.Item().PaddingTop(14).Text("Al terminar").FontSize(14).SemiBold();
        foreach (var text in new[]
                 {
                     "Windows arranca con normalidad.",
                     "En PCTune, «Escanear de nuevo» muestra los ajustes como correctos.",
                     "Prueba de estabilidad superada (si cambiaste XMP/EXPO o los límites de la CPU).",
                 })
            col.Item().Row(row =>
            {
                row.ConstantItem(18).PaddingTop(2).Height(12).Width(12).Border(1).BorderColor("#333333");
                row.RelativeItem().Text(text);
            });
    }

    private static void Note(ColumnDescriptor col, string text, bool warning = false) =>
        col.Item().PaddingVertical(4).Background(warning ? WarnBg : "#EEF4FC").Padding(8).Text(t =>
        {
            t.Span(warning ? "Aviso: " : "Nota: ").SemiBold();
            t.Span(text);
        });
}
