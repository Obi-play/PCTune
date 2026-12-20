using System.Windows;
using PCTune.App.ViewModels;

namespace PCTune.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => ((MainViewModel)DataContext).ScanCommand.Execute(null);
    }
}
