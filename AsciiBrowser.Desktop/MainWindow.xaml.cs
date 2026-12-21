using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AsciiBrowser.Core.Models;
using AsciiBrowser.Core.Options;
using AsciiBrowser.Core.Services;
using Microsoft.Web.WebView2.Core;

namespace AsciiBrowser.Desktop;

/// <summary>Shows the ASCII Browser page (Site/index.html and the shared app.js, from the wwwroot folder next to the exe) in a
/// WebView2 with a native address bar. There is no web server: the page's commands reach the <see cref="BrowserEngine"/>
/// directly, through WebView2 messages (Site/js/bridge.js). The page runs in "shell mode" (Scripts/shell.js), which collapses
/// its banner to a thin strip.</summary>
public partial class MainWindow : Window
{
    private const string Host = "ascii.local";
    private static readonly Uri Home = new($"https://{Host}/index.html");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // A blank sheet. Answering "not found" instead would leave the previous page's icon showing.
    private const string PlainIcon = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
        "<path d='M3 1h7l3 3v11H3z' fill='#fff' stroke='#555'/><path d='M10 1v3h3' fill='none' stroke='#555'/></svg>";

    private BrowserEngine? _engine;
    private BrowserConnection? _connection;

    private readonly BookmarkStore _bookmarks = new(BookmarkStore.DefaultPath());
    private string _pageUrl = "";

    private bool _fullScreen;
    private WindowState _restoreState;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
        _bookmarks.Changed += RebuildBookmarks;
        RebuildBookmarks();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) { FocusAddress(); e.Handled = true; }
            else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) { AddCurrentPage(null); e.Handled = true; }
            else if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None) { ShowAbout(); e.Handled = true; }
            else if (e.Key == Key.F11) { ToggleFullScreen(); e.Handled = true; }
        };
    }

    private async Task StartAsync()
    {
        try
        {
            _engine = CreateEngine();
        }
        catch (Exception ex)
        {
            ShowError("Could not start the browser engine.\n\n" + ex.Message);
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
            // The window only ever shows the ASCII Browser page; browsing happens in the engine.
            core.NavigationStarting += (_, e) =>
            {
                if (IsHome(e.Uri)) return;
                e.Cancel = true;
                OpenCredit(e.Uri);
            };
            // The page's full screen button only fills the browser control; the window has to follow it.
            core.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(core.ContainsFullScreenElement);
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenCredit(e.Uri);
            };
            core.NavigationCompleted += OnNavigationCompleted;
            core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.Allow);
            core.AddWebResourceRequestedFilter($"https://{Host}/api/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnResourceRequested;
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
        AddressBar.Visibility = BookmarkBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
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

    private static BrowserEngine CreateEngine()
    {
        var options = new AsciiBrowserOptions();
        var settings = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        if (File.Exists(settings))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(settings), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.TryGetProperty("AsciiBrowser", out var section))
                options = section.Deserialize<AsciiBrowserOptions>(Json) ?? options;
        }

        // A published app carries its own Chromium; a development build downloads it on first use.
        var chromium = Path.Combine(AppContext.BaseDirectory, "chromium");
        if (Directory.Exists(chromium)) options.BrowsersPath = chromium;

        return new BrowserEngine(options);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        // Closes Chromium too. Run off the UI thread, and do not let a stuck page keep the app open.
        if (_engine is { } engine)
            Task.Run(async () => { if (_connection != null) await _connection.DisposeAsync(); await engine.DisposeAsync(); }).Wait(TimeSpan.FromSeconds(8));
    }

    private static string LoadShellScript()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("shell.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The credit link is the only address that leaves the window, and it opens in the user's own browser.</summary>
    private static void OpenCredit(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || u.Host != "baxterpearson.co.uk") return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception) { /* no default browser: nothing to do */ }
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

    /// <summary>Two kinds of message from the page: shell.js reports the address of the page being viewed (a string), and
    /// bridge.js sends the browser's commands (an object).</summary>
    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsHome(e.Source)) return;
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.String)
        {
            _pageUrl = root.GetString() ?? "";
            if (!UrlBox.IsKeyboardFocused) UrlBox.Text = _pageUrl;
            return;
        }

        switch (root.GetProperty("t").GetString())
        {
            case "connect":
                OnConnect(root);
                break;
            case "invoke":
                var args = root.GetProperty("args").EnumerateArray().Select(a => a.Clone()).ToArray();
                _ = InvokeAsync(root.GetProperty("id").GetInt32(), root.GetProperty("method").GetString() ?? "", args);
                break;
        }
    }

    private void OnConnect(JsonElement message)
    {
        var old = _connection;
        _connection = null;
        if (old != null) _ = old.DisposeAsync();      // the page was reloaded; its session carries on under the same id

        DeviceProfile? device = null;
        if (message.TryGetProperty("device", out var d) && d.ValueKind == JsonValueKind.Object)
            device = new DeviceProfile(d.GetProperty("w").GetInt32(), d.GetProperty("h").GetInt32(), d.GetProperty("tablet").GetBoolean());
        try
        {
            _connection = _engine!.Connect(message.GetProperty("sid").GetString() ?? "", new PageSink(this), device);
        }
        catch (Exception ex)
        {
            Post(new { t = "fatal", p = ex.Message });
        }
    }

    private async Task InvokeAsync(int id, string method, JsonElement[] args)
    {
        var connection = _connection;
        string? error = null;
        try
        {
            if (connection == null) throw new InvalidOperationException("Not connected.");
            await connection.InvokeAsync(method, args);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        Post(new { t = "result", id, error });
    }

    /// <summary>Sends a message to the page (any thread).</summary>
    private void Post(object message)
    {
        var json = JsonSerializer.Serialize(message, Json);
        Dispatcher.InvokeAsync(() => Browser.CoreWebView2?.PostWebMessageAsJson(json));
    }

    private sealed class PageSink : IFrameSink
    {
        private readonly MainWindow _window;
        public PageSink(MainWindow window) => _window = window;

        public Task SendFrameAsync(FramePayload frame, CancellationToken ct)
        {
            _window.Post(new { t = "frame", p = frame });
            return Task.CompletedTask;
        }

        public Task SendFatalAsync(string message, CancellationToken ct)
        {
            _window.Post(new { t = "fatal", p = message });
            return Task.CompletedTask;
        }
    }

    /// <summary>The page's two plain HTTP calls, answered here: interrupting a load, and the icon of the page being viewed.</summary>
    private async void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)) return;
        var deferral = e.GetDeferral();
        try
        {
            var env = Browser.CoreWebView2.Environment;
            var sid = System.Web.HttpUtility.ParseQueryString(uri.Query)["sid"] ?? "";
            if (uri.AbsolutePath == "/api/stop")
            {
                if (SessionIdIsValid(sid)) _engine?.Stop(sid);
                e.Response = env.CreateWebResourceResponse(null, 200, "OK", "");
            }
            else if (uri.AbsolutePath == "/api/favicon")
            {
                (byte[] Data, string Type)? icon = null;
                try { if (_engine != null) icon = await _engine.FaviconAsync(sid); }
                catch (Exception) { /* the page navigated away, the download failed, or the type made no sense */ }

                // The bytes come from another site: never let them run as a document of this one (an SVG can hold script).
                const string safety = "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; sandbox\nX-Content-Type-Options: nosniff\n";
                var (data, type) = icon is { } i ? (i.Data, i.Type) : (Encoding.UTF8.GetBytes(PlainIcon), "image/svg+xml");
                e.Response = env.CreateWebResourceResponse(new MemoryStream(data), 200, "OK", safety + "Content-Type: " + type);
            }
        }
        finally
        {
            deferral.Complete();
        }
    }

    private static bool SessionIdIsValid(string sid) => SessionManager.IsValidId(sid);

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

    // ---- bookmarks ----------------------------------------------------------------------------------------------

    private async void OpenBookmark(string url)
    {
        UrlBox.Text = url;
        await NavigateAsync();
    }

    /// <summary>The page being viewed, as a name and an address (the address box if the page has not reported one).</summary>
    private (string Name, string Url) CurrentPage()
    {
        var url = _pageUrl.Length > 0 ? _pageUrl : UrlBox.Text.Trim();
        var name = (Browser.CoreWebView2?.DocumentTitle ?? "").Replace(" - ASCII Browser", "").Trim();
        if (name == "ASCII Browser") name = "";
        return (name.Length > 0 ? name : url, url);
    }

    private void AddCurrentPage(BookmarkNode? folder)
    {
        var (name, url) = CurrentPage();
        if (url.Length == 0 || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            System.Media.SystemSounds.Beep.Play();      // nothing worth keeping is on show
            return;
        }
        BookmarkActions.AddBookmark(this, _bookmarks, name, url, folder);
    }

    private void RebuildBookmarks()
    {
        BookmarkItems.Children.Clear();
        if (_bookmarks.Bar.Count == 0)
        {
            BookmarkItems.Children.Add(new TextBlock
            {
                Text = "Bookmarks go here. Press the star (Ctrl+D) to add the page you are viewing; right-click for more.",
                Foreground = (Brush)FindResource("Dim"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0),
            });
            return;
        }
        foreach (var node in _bookmarks.Bar) BookmarkItems.Children.Add(MakeBarButton(node));
    }

    private Button MakeBarButton(BookmarkNode node)
    {
        var icon = new TextBlock
        {
            Text = node.IsFolder ? "\uE8B7" : "\uE734", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock { Text = node.Name, MaxWidth = 180, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(icon);
        panel.Children.Add(label);
        var button = new Button { Content = panel, Height = 26, Padding = new Thickness(10, 0, 10, 0), ToolTip = node.IsFolder ? node.Name : node.Name + "\n" + node.Url };
        button.Click += (_, _) =>
        {
            if (node.IsFolder) ShowFolderMenu(button, node);
            else OpenBookmark(node.Url!);
        };

        var menu = ThemedMenu();
        if (node.IsFolder)
        {
            menu.Items.Add(Item("Add current page here", () => AddCurrentPage(node)));
            menu.Items.Add(Item("New folder inside", () => BookmarkActions.AddFolder(this, _bookmarks, node)));
            menu.Items.Add(new Separator());
        }
        else
        {
            menu.Items.Add(Item("Open", () => OpenBookmark(node.Url!)));
        }
        menu.Items.Add(Item("Edit...", () => BookmarkActions.Edit(this, _bookmarks, node)));
        menu.Items.Add(Item("Move left", () => _bookmarks.Shift(node, -1)));
        menu.Items.Add(Item("Move right", () => _bookmarks.Shift(node, 1)));
        menu.Items.Add(Item("Delete", () => BookmarkActions.Delete(this, _bookmarks, node)));
        button.ContextMenu = menu;
        return button;
    }

    private ContextMenu ThemedMenu() => new()
    {
        Background = (Brush)FindResource("Panel"), Foreground = (Brush)FindResource("Green"), BorderBrush = (Brush)FindResource("Dim"),
    };

    private static MenuItem Item(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    /// <summary>Drops a folder's contents down from its button; folders inside it open as sub-menus.</summary>
    private void ShowFolderMenu(Button button, BookmarkNode folder)
    {
        var menu = ThemedMenu();
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        FillFolderMenu(menu.Items, folder);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Add current page here", () => AddCurrentPage(folder)));
        menu.IsOpen = true;
    }

    private void FillFolderMenu(ItemCollection items, BookmarkNode folder)
    {
        if (folder.Children!.Count == 0) items.Add(new MenuItem { Header = "(empty)", IsEnabled = false });
        foreach (var child in folder.Children)
        {
            if (child.IsFolder)
            {
                var sub = new MenuItem { Header = child.Name };
                FillFolderMenu(sub.Items, child);
                items.Add(sub);
            }
            else
            {
                var url = child.Url!;
                items.Add(Item(child.Name, () => OpenBookmark(url)));
            }
        }
    }

    private void BarMenu_Opened(object sender, RoutedEventArgs e)
    {
        BarMenu.Items.Clear();
        BarMenu.Background = (Brush)FindResource("Panel");
        BarMenu.Foreground = (Brush)FindResource("Green");
        BarMenu.Items.Add(Item("Bookmark this page", () => AddCurrentPage(null)));
        BarMenu.Items.Add(Item("New folder...", () => BookmarkActions.AddFolder(this, _bookmarks)));
        BarMenu.Items.Add(new Separator());
        BarMenu.Items.Add(Item("Manage bookmarks...", ShowManager));
    }

    private void ShowManager() => new ManageBookmarksWindow(_bookmarks, OpenBookmark) { Owner = this }.ShowDialog();

    private void Star_Click(object sender, RoutedEventArgs e) => AddCurrentPage(null);

    // The About box is part of the page, so the website and this app share it.
    private async void ShowAbout()
    {
        if (Browser.CoreWebView2 != null) await Browser.ExecuteScriptAsync("document.getElementById('about-link')?.click()");
    }

    private void About_Click(object sender, RoutedEventArgs e) => ShowAbout();

    private void Manage_Click(object sender, RoutedEventArgs e) => ShowManager();
}
