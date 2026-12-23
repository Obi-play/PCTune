using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PCTune.App.Views;

public partial class ProfilesPage : UserControl
{
    public ProfilesPage() => InitializeComponent();

    /// <summary>«Ver detalles» u otro perfil: desplazarse hasta el detalle cuando se haya actualizado.</summary>
    private void Details_Click(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Details.BringIntoView(new Rect(0, 0, Details.ActualWidth, 80)));
}
