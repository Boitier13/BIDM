using Microsoft.UI.Xaml;

namespace BDM.WinUIProbe;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        WriteDiagnostic("App constructor entered.");
        try
        {
            InitializeComponent();
            WriteDiagnostic("App.xaml loaded successfully.");
        }
        catch (Exception exception)
        {
            WriteDiagnostic($"App.xaml failed: {exception}");
            throw;
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        WriteDiagnostic("OnLaunched entered.");
        _window ??= new MainWindow();
        WriteDiagnostic("MainWindow constructed; activating.");
        _window.Activate();
    }

    internal static void WriteDiagnostic(string message)
    {
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "probe-startup.log"), $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");
        }
        catch { }
    }
}
