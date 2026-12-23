using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using PCTune.App.Services;

namespace PCTune.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        // Fechas y números con la configuración regional del usuario (WPF usa en-US por defecto).
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));
        base.OnStartup(e);

        var splash = new SplashWindow();
        splash.Show();
        try
        {
            splash.Report(1, "Cargando ajustes…");
            _ = AppSettings.Current;
            await Dispatcher.Yield(DispatcherPriority.Background); // que se pinte la pantalla de carga

            splash.Report(2, "Preparando la interfaz…");
            await Dispatcher.Yield(DispatcherPriority.Background);
            var main = new MainWindow();
            MainWindow = main;

            await main.StartAsync(new Progress<(int Step, string Text)>(p => splash.Report(p.Step, p.Text)));
            splash.Complete("Listo");
            await Task.Delay(AppSettings.Current.AnimationsEnabled ? 250 : 0);

            main.Show();
            Motion.Play(main.RootContent, 0, 8);
            main.Activate();
        }
        catch (Exception ex)
        {
            MessageBox.Show("No se pudo iniciar PC Tune: " + ex.Message, "PC Tune", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        await splash.CloseAsync();
    }
}
