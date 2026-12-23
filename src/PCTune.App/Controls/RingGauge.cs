using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PCTune.App.Services;

namespace PCTune.App.Controls;

/// <summary>
/// Indicador circular 0-100 con el valor en el centro. Sin dato (null) dibuja solo la pista y «—».
/// El color lo decide quien lo usa (p. ej. según la temperatura). Animación corta al cambiar el valor.
/// </summary>
public sealed class RingGauge : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double?), typeof(RingGauge),
        new PropertyMetadata(null, OnValueChanged));
    public static readonly DependencyProperty BrushProperty = DependencyProperty.Register(nameof(Brush), typeof(Brush), typeof(RingGauge),
        new FrameworkPropertyMetadata(Brushes.MediumPurple, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(nameof(Thickness), typeof(double), typeof(RingGauge),
        new FrameworkPropertyMetadata(7.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(RingGauge),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(RingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush Track = Frozen(Color.FromRgb(0x26, 0x2B, 0x3A));
    private static readonly Brush Ink = Frozen(Color.FromRgb(0xF4, 0xF6, 0xFC));
    private static readonly Brush Ink2 = Frozen(Color.FromRgb(0xA1, 0xA8, 0xB8));
    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface FaceSmall = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush Brush { get => (Brush)GetValue(BrushProperty); set => SetValue(BrushProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    /// <summary>Texto pequeño bajo el número (p. ej. "uso").</summary>
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var g = (RingGauge)d;
        var to = Math.Clamp(g.Value ?? 0, 0, 100);
        if (AppSettings.Current.AnimationsEnabled)
            g.BeginAnimation(ShownProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(450)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else
        {
            g.BeginAnimation(ShownProperty, null);
            g.SetValue(ShownProperty, to);
        }
        g.InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available) => new(64, 64);

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= Thickness * 2) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var r = (size - Thickness) / 2;

        dc.DrawEllipse(null, new Pen(Track, Thickness), center, r, r);
        var shown = (double)GetValue(ShownProperty);
        if (Value is not null && shown > 0.2)
        {
            var angle = Math.Min(shown, 99.99) / 100 * 360;
            var start = new Point(center.X, center.Y - r);
            var rad = (angle - 90) * Math.PI / 180;
            var end = new Point(center.X + r * Math.Cos(rad), center.Y + r * Math.Sin(rad));
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(r, r), 0, angle > 180, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, new Pen(Brush, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geo);
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var text = Value is { } v ? $"{v:0}%" : "—";
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size * 0.24, Ink, dpi);
        var hasLabel = !string.IsNullOrEmpty(Label);
        var y = center.Y - ft.Height / 2 - (hasLabel ? size * 0.07 : 0);
        dc.DrawText(ft, new Point(center.X - ft.Width / 2, y));
        if (hasLabel)
        {
            var lt = new FormattedText(Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, FaceSmall, size * 0.13, Ink2, dpi);
            dc.DrawText(lt, new Point(center.X - lt.Width / 2, y + ft.Height - 2));
        }
    }

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
