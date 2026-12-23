using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PCTune.App.Services;

/// <summary>
/// Animaciones moderadas y de corta duración (sin bucles): aparición de tarjetas y transición entre páginas.
/// Si el usuario o Windows reducen las animaciones, los elementos aparecen directamente.
/// </summary>
public static class Motion
{
    /// <summary>Aparición suave (opacidad + desplazamiento corto) al cargarse el elemento.</summary>
    public static readonly DependencyProperty AppearProperty = DependencyProperty.RegisterAttached(
        "Appear", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnAppearChanged));

    /// <summary>Retardo en milisegundos (para escalonar tarjetas).</summary>
    public static readonly DependencyProperty DelayProperty = DependencyProperty.RegisterAttached(
        "Delay", typeof(int), typeof(Motion), new PropertyMetadata(0));

    public static bool GetAppear(DependencyObject d) => (bool)d.GetValue(AppearProperty);
    public static void SetAppear(DependencyObject d, bool value) => d.SetValue(AppearProperty, value);
    public static int GetDelay(DependencyObject d) => (int)d.GetValue(DelayProperty);
    public static void SetDelay(DependencyObject d, int value) => d.SetValue(DelayProperty, value);

    private static void OnAppearChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement fe && e.NewValue is true) fe.Loaded += OnLoaded;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var fe = (FrameworkElement)sender;
        fe.Loaded -= OnLoaded; // solo la primera vez
        Play(fe, GetDelay(fe), 10);
    }

    /// <summary>Entrada: de transparente y 10 px más abajo a su sitio.</summary>
    public static void Play(UIElement element, int delayMs = 0, double offset = 10)
    {
        if (!AppSettings.Current.AnimationsEnabled) return;
        var move = element.RenderTransform as TranslateTransform;
        if (move is null || move.IsFrozen)
        {
            move = new TranslateTransform();
            element.RenderTransform = move;
        }
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = begin, EasingFunction = ease };
        var slide = new DoubleAnimation(offset, 0, TimeSpan.FromMilliseconds(320)) { BeginTime = begin, EasingFunction = ease };
        element.Opacity = 0;
        // FillBehavior Stop + valor final fijado: la animación no se queda "sujetando" la propiedad.
        fade.FillBehavior = FillBehavior.Stop;
        slide.FillBehavior = FillBehavior.Stop;
        fade.Completed += (_, _) => element.Opacity = 1;
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        move.BeginAnimation(TranslateTransform.YProperty, slide);
        element.Opacity = 1; // con la animación activa, este valor queda debajo hasta que termina
    }
}
