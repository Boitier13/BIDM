using Microsoft.UI.Xaml;

namespace BDM.WinUIProbe;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        App.WriteDiagnostic("MainWindow constructor entered; loading XAML.");
        try
        {
            InitializeComponent();
            App.WriteDiagnostic("MainWindow.xaml loaded successfully.");
        }
        catch (Exception exception)
        {
            App.WriteDiagnostic($"MainWindow.xaml failed: {exception}");
            throw;
        }
    }
}
