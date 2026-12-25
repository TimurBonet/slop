using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Slop.App;

public partial class MainWindow : Window
{
    private const string UiHost = "app.slop.example";
    private const string FilesHost = "files.slop.example";
    private const string BackgroundHost = "background.slop.example";
    private const string WebViewDownloadPage = "https://developer.microsoft.com/microsoft-edge/webview2/";
    private const int UseDarkTitleBar = 20;
    private const string ThemeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private readonly AppServices _services;
    private readonly Bridge _bridge;

    public MainWindow(AppServices services)
    {
        InitializeComponent();
        _services = services;
        _bridge = new Bridge(services, this, Dispatcher, json => View.CoreWebView2?.PostWebMessageAsJson(json));
        Loaded += async (_, _) => await OpenUiAsync();
        SourceInitialized += (_, _) => ApplyTheme(services.Settings.Current.Preferences.Theme);
    }

    /// <summary>The page paints itself; this keeps the title bar and the loading background in the same colours.</summary>
    public void ApplyTheme(string theme)
    {
        var isDark = theme == "dark" || (theme == "auto" && IsWindowsDark());
        var value = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, UseDarkTitleBar, ref value, sizeof(int));
        View.DefaultBackgroundColor = isDark
            ? System.Drawing.Color.FromArgb(0x26, 0x26, 0x24)
            : System.Drawing.Color.FromArgb(0xFA, 0xF9, 0xF5);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _bridge.Dispose();
        View.Dispose();
        base.OnClosing(e);
    }

    private async Task OpenUiAsync()
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_services.Options.DataFolder, "webview"));
            await View.EnsureCoreWebView2Async(environment);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            OfferWebViewDownload();
            return;
        }

        var core = View.CoreWebView2;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.SetVirtualHostNameToFolderMapping(
            UiHost,
            Path.Combine(AppContext.BaseDirectory, "ui"),
            CoreWebView2HostResourceAccessKind.DenyCors);
        core.SetVirtualHostNameToFolderMapping(
            FilesHost,
            _services.Attachments.Folder,
            CoreWebView2HostResourceAccessKind.DenyCors);
        core.SetVirtualHostNameToFolderMapping(
            BackgroundHost,
            _services.Backgrounds.Folder,
            CoreWebView2HostResourceAccessKind.DenyCors);

        // The window shows only its own page. Links from answers open in the browser.
        core.NavigationStarting += (_, args) =>
        {
            if (!IsOwnPage(args.Uri))
            {
                args.Cancel = true;
                ExternalLink.Open(args.Uri);
            }
        };
        core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            ExternalLink.Open(args.Uri);
        };
        core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        core.WebMessageReceived += (_, args) =>
        {
            if (IsOwnPage(args.Source))
            {
                // There is no list at all when nothing was attached. A picture pasted from the clipboard is a file without a path.
                IEnumerable<object> objects = args.AdditionalObjects ?? [];
                var files = objects.OfType<CoreWebView2File>().Select(file => file.Path).Where(File.Exists).ToArray();
                _bridge.Receive(args.WebMessageAsJson, files);
            }
        };
        core.Navigate($"https://{UiHost}/index.html");
    }

    private void OfferWebViewDownload()
    {
        var answer = MessageBox.Show(
            "Для работы нужен компонент Microsoft Edge WebView2. Открыть страницу загрузки?",
            "SLOP",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);
        if (answer == MessageBoxResult.Yes)
        {
            ExternalLink.Open(WebViewDownloadPage);
        }

        Close();
    }

    private static bool IsOwnPage(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == UiHost;

    private static bool IsWindowsDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ThemeKey);
        return key?.GetValue("AppsUseLightTheme") as int? == 0;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
