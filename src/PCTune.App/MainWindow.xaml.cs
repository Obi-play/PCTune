using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using PCTune.App.Services;
using PCTune.App.ViewModels;

namespace PCTune.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyWindowFrame();
        StateChanged += (_, _) => UpdateMaximized();
        PagesHost.SelectionChanged += OnPageChanged;
        Closed += (_, _) => Vm.Monitor.Dispose();
        UpdateBreadcrumb();
    }

    private MainViewModel Vm => (MainViewModel)DataContext;

    /// <summary>
    /// Arranque real (lo sigue la pantalla de carga): sensores primero; los escaneos siguen en segundo plano
    /// con su propio progreso dentro de la app.
    /// </summary>
    public async Task StartAsync(IProgress<(int Step, string Text)> progress)
    {
        progress.Report((3, "Conectando con los sensores…"));
        await Vm.Monitor.StartAsync();
        progress.Report((4, "Iniciando el análisis del equipo…"));
        Vm.ScanCommand.Execute(null);
        Vm.Topology.ScanCommand.Execute(null);
        Vm.Health.ScanCommand.Execute(null);
    }

    private void OnPageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, PagesHost)) return; // pestañas internas
        UpdateBreadcrumb();
        if (PagesHost.Template.FindName("PART_SelectedContentHost", PagesHost) is UIElement host)
            Motion.Play(host, 0, 14);
    }

    private void UpdateBreadcrumb() =>
        Breadcrumb.Text = "PC Tune  ›  " + ((PagesHost.SelectedItem as TabItem)?.Header ?? "Inicio");

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Maximizada, Windows saca el borde de redimensión fuera de la pantalla: se compensa para no cortar nada.</summary>
    private void UpdateMaximized()
    {
        var max = WindowState == WindowState.Maximized;
        var b = SystemParameters.WindowResizeBorderThickness;
        Root.Margin = max ? new Thickness(b.Left + 4, b.Top + 4, b.Right + 4, b.Bottom + 4) : new Thickness(0);
        MaxButton.Content = max ? "\uE923" : "\uE922";
        MaxButton.ToolTip = max ? "Restaurar" : "Maximizar";
    }

    /// <summary>Windows 11: esquinas redondeadas, modo oscuro del marco y borde discreto con el color de la marca.</summary>
    private void ApplyWindowFrame()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int dark = 1, round = 2, border = 0x00403028; // COLORREF 0x00BBGGRR = #283040
        _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE
        _ = DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));  // DWMWA_WINDOW_CORNER_PREFERENCE = redondeadas
        _ = DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int)); // DWMWA_BORDER_COLOR
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
