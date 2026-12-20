using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AsciiBrowser.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Web.WebView2.Core;

namespace AsciiBrowser.Desktop;

/// <summary>Shows the ASCII Browser site, hosted inside this process, in a WebView2 with a native address bar. The site runs
/// in "shell mode" (Scripts/shell.js), which collapses its banner to a thin strip.</summary>
public partial class MainWindow : Window
{
    private const string TokenCookie = "ascii-token";

    // Only this window may use the local server: without this, any web page or program on the PC could drive it.
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private WebApplication? _server;
    private Uri _home = new("http://127.0.0.1/");

    private bool _fullScreen;
    private WindowState _restoreState;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) { FocusAddress(); e.Handled = true; }
            else if (e.Key == Key.F11) { ToggleFullScreen(); e.Handled = true; }
        };
    }

    private async Task StartAsync()
    {
        try
        {
            await StartServerAsync();
        }
        catch (Exception ex)
        {
            ShowError("Could not start the built-in web server.\n\n" + ex.Message);
            return;
        }

        try
        {
            // Keep the browser profile in the user's own folder; the default (next to the exe) may not be writable.
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsciiBrowser", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, data);
            await Browser.EnsureCoreWebView2Async(env);

            var core = Browser.CoreWebView2;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(LoadShellScript());
            core.WebMessageReceived += OnWebMessage;
            core.FaviconChanged += async (_, _) => await UpdateIconAsync(core);
            core.DocumentTitleChanged += (_, _) => Title = string.IsNullOrEmpty(core.DocumentTitle) ? "ASCII Browser" : core.DocumentTitle;
            // The window only ever shows the ASCII Browser site; browsing happens on the server.
            core.NavigationStarting += (_, e) => e.Cancel = !IsHome(e.Uri);
            // The page's full screen button only fills the browser control; the window has to follow it.
            core.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(core.ContainsFullScreenElement);
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationCompleted += OnNavigationCompleted;
            var cookie = core.CookieManager.CreateCookie(TokenCookie, _token, _home.Host, "/");
            cookie.IsHttpOnly = true;
            core.CookieManager.AddOrUpdateCookie(cookie);
            core.Navigate(_home.AbsoluteUri);
        }
        catch (Exception ex)
        {
            ShowError("Could not start the browser control. Check that the Microsoft Edge WebView2 Runtime is installed.\n\n" + ex.Message);
        }
    }

    private async void ToggleFullScreen()
    {
        // Full screen started by the page must also be ended in the page, or its button gets out of step.
        if (Browser.CoreWebView2?.ContainsFullScreenElement == true) await Browser.ExecuteScriptAsync("document.exitFullscreen()");
        else SetFullScreen(!_fullScreen);
    }

    private void SetFullScreen(bool on)
    {
        if (on == _fullScreen) return;
        _fullScreen = on;
        AddressBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on)
        {
            _restoreState = WindowState;
            WindowState = WindowState.Normal;       // an already maximized window would not cover the taskbar
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _restoreState;
        }
    }

    private async Task StartServerAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(AsciiBrowserServer).Assembly.GetName().Name,     // where the controllers and views are
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production,
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");       // loopback only, on any free port

        // A published app carries its own Chromium; a development build downloads it on first use.
        var chromium = Path.Combine(AppContext.BaseDirectory, "chromium");
        if (Directory.Exists(chromium))
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["AsciiBrowser:BrowsersPath"] = chromium });

        _server = AsciiBrowserServer.Build(builder, app => app.Use((context, next) =>
        {
            if (context.Request.Cookies[TokenCookie] == _token) return next(context);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }));
        await _server.StartAsync();
        _home = new Uri(_server.Urls.First());
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        // Closes Chromium too. Run off the UI thread, and do not let a stuck page keep the app open.
        if (_server is { } server)
            Task.Run(async () => { await server.StopAsync(); await server.DisposeAsync(); }).Wait(TimeSpan.FromSeconds(8));
    }

    private static string LoadShellScript()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("shell.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private bool IsHome(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == _home.Scheme && u.Authority == _home.Authority;

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess && e.HttpStatusCode < 400)
        {
            ErrorPanel.Visibility = Visibility.Collapsed;
            Browser.Visibility = Visibility.Visible;
            AddressBar.IsEnabled = true;
        }
        else
        {
            var reason = e.HttpStatusCode >= 400 ? $"HTTP {e.HttpStatusCode}" : e.WebErrorStatus.ToString();
            ShowError($"Could not load {_home.AbsoluteUri}\n{reason}");
        }
    }

    // The WebView2 is a native window that draws over WPF content, so it is hidden while the message shows.
    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
        Browser.Visibility = Visibility.Hidden;
        AddressBar.IsEnabled = false;
    }

    /// <summary>Shows the viewed page's icon in the title bar and taskbar; the default one if it has none.</summary>
    private async Task UpdateIconAsync(CoreWebView2 core)
    {
        var uri = core.FaviconUri;
        ImageSource? icon = null;
        if (!string.IsNullOrEmpty(uri))
        {
            try
            {
                using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                if (stream is { Length: > 0 }) icon = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            }
            catch (Exception)
            {
                // an icon that cannot be read is not worth reporting
            }
        }
        if (core.FaviconUri == uri) Icon = icon;       // unless the page changed while this one was loading
    }

    /// <summary>shell.js reports the address of the page being viewed whenever it changes.</summary>
    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsHome(e.Source)) return;
        if (!UrlBox.IsKeyboardFocused) UrlBox.Text = e.TryGetWebMessageAsString();
    }

    private async Task NavigateAsync()
    {
        var url = UrlBox.Text.Trim();
        if (url.Length == 0 || Browser.CoreWebView2 == null) return;
        var sent = await Browser.ExecuteScriptAsync($"window.asciiShell?.navigate({JsonSerializer.Serialize(url)})");
        if (sent == "true") Browser.Focus();
        else System.Media.SystemSounds.Beep.Play();     // still connecting: leave the text so it can be sent again
    }

    private void FocusAddress()
    {
        UrlBox.Focus();
        UrlBox.SelectAll();
    }

    private async void Go_Click(object sender, RoutedEventArgs e) => await NavigateAsync();

    private async void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await NavigateAsync();
    }

    private async void SiteButton_Click(object sender, RoutedEventArgs e)
    {
        await Browser.ExecuteScriptAsync($"document.getElementById('{((Button)sender).Tag}')?.click()");
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (Browser.CoreWebView2 != null) Browser.CoreWebView2.Navigate(_home.AbsoluteUri);
    }
}
