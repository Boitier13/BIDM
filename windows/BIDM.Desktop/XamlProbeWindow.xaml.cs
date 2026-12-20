using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;

namespace BDM.Desktop;

public sealed partial class XamlProbeWindow : Window
{
    public XamlProbeWindow()
    {
        App.WriteStartupDiagnostic("XamlProbeWindow constructor entered; loading a minimal XAML string.");
        try
        {
            App.WriteStartupDiagnostic("Skipping generated Window XAML loader; constructing the minimal runtime XAML probe.");
            Title = "BDM XAML Probe";
            Content = (UIElement)XamlReader.Load("<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><TextBlock Text=\"Dynamic XAML loaded\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\" /></Grid>");
            App.WriteStartupDiagnostic("Minimal dynamic XAML loaded successfully.");
        }
        catch (Exception exception)
        {
            App.WriteStartupDiagnostic($"Minimal dynamic XAML failed: {App.DescribeStartupException(exception)}");
            throw;
        }
    }

}
