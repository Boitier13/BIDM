using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BDM.WinUIProbe;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        App.WriteDiagnostic("MainWindow constructor entered; loading the minimal compiled XAML page.");
        try
        {
            InitializeComponent();
            App.WriteDiagnostic("Minimal MainWindow.xaml loaded successfully.");
        }
        catch (Exception exception)
        {
            App.WriteDiagnostic($"Minimal MainWindow.xaml failed: {exception}");
            throw;
        }
    }
}
