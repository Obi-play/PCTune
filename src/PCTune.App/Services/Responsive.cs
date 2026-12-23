using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace PCTune.App.Services;

/// <summary>
/// Rejilla adaptable: cambia las columnas de un UniformGrid (o del UniformGrid de un ItemsControl) según el ancho
/// disponible, para que las tarjetas nunca queden cortadas al reducir la ventana.
/// </summary>
public static class Responsive
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.RegisterAttached(
        "MinItemWidth", typeof(double), typeof(Responsive), new PropertyMetadata(0.0, OnChanged));
    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.RegisterAttached(
        "MaxColumns", typeof(int), typeof(Responsive), new PropertyMetadata(4));
    /// <summary>Repartir las tarjetas en filas completas (p. ej. 4 tarjetas: 4 o 2 columnas, nunca 3).</summary>
    public static readonly DependencyProperty EvenProperty = DependencyProperty.RegisterAttached(
        "Even", typeof(bool), typeof(Responsive), new PropertyMetadata(false));

    public static double GetMinItemWidth(DependencyObject d) => (double)d.GetValue(MinItemWidthProperty);
    public static void SetMinItemWidth(DependencyObject d, double v) => d.SetValue(MinItemWidthProperty, v);
    public static int GetMaxColumns(DependencyObject d) => (int)d.GetValue(MaxColumnsProperty);
    public static void SetMaxColumns(DependencyObject d, int v) => d.SetValue(MaxColumnsProperty, v);
    public static bool GetEven(DependencyObject d) => (bool)d.GetValue(EvenProperty);
    public static void SetEven(DependencyObject d, bool v) => d.SetValue(EvenProperty, v);

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is UniformGrid g) g.SizeChanged += (_, _) => Update(g, g.ActualWidth, g.Children.Count);
        else if (d is ItemsControl ic) ic.SizeChanged += (_, _) =>
        {
            if (FindGrid(ic) is { } grid) Update(ic, ic.ActualWidth, ic.Items.Count, grid);
        };
    }

    private static void Update(DependencyObject owner, double width, int count, UniformGrid? target = null)
    {
        var min = GetMinItemWidth(owner);
        if (min <= 0 || width <= 0) return;
        var cols = Math.Max(1, Math.Min(GetMaxColumns(owner), (int)(width / min)));
        if (GetEven(owner) && count > 0)
            while (cols > 1 && count % cols != 0) cols--;
        var grid = target ?? (UniformGrid)owner;
        if (grid.Columns != cols) grid.Columns = cols;
    }

    private static UniformGrid? FindGrid(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is UniformGrid g) return g;
            if (FindGrid(child) is { } found) return found;
        }
        return null;
    }
}
