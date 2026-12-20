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
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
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
        _window.Activate();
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
