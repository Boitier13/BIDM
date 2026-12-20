using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BDM.WinUIProbe;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        Title = "BDM WinUI Runtime Probe";
        Content = new TextBlock
        {
            Text = "Code-built WinUI window is visible",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        App.WriteDiagnostic("Code-built MainWindow content created without loading XAML.");
    }
}
