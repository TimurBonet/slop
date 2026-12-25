using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace Slop.App;

public partial class App : Application
{
    /// <summary>The installer looks for this name and asks to close the app before it replaces the files.</summary>
    private const string InstallerMutex = "SLOP-running";

    private Mutex? _installerMark;
    private Mutex? _singleInstance;
    private EventWaitHandle? _showRequest;
    private AppServices? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var options = AppOptions.Parse(e.Args);
        if (!TryBecomeOnlyInstance(options.DataFolder))
        {
            Shutdown();
            return;
        }

        _installerMark = new Mutex(false, InstallerMutex);
        DispatcherUnhandledException += ShowUnexpectedError;
        _services = new AppServices(options);
        var window = new MainWindow(_services);
        MainWindow = window;
        window.Show();
        _ = _services.Knowledge.RefreshAsync(retryErrors: false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        _showRequest?.Dispose();
        _singleInstance?.Dispose();
        _installerMark?.Dispose();
        base.OnExit(e);
    }

    /// <summary>
    /// Two windows writing the same chats would overwrite each other,
    /// so the second start only brings the first window to the front.
    /// </summary>
    private bool TryBecomeOnlyInstance(string dataFolder)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataFolder.ToUpperInvariant())))[..16];
        _singleInstance = new Mutex(true, "SLOP-" + hash, out var isFirst);
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "SLOP-show-" + hash);
        if (!isFirst)
        {
            _showRequest.Set();
            return false;
        }

        ThreadPool.RegisterWaitForSingleObject(
            _showRequest,
            (_, _) => Dispatcher.BeginInvoke(BringToFront),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
        return true;
    }

    private void BringToFront()
    {
        if (MainWindow == null)
        {
            return;
        }

        if (MainWindow.WindowState == WindowState.Minimized)
        {
            MainWindow.WindowState = WindowState.Normal;
        }

        MainWindow.Activate();
    }

    private static void ShowUnexpectedError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "SLOP", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
