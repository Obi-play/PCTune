using System.Windows;
using PCTune.App.ViewModels;

namespace PCTune.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            var vm = (MainViewModel)DataContext;
            vm.ScanCommand.Execute(null);
            vm.Topology.ScanCommand.Execute(null);
            _ = vm.Monitor.StartAsync();
        };
        Closed += (_, _) => ((MainViewModel)DataContext).Monitor.Dispose();
    }
}
