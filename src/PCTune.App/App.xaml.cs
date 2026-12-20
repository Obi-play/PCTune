using System.Globalization;
using System.Windows;
using System.Windows.Markup;

namespace PCTune.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Fechas y números con la configuración regional del usuario (WPF usa en-US por defecto).
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));
        base.OnStartup(e);
    }
}
