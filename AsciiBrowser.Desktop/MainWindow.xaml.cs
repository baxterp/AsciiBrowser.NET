using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace AsciiBrowser.Desktop;

/// <summary>Shows the hosted ASCII Browser site in a WebView2, with a native address bar. The site runs in "shell mode"
/// (Scripts/shell.js), which collapses its banner to a thin strip.</summary>
public partial class MainWindow : Window
{
    private static readonly Uri Home = new("https://ascii.baxterpearson.co.uk/");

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
            // Keep the browser profile in the user's own folder; the default (next to the exe) may not be writable.
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsciiBrowser", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, data);
            await Browser.EnsureCoreWebView2Async(env);

            var core = Browser.CoreWebView2;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(LoadShellScript());
            core.WebMessageReceived += OnWebMessage;
            core.DocumentTitleChanged += (_, _) => Title = string.IsNullOrEmpty(core.DocumentTitle) ? "ASCII Browser" : core.DocumentTitle;
            // The window only ever shows the ASCII Browser site; browsing happens on the server.
            core.NavigationStarting += (_, e) => e.Cancel = !IsHome(e.Uri);
            // The page's full screen button only fills the browser control; the window has to follow it.
            core.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(core.ContainsFullScreenElement);
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationCompleted += OnNavigationCompleted;
            core.Navigate(Home.AbsoluteUri);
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

    private static string LoadShellScript()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("shell.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static bool IsHome(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Home.Scheme && u.Authority == Home.Authority;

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
            ShowError($"Could not load {Home.AbsoluteUri}\n{reason}");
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
        if (Browser.CoreWebView2 != null) Browser.CoreWebView2.Navigate(Home.AbsoluteUri);
    }
}
