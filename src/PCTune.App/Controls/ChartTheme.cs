using System.Windows.Media;

namespace PCTune.App.Controls;

/// <summary>
/// Paleta de gráficas (paleta de referencia validada para daltonismo, modos claro y oscuro).
/// Los colores categóricos se asignan en orden fijo y siguen a la entidad, nunca a su posición.
/// Los colores de estado (aviso/crítico) están reservados y siempre van con icono y texto.
/// </summary>
public sealed class ChartTheme
{
    public required Brush Surface { get; init; }
    public required Brush Ink { get; init; }
    public required Brush InkSecondary { get; init; }
    public required Brush Grid { get; init; }
    public required Brush Axis { get; init; }
    public required Brush Border { get; init; }
    public required Brush[] Series { get; init; }
    public Brush Warning { get; } = Freeze("#F59E0B");
    public Brush Critical { get; } = Freeze("#EF4444");

    public static readonly ChartTheme Light = new()
    {
        Surface = Freeze("#ffffff"),
        Ink = Freeze("#191919"),
        InkSecondary = Freeze("#666666"),
        Grid = Freeze("#e7e7e7"),
        Axis = Freeze("#c2c2c2"),
        Border = Freeze("#1A0B0B0B"),
        Series = [Freeze("#257de0"), Freeze("#f47230"), Freeze("#00b894"), Freeze("#f2a600")],
    };

    public static readonly ChartTheme Dark = new()
    {
        // Superficie de las tarjetas de PC Tune; series validadas (daltonismo y contraste) sobre #171B27.
        Surface = Freeze("#181C28"),
        Ink = Freeze("#F4F6FC"),
        InkSecondary = Freeze("#A1A8B8"),
        Grid = Freeze("#232838"),
        Axis = Freeze("#3A4256"),
        Border = Freeze("#2A3040"),
        Series = [Freeze("#338ced"), Freeze("#e76624"), Freeze("#00a888"), Freeze("#d28e05")],
    };

    /// <summary>Máximo de series por gráfica: las demás se consultan en la tabla.</summary>
    public const int MaxSeries = 4;

    /// <summary>PC Tune usa siempre su tema oscuro (el claro se conserva para exportar o imprimir).</summary>
    public static ChartTheme Current => Dark;

    private static Brush Freeze(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
