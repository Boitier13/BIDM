using Microsoft.UI.Xaml;

namespace BDM.Desktop;

public sealed partial class XamlProbeWindow : Window
{
    public XamlProbeWindow()
    {
        App.WriteStartupDiagnostic("Minimal XamlProbeWindow constructor entered; loading compiled XAML.");
        try
        {
            InitializeComponent();
            App.WriteStartupDiagnostic("Minimal XamlProbeWindow.xaml loaded successfully.");
        }
        catch (Exception exception)
        {
            App.WriteStartupDiagnostic($"Minimal XamlProbeWindow.xaml failed: {exception}");
            throw;
        }
    }
}
