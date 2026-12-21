using AsciiBrowser.Core.Options;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace AsciiBrowser.Core.Services;

/// <summary>Owns the single shared Chromium process. Every browsing session gets its own isolated browser context inside it
/// (separate cookies, storage and history), so authentication data is never shared between users.</summary>
public sealed class ChromiumHost : IAsyncDisposable
{
    private readonly AsciiBrowserOptions _opt;
    private readonly ILogger<ChromiumHost> _log;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public ChromiumHost(IOptions<AsciiBrowserOptions> options, ILogger<ChromiumHost> log)
    {
        _opt = options.Value;
        _log = log;
    }

    public async Task<IBrowser> GetBrowserAsync()
    {
        if (_browser is { IsConnected: true }) return _browser;

        await _lock.WaitAsync();
        try
        {
            if (_browser is { IsConnected: true }) return _browser;

            // A configured folder wins; otherwise use the copy that "dotnet publish" puts next to the app, if there is one.
            var bundled = Path.Combine(AppContext.BaseDirectory, "chromium");
            var browsersPath = !string.IsNullOrWhiteSpace(_opt.BrowsersPath) ? _opt.BrowsersPath
                : Directory.Exists(bundled) ? bundled : null;
            if (browsersPath != null)
            {
                Environment.SetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH", browsersPath);
            }

            _playwright ??= await Playwright.CreateAsync();
            _browser = await LaunchAsync();
            _browser.Disconnected += (_, _) => _log.LogWarning("Chromium disconnected; it will be relaunched on next use.");
            return _browser;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<IBrowser> LaunchAsync()
    {
        var options = new BrowserTypeLaunchOptions { Headless = true };
        if (_opt.DisableSandbox) options.Args = new[] { "--no-sandbox" };

        try
        {
            return await _playwright!.Chromium.LaunchAsync(options);
        }
        catch (PlaywrightException ex) when (_opt.AutoInstallChromium && ex.Message.Contains("Executable doesn't exist"))
        {
            _log.LogWarning("Chromium is not installed yet; downloading it now (this happens once and can take a minute).");
            int code = await Task.Run(() => Microsoft.Playwright.Program.Main(new[] { "install", "chromium" }));
            if (code != 0)
            {
                throw new InvalidOperationException("Chromium download failed (exit code " + code + "). Run 'playwright install chromium' manually.", ex);
            }
            return await _playwright!.Chromium.LaunchAsync(options);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_browser != null) await _browser.CloseAsync();
        }
        catch
        {
            // shutting down anyway
        }
        _playwright?.Dispose();
    }
}
