using System.Windows;
using System.Windows.Media.Animation;
using PCTune.App.Services;

namespace PCTune.App;

/// <summary>
/// Pantalla de carga. La barra avanza solo cuando termina un paso real de la inicialización
/// (no simula porcentajes): ajustes, interfaz, sensores y arranque del análisis.
/// </summary>
public partial class SplashWindow : Window
{
    public const int TotalSteps = 4;
    private readonly bool _animate = AppSettings.Current.AnimationsEnabled;

    public SplashWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Enter();
    }

    private void Enter()
    {
        if (!_animate)
        {
            Root.Opacity = 1;
            RootScale.ScaleX = RootScale.ScaleY = 1;
            LogoScale.ScaleX = LogoScale.ScaleY = 1;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
        RootScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
        RootScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
        var pop = new DoubleAnimation(0.9, 1, TimeSpan.FromMilliseconds(650)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 } };
        LogoScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, pop);
        LogoScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, pop);
        // Respiración suave del brillo (solo mientras se ve la pantalla de carga).
        Glow.BeginAnimation(OpacityProperty, new DoubleAnimation(0.45, 0.85, TimeSpan.FromSeconds(1.6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
    }

    /// <summary>Paso completado o en curso (1..<see cref="TotalSteps"/>).</summary>
    public void Report(int step, string text)
    {
        StatusText.Text = text;
        StepText.Text = $"Paso {step} de {TotalSteps}";
        var width = 340.0 * Math.Clamp(step - 1, 0, TotalSteps) / TotalSteps;
        SetBar(width);
    }

    /// <summary>Todo listo: barra completa.</summary>
    public void Complete(string text)
    {
        StatusText.Text = text;
        StepText.Text = "";
        SetBar(340);
    }

    private void SetBar(double width)
    {
        if (_animate) Bar.BeginAnimation(WidthProperty, new DoubleAnimation(width, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else Bar.Width = width;
    }

    /// <summary>Desvanecer y cerrar.</summary>
    public Task CloseAsync()
    {
        Glow.BeginAnimation(OpacityProperty, null);
        if (!_animate) { Close(); return Task.CompletedTask; }
        var done = new TaskCompletionSource();
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260));
        fade.Completed += (_, _) => { Close(); done.TrySetResult(); };
        Root.BeginAnimation(OpacityProperty, fade);
        return done.Task;
    }
}
