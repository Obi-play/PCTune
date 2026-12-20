using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PCTune.Core.Monitoring;

namespace PCTune.App.Controls;

/// <param name="Slot">Posición fija en la paleta categórica (0-3), asignada a la entidad.</param>
public sealed record ChartSeries(string Name, int Slot, IReadOnlyList<TimePoint> Points);

/// <summary>
/// Gráfica de líneas temporal ligera: un solo eje Y, líneas de 2 px, rejilla discreta, leyenda (≥ 2 series),
/// etiqueta directa al final de cada línea, umbral de alerta discontinuo y cruz con tooltip al pasar el ratón.
/// </summary>
public sealed class LineChart : FrameworkElement
{
    private static readonly Typeface Font = new("Segoe UI");
    private const double FontSize = 11;
    private const double Left = 44, Right = 112, Bottom = 22, LegendHeight = 22;

    public static readonly DependencyProperty SeriesProperty = Register(nameof(Series), typeof(IReadOnlyList<ChartSeries>), null);
    public static readonly DependencyProperty UnitProperty = Register(nameof(Unit), typeof(string), "");
    public static readonly DependencyProperty ThresholdProperty = Register(nameof(Threshold), typeof(double?), null);
    public static readonly DependencyProperty WindowProperty = Register(nameof(Window), typeof(TimeSpan), TimeSpan.FromMinutes(5));
    public static readonly DependencyProperty EndProperty = Register(nameof(End), typeof(DateTimeOffset), DateTimeOffset.Now);

    private static DependencyProperty Register(string name, Type type, object? def) =>
        DependencyProperty.Register(name, type, typeof(LineChart), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<ChartSeries>? Series { get => (IReadOnlyList<ChartSeries>?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public double? Threshold { get => (double?)GetValue(ThresholdProperty); set => SetValue(ThresholdProperty, value); }
    public TimeSpan Window { get => (TimeSpan)GetValue(WindowProperty); set => SetValue(WindowProperty, value); }
    public DateTimeOffset End { get => (DateTimeOffset)GetValue(EndProperty); set => SetValue(EndProperty, value); }

    private Point? _mouse;

    public LineChart()
    {
        Height = 230;
        MouseMove += (_, e) => { _mouse = e.GetPosition(this); InvalidateVisual(); };
        MouseLeave += (_, _) => { _mouse = null; InvalidateVisual(); };
        Cursor = Cursors.Cross;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var theme = ChartTheme.Current;
        var w = ActualWidth;
        var h = ActualHeight;
        dc.DrawRoundedRectangle(theme.Surface, new Pen(theme.Border, 1), new Rect(0, 0, w, h), 8, 8);

        var series = (Series ?? []).Take(ChartTheme.MaxSeries).ToList();
        var end = End;
        var start = end - Window;
        var visible = series.Select(s => (s, pts: s.Points.Where(p => p.Time >= start && p.Time <= end).ToList())).ToList();
        var all = visible.SelectMany(v => v.pts).ToList();

        var top = LegendHeight + 8;
        var plot = new Rect(Left, top, Math.Max(10, w - Left - Right), Math.Max(10, h - top - Bottom));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        if (series.Count >= 2) DrawLegend(dc, theme, series, dpi);

        if (all.Count == 0)
        {
            DrawText(dc, "Esperando datos…", theme.InkSecondary, new Point(plot.Left + 8, plot.Top + plot.Height / 2 - 8), dpi);
            return;
        }

        // Escala Y "bonita" que incluye el umbral si está cerca de los datos.
        double lo = all.Min(p => p.Value), hi = all.Max(p => p.Value);
        if (Threshold is { } th && th <= hi + 15 && th >= lo) hi = Math.Max(hi, th);
        var step = NiceStep(Math.Max(hi - lo, Unit == "°C" ? 10 : 1) / 4);
        lo = Math.Floor((lo - step * 0.25) / step) * step;
        hi = Math.Ceiling((hi + step * 0.25) / step) * step;
        if (Unit is "°C" or "RPM" or "%") lo = Math.Max(0, lo);
        double X(DateTimeOffset t) => plot.Left + (t - start).TotalSeconds / Window.TotalSeconds * plot.Width;
        double Y(double v) => plot.Bottom - (v - lo) / (hi - lo) * plot.Height;

        // Rejilla y eje Y
        var gridPen = new Pen(theme.Grid, 1);
        for (var v = lo; v <= hi + step / 2; v += step)
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            DrawText(dc, v.ToString("0", CultureInfo.CurrentCulture), theme.InkSecondary, new Point(plot.Left - 6, y - 7), dpi, TextAlignment.Right);
        }
        dc.DrawLine(new Pen(theme.Axis, 1), new Point(plot.Left, plot.Bottom + 0.5), new Point(plot.Right, plot.Bottom + 0.5));
        DrawText(dc, Unit, theme.InkSecondary, new Point(Left - 6, 3), dpi, TextAlignment.Right);

        // Eje X: 5 marcas de tiempo
        var fmt = Window <= TimeSpan.FromMinutes(10) ? "HH:mm:ss" : "HH:mm";
        for (int i = 0; i <= 4; i++)
        {
            var t = start + TimeSpan.FromTicks(Window.Ticks * i / 4);
            DrawText(dc, t.ToLocalTime().ToString(fmt, CultureInfo.CurrentCulture), theme.InkSecondary,
                new Point(X(t), plot.Bottom + 4), dpi, i == 0 ? TextAlignment.Left : i == 4 ? TextAlignment.Right : TextAlignment.Center);
        }

        // Umbral de aviso (color de estado reservado + etiqueta de texto)
        if (Threshold is { } thr && thr >= lo && thr <= hi)
        {
            var y = Y(thr);
            var pen = new Pen(theme.Warning, 1.5) { DashStyle = new DashStyle([4, 3], 0) };
            dc.DrawLine(pen, new Point(plot.Left, y), new Point(plot.Right, y));
            DrawText(dc, $"Aviso {thr:0} {Unit}", theme.InkSecondary, new Point(plot.Left + 4, y - 15), dpi);
        }

        // Líneas (se cortan si faltan datos)
        var maxGap = TimeSpan.FromSeconds(Math.Max(5, Window.TotalSeconds / 150));
        var ends = new List<(double Y, Brush Brush, string Text)>();
        dc.PushClip(new RectangleGeometry(new Rect(plot.Left, plot.Top - 2, plot.Width, plot.Height + 4)));
        foreach (var (s, pts) in visible)
        {
            if (pts.Count == 0) continue;
            var brush = theme.Series[s.Slot % theme.Series.Length];
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                var reduced = Reduce(pts, (int)plot.Width);
                for (int i = 0; i < reduced.Count; i++)
                {
                    var p = new Point(X(reduced[i].Time), Y(reduced[i].Value));
                    if (i == 0 || reduced[i].Time - reduced[i - 1].Time > maxGap) ctx.BeginFigure(p, false, false);
                    else ctx.LineTo(p, true, true);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, new Pen(brush, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geo);
            var last = pts[^1];
            ends.Add((Y(last.Value), brush, $"{last.Value:0} {Unit} · {s.Name}"));
        }
        dc.Pop();

        // Etiquetas directas al final, separadas para que no se pisen
        ends.Sort((a, b) => a.Y.CompareTo(b.Y));
        for (int i = 1; i < ends.Count; i++)
            if (ends[i].Y - ends[i - 1].Y < 15) ends[i] = ends[i] with { Y = ends[i - 1].Y + 15 };
        foreach (var e in ends)
        {
            dc.DrawEllipse(e.Brush, new Pen(theme.Surface, 2), new Point(plot.Right + 8, e.Y), 4, 4);
            DrawText(dc, e.Text, theme.Ink, new Point(plot.Right + 16, e.Y - 8), dpi, maxWidth: Right - 20);
        }

        if (_mouse is { } m && plot.Contains(m)) DrawHover(dc, theme, visible, plot, start, m, X, Y, dpi);
    }

    private void DrawHover(DrawingContext dc, ChartTheme theme, List<(ChartSeries s, List<TimePoint> pts)> visible, Rect plot,
        DateTimeOffset start, Point m, Func<DateTimeOffset, double> X, Func<double, double> Y, double dpi)
    {
        var t = start + TimeSpan.FromSeconds((m.X - plot.Left) / plot.Width * Window.TotalSeconds);
        dc.DrawLine(new Pen(theme.InkSecondary, 1), new Point(Math.Round(m.X) + 0.5, plot.Top), new Point(Math.Round(m.X) + 0.5, plot.Bottom));

        var rows = new List<(Brush Brush, string Text)>();
        foreach (var (s, pts) in visible)
        {
            if (pts.Count == 0) continue;
            var nearest = pts.MinBy(p => Math.Abs((p.Time - t).TotalSeconds));
            if (Math.Abs((nearest.Time - t).TotalSeconds) > Math.Max(5, Window.TotalSeconds / 100)) continue;
            var brush = theme.Series[s.Slot % theme.Series.Length];
            dc.DrawEllipse(brush, new Pen(theme.Surface, 2), new Point(X(nearest.Time), Y(nearest.Value)), 4, 4);
            rows.Add((brush, $"{s.Name}: {nearest.Value:0.0} {Unit}"));
        }

        var header = t.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        var width = Math.Max(Measure(header, dpi), rows.Select(r => Measure(r.Text, dpi) + 14).DefaultIfEmpty(0).Max()) + 16;
        var height = 22 + rows.Count * 16;
        var x = m.X + 12 + width > plot.Right ? m.X - 12 - width : m.X + 12;
        var y = Math.Clamp(m.Y - height / 2, 2, ActualHeight - height - 2);
        dc.DrawRoundedRectangle(theme.Surface, new Pen(theme.Axis, 1), new Rect(x, y, width, height), 6, 6);
        DrawText(dc, header, theme.InkSecondary, new Point(x + 8, y + 4), dpi);
        for (int i = 0; i < rows.Count; i++)
        {
            var ry = y + 20 + i * 16;
            dc.DrawEllipse(rows[i].Brush, null, new Point(x + 12, ry + 8), 4, 4);
            DrawText(dc, rows[i].Text, theme.Ink, new Point(x + 22, ry), dpi);
        }
    }

    private static void DrawLegend(DrawingContext dc, ChartTheme theme, List<ChartSeries> series, double dpi)
    {
        double x = Left;
        foreach (var s in series)
        {
            dc.DrawRoundedRectangle(theme.Series[s.Slot % theme.Series.Length], null, new Rect(x, 9, 12, 4), 2, 2);
            DrawText(dc, s.Name, theme.InkSecondary, new Point(x + 16, 3), dpi);
            x += 16 + Measure(s.Name, dpi) + 16;
        }
    }

    /// <summary>Promedia puntos que caen en la misma columna de píxeles (histórico de 24 h).</summary>
    private static List<TimePoint> Reduce(List<TimePoint> pts, int columns)
    {
        if (pts.Count <= columns * 2 || columns <= 0) return pts;
        var bucket = (pts[^1].Time - pts[0].Time).Ticks / columns + 1;
        return pts.GroupBy(p => (p.Time - pts[0].Time).Ticks / bucket)
            .Select(g => new TimePoint(g.First().Time, g.Average(p => p.Value)))
            .ToList();
    }

    private static double NiceStep(double raw)
    {
        if (raw <= 0) return 1;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var n = raw / mag;
        return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * mag;
    }

    private static double Measure(string text, double dpi) =>
        new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, FontSize, Brushes.Black, dpi).Width;

    private static void DrawText(DrawingContext dc, string text, Brush brush, Point at, double dpi,
        TextAlignment align = TextAlignment.Left, double maxWidth = 0)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, FontSize, brush, dpi)
        {
            TextAlignment = align,
            Trimming = TextTrimming.CharacterEllipsis,
            MaxLineCount = 1,
        };
        if (maxWidth > 0) ft.MaxTextWidth = maxWidth;
        dc.DrawText(ft, at);
    }
}
