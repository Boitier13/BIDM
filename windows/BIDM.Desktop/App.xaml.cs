using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml;

namespace BDM.Desktop;

public partial class App : Application
{
    private static Mutex? _instanceMutex;
    private static bool _ownsInstanceMutex;
    private Window? _window;

    public App()
    {
        UnhandledException += (_, eventArgs) => WriteStartupDiagnostic($"Unhandled WinUI exception: {DescribeStartupException(eventArgs.Exception)}");
        WriteStartupDiagnostic("App constructor entered; loading App.xaml.");
        try
        {
            InitializeComponent();
            WriteStartupDiagnostic("App.xaml loaded successfully.");
        }
        catch (Exception exception)
        {
            WriteStartupDiagnostic($"App.xaml failed: {exception.GetType().FullName} (HRESULT=0x{exception.HResult:X8}): {exception}");
            throw;
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        WriteStartupDiagnostic("OnLaunched entered.");
        if (_window is not null)
        {
            _window.Activate();
            return;
        }

        if (!AcquireSingleInstanceLock())
        {
            Environment.Exit(0);
            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("BDM_XAML_PROBE"), "1", StringComparison.Ordinal))
        {
            _window = new XamlProbeWindow();
            WriteStartupDiagnostic("XAML probe window constructed; activating.");
        }
        else
        {
            _window = new MainWindow();
            WriteStartupDiagnostic("MainWindow constructed; activating.");
        }
        _window.Activate();
    }

    internal static string DescribeStartupException(Exception exception)
    {
        var details = new List<string>();
        foreach (var propertyName in new[] { "LineNumber", "LinePosition", "SourceUri", "BaseUri", "InnerException" })
        {
            try
            {
                var value = exception.GetType().GetProperty(propertyName)?.GetValue(exception);
                if (value is not null) details.Add($"{propertyName}={value}");
            }
            catch { }
        }
        foreach (System.Collections.DictionaryEntry entry in exception.Data)
            details.Add($"Data[{entry.Key}]={entry.Value}");
        var metadata = details.Count == 0 ? string.Empty : $" [{string.Join("; ", details)}]";
        return $"{exception.GetType().FullName} (HRESULT=0x{exception.HResult:X8}): {exception}{metadata}";
    }

    internal static void WriteStartupDiagnostic(string message)
    {
        try
        {
            var path = Path.Combine(BdmSettings.LocalDataDirectory, "BDM", "logs", "desktop-startup.log");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");
        }
        catch
        {
            // Startup diagnostics must never prevent the desktop app from opening.
        }
    }

    private static bool AcquireSingleInstanceLock()
    {
        var identity = $"{Environment.UserDomainName}\\{Environment.UserName}";
        var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        _instanceMutex = new Mutex(initiallyOwned: false, $"Local\\BDM-{suffix}");
        try
        {
            _ownsInstanceMutex = _instanceMutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            _ownsInstanceMutex = true;
        }
        return _ownsInstanceMutex;
    }
}
