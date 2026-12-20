using System.Runtime.InteropServices;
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
        UnhandledException += (_, eventArgs) => WriteStartupDiagnostic($"Unhandled WinUI exception: {DescribeException(eventArgs.Exception)}");
        WriteStartupDiagnostic("App constructor entered.");
        InitializeComponent();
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

        _window = new MainWindow();
        WriteStartupDiagnostic("MainWindow constructed; activating.");
        _window.Activate();
    }

    private static string DescribeException(Exception exception)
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

    internal static string ReadRestrictedErrorInfo()
    {
        try
        {
            var result = GetRestrictedErrorInfo(out var errorInfo);
            if (result < 0 || errorInfo is null) return $"GetRestrictedErrorInfo=0x{result:X8}; no restricted error details";
            var detailsResult = errorInfo.GetErrorDetails(out var description, out var error, out var restrictedDescription, out var capabilitySid);
            var referenceResult = errorInfo.GetReference(out var reference);
            return $"restrictedInfo=0x{result:X8}, details=0x{detailsResult:X8}, error=0x{error:X8}, description={description}, restrictedDescription={restrictedDescription}, capabilitySid={capabilitySid}, referenceResult=0x{referenceResult:X8}, reference={reference}";
        }
        catch (Exception exception)
        {
            return $"restricted error info unavailable: {exception.GetType().Name}: {exception.Message}";
        }
    }

    [DllImport("oleaut32.dll", EntryPoint = "GetRestrictedErrorInfo", PreserveSig = true)]
    private static extern int GetRestrictedErrorInfo(out IRestrictedErrorInfo? errorInfo);

    [ComImport]
    [Guid("82BA7092-4C88-427D-A7BC-16DD93FEB67E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRestrictedErrorInfo
    {
        [PreserveSig]
        int GetErrorDetails(
            [MarshalAs(UnmanagedType.HString)] out string description,
            out int error,
            [MarshalAs(UnmanagedType.HString)] out string restrictedDescription,
            [MarshalAs(UnmanagedType.HString)] out string capabilitySid);

        [PreserveSig]
        int GetReference([MarshalAs(UnmanagedType.HString)] out string reference);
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
