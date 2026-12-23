using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace PCTune.App;

/// <summary>Ventana de información (logotipo, versión y principios de seguridad).</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = "Versión " + (typeof(AboutWindow).Assembly.GetName().Version?.ToString(3) ?? "");
    }

    private void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void GitHub_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://github.com/Obi-play/PCTune") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
