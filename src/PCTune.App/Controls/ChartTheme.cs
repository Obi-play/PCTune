using System.Windows.Media;
using Microsoft.Win32;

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
    public Brush Warning { get; } = Freeze("#fbb315");
    public Brush Critical { get; } = Freeze("#dc3c3d");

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
        Surface = Freeze("#191919"),
        Ink = Freeze("#efefef"),
        InkSecondary = Freeze("#9c9c9c"),
        Grid = Freeze("#303030"),
        Axis = Freeze("#474747"),
        Border = Freeze("#1AFFFFFF"),
        Series = [Freeze("#338ced"), Freeze("#e76624"), Freeze("#00a888"), Freeze("#d28e05")],
    };

    /// <summary>Máximo de series por gráfica: las demás se consultan en la tabla.</summary>
    public const int MaxSeries = 4;

    /// <summary>Tema de Windows para apps (la app usa ThemeMode="System").</summary>
    public static ChartTheme Current
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is 0 ? Dark : Light;
        }
    }

    private static Brush Freeze(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
