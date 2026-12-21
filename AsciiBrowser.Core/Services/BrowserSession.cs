using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AsciiBrowser.Core.Models;
using AsciiBrowser.Core.Options;
using AsciiBrowser.Core.Rendering;
using Microsoft.Playwright;

namespace AsciiBrowser.Core.Services;

/// <summary>One user's browsing session: an isolated Chromium context plus the state needed to send incremental frames.
/// All public operations must run while holding <see cref="Gate"/> (RunAsync and PollAsync do that).</summary>
public sealed class BrowserSession : IAsyncDisposable
{
    private static readonly string ExtractScript = LoadExtractScript();
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
    private static readonly HashSet<string> AllowedKeys = new()
    {
        "Enter", "Backspace", "Tab", "Delete", "Escape", "Home", "End", "PageUp", "PageDown",
        "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Shift+Tab",
    };

    /// <summary>The most characters one image may use at higher detail (a 100 x 30 cell image at 2 x 2 is 12,000).</summary>
    private const int MaxDetailChars = 40_000;

    private const string StartHtml = @"<!doctype html><html><head><meta charset='utf-8'><title>ASCII Browser - Start</title>
<style>body{font:16px Arial,sans-serif;margin:16px;color:#222;background:#fff}h1{margin:0 0 8px}
.box{border:1px solid #444;padding:8px 16px;margin:12px 0}input[type=text]{width:360px}</style></head><body>
<h1>Welcome to ASCII Browser</h1>
<p>Type a URL or search term in the address bar above, or try one of these:</p>
<div class='box'><ul>
<li><a href='https://example.com'>Example Domain</a></li>
<li><a href='https://en.wikipedia.org/wiki/ASCII_art'>Wikipedia: ASCII art</a></li>
<li><a href='https://news.ycombinator.com'>Hacker News</a></li>
<li><a href='https://lite.cnn.com'>CNN Lite</a></li>
</ul></div>
<form action='https://duckduckgo.com/html/' method='get'><b>Search:</b>
<input type='text' name='q' placeholder='search the web'> <button type='submit'>Go</button></form>
</body></html>";

    private readonly IBrowser _browser;
    private readonly AsciiBrowserOptions _opt;
    private readonly RenderMetrics _metrics;
    private readonly ILogger _log;
    private readonly HashSet<IPage> _adopted = new();

    private DeviceProfile? _device;
    private IBrowserContext? _ctx;
    private IPage? _page;
    private IBrowserContext? _scratchCtx;
    private static readonly (int, int) DesktopSize = (new RenderSettings().Cols, new RenderSettings().Rows);
    private ImageSampler? _sampler;

    private volatile bool _stop;
    private int? _http;
    private string? _error;
    private double _navMs;
    private string? _lastHash;
    private int _frameId;
    private int _sentId = -1;
    private List<string> _sentRows = new();
    private HashSet<string> _sentImages = new();
    private Dictionary<string, Region> _regions = new();
    private ExtractResult? _meta;
    private TimingInfo _timing = new();
    private readonly Dictionary<string, ArtImage> _artCache = new();
    private readonly Queue<string> _artOrder = new();

    public string Id { get; }
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public RenderSettings Settings { get; } = new();
    public DateTime LastUsedUtc { get; private set; } = DateTime.UtcNow;

    private BrowserSession(string id, IBrowser browser, AsciiBrowserOptions opt, RenderMetrics metrics, ILogger log)
    {
        Id = id;
        _browser = browser;
        _opt = opt;
        _metrics = metrics;
        _log = log;
    }

    public static async Task<BrowserSession> CreateAsync(string id, IBrowser browser, AsciiBrowserOptions opt, RenderMetrics metrics, ILogger log, DeviceProfile? device)
    {
        var s = new BrowserSession(id, browser, opt, metrics, log);
        s._device = device;
        if (device != null) s.Settings.Fit(device.Cols, device.Rows);
        await s.OpenAsync();
        return s;
    }

    public void Touch() => LastUsedUtc = DateTime.UtcNow;
    public void RequestStop() => _stop = true;

    private static string LoadExtractScript()
    {
        var asm = typeof(BrowserSession).Assembly;
        var name = asm.GetManifestResourceNames().First(n => n.EndsWith("extract.js", StringComparison.OrdinalIgnoreCase));
        using var stream = asm.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = reader.ReadToEnd().Replace("\r\n", "\n").Split('\n');
        // Drop the leading comment lines so the text starts with the function itself.
        return string.Join("\n", lines.SkipWhile(l => l.TrimStart().StartsWith("//")));
    }

    // ---- lifecycle ----------------------------------------------------------------------------------------------

    private async Task OpenAsync()
    {
        await OpenContextAsync(null);

        // A separate context for the hidden scratch page, so it is never mistaken for a browsing tab.
        _scratchCtx = await _browser.NewContextAsync();
        var scratch = await _scratchCtx.NewPageAsync();
        await scratch.GotoAsync("about:blank");
        _sampler = new ImageSampler(scratch);

        await OpenStartPageAsync();
    }

    private async Task OpenContextAsync(string? storageState)
    {
        _ctx = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = Settings.Cols * CellMetrics.W, Height = Settings.Rows * CellMetrics.H },
            DeviceScaleFactor = 1,
            AcceptDownloads = false,
            Locale = "en-GB",
            StorageState = storageState,
            // IsMobile stays off: it lays pages without a viewport tag out wider than the screen, which the grid cannot show.
            HasTouch = _device != null,
            UserAgent = _device?.UserAgent(_browser.Version),
        });
        _ctx.Page += (_, p) => Adopt(p);
        Adopt(await _ctx.NewPageAsync());
    }

    /// <summary>Loads the configured start page, falling back to the built-in one if none is set or it cannot be reached.</summary>
    private async Task OpenStartPageAsync()
    {
        if (!string.IsNullOrWhiteSpace(_opt.StartUrl))
        {
            try
            {
                await GotoAsync(_opt.StartUrl);
                return;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Could not load the start page {Url}", _opt.StartUrl);
            }
        }
        await _page!.SetContentAsync(StartHtml);
    }

    private void Adopt(IPage page)
    {
        if (!_adopted.Add(page)) return;
        _page = page;
        page.Dialog += async (_, d) =>
        {
            try { await d.DismissAsync(); } catch { /* page already gone */ }
        };
        page.Response += (_, r) =>
        {
            try
            {
                if (r.Request.IsNavigationRequest && ReferenceEquals(r.Frame, page.MainFrame)) _http = r.Status;
            }
            catch { /* ignore */ }
        };
        page.Close += (_, _) => OnPageClosed(page);
    }

    private void OnPageClosed(IPage page)
    {
        if (!ReferenceEquals(page, _page) || _ctx == null) return;
        var alive = _ctx.Pages.LastOrDefault(p => !p.IsClosed);
        if (alive != null) _page = alive;
    }

    public async ValueTask DisposeAsync()
    {
        try { if (_ctx != null) await _ctx.CloseAsync(); } catch { /* ignore */ }
        try { if (_scratchCtx != null) await _scratchCtx.CloseAsync(); } catch { /* ignore */ }
        Gate.Dispose();
    }

    // ---- running operations -------------------------------------------------------------------------------------

    /// <summary>Runs an optional action, then renders and sends a frame, all while holding the session lock so frames stay in order.</summary>
    public async Task RunAsync(Func<BrowserSession, Task>? action, bool force, Func<FramePayload, Task> send)
    {
        await Gate.WaitAsync();
        try
        {
            Touch();
            _error = null;
            if (action != null)
            {
                try { await action(this); }
                catch (Exception ex) { _error = Brief(ex); }
            }

            FramePayload payload;
            try
            {
                payload = (await ProduceAsync(force, true))!;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Render failed for session {Id}", Id);
                payload = new FramePayload { Unchanged = true, Id = _sentId, Status = BuildStatus("Render failed: " + Brief(ex)) };
            }
            await send(payload);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Called by the background pump: sends a frame only if the page changed (script updates, animations, timers...).</summary>
    public async Task PollAsync(Func<FramePayload, Task> send)
    {
        if (!await Gate.WaitAsync(0)) return;     // busy with a user action
        try
        {
            var payload = await ProduceAsync(false, false);
            if (payload != null) await send(payload);
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Poll failed for session {Id}", Id);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string Brief(Exception ex)
    {
        var msg = ex.Message.Trim();
        var nl = msg.IndexOf('\n');
        if (nl >= 0) msg = msg.Substring(0, nl);
        return msg.Length > 200 ? msg.Substring(0, 200) : msg;
    }

    // ---- browser actions ----------------------------------------------------------------------------------------

    public static string NormalizeUrl(string text)
    {
        var t = text.Trim();
        if (Regex.IsMatch(t, @"^[a-zA-Z][a-zA-Z0-9+.\-]*://") || t.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return t;
        if (!t.Contains(' ') && (t.Contains('.') || t.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)))
        {
            var host = t.Split('/')[0].Split(':')[0];
            var local = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(host, @"^\d+\.\d+\.\d+\.\d+$");
            return (local ? "http://" : "https://") + t;
        }
        return "https://duckduckgo.com/html/?q=" + Uri.EscapeDataString(t).Replace("%20", "+");
    }

    private async Task<bool> WaitStateAsync(LoadState state, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (_stop)
            {
                try { await _page!.EvaluateAsync("window.stop()"); } catch { /* ignore */ }
                return false;
            }
            try
            {
                await _page!.WaitForLoadStateAsync(state, new PageWaitForLoadStateOptions { Timeout = 250 });
                return true;
            }
            catch (PlaywrightException ex) when (ex.Message.Contains("Timeout", StringComparison.OrdinalIgnoreCase))
            {
                // not there yet; check the stop flag and try again
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    private async Task SettleAsync(double timeoutSeconds, double idleSeconds)
    {
        if (await WaitStateAsync(LoadState.DOMContentLoaded, timeoutSeconds))
        {
            await WaitStateAsync(LoadState.Load, idleSeconds);
        }
        if (!_stop) await _page!.WaitForTimeoutAsync(200);    // let lazy content and layout settle
    }

    public async Task GotoAsync(string url)
    {
        var sw = Stopwatch.StartNew();
        _stop = false;
        _http = null;
        await _page!.GotoAsync(NormalizeUrl(url), new PageGotoOptions
        {
            WaitUntil = WaitUntilState.Commit,
            Timeout = _opt.NavTimeoutSeconds * 1000f,
        });
        await SettleAsync(_opt.NavTimeoutSeconds, 2.5);
        _navMs = sw.Elapsed.TotalMilliseconds;
        _metrics.AddNavigation(_navMs);
    }

    public async Task HistoryAsync(string action)
    {
        var sw = Stopwatch.StartNew();
        _stop = false;
        var commit = WaitUntilState.Commit;
        switch (action)
        {
            case "back": await _page!.GoBackAsync(new PageGoBackOptions { WaitUntil = commit, Timeout = 15000 }); break;
            case "forward": await _page!.GoForwardAsync(new PageGoForwardOptions { WaitUntil = commit, Timeout = 15000 }); break;
            case "reload": await _page!.ReloadAsync(new PageReloadOptions { WaitUntil = commit, Timeout = 15000 }); break;
            default: return;
        }
        await SettleAsync(_opt.NavTimeoutSeconds, 2.5);
        _navMs = sw.Elapsed.TotalMilliseconds;
        _metrics.AddNavigation(_navMs);
    }

    /// <summary>Clicks a rendered region (real mouse events at the element's position) or a raw cell position.</summary>
    public async Task ClickAsync(string? rid, int row, int col)
    {
        double x, y;
        if (rid != null && _regions.TryGetValue(rid, out var region))
        {
            x = region.X;
            y = region.Y;
        }
        else
        {
            x = col * CellMetrics.W + CellMetrics.W / 2.0;
            y = row * CellMetrics.H + CellMetrics.H / 2.0;
        }
        if (_device != null) await _page!.Touchscreen.TapAsync((float)x, (float)y);
        else await _page!.Mouse.ClickAsync((float)x, (float)y);
        await _page.WaitForTimeoutAsync(250);
        await SettleAsync(6, 1.5);
    }

    public async Task KeyAsync(string? key, string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            if (text.Length > 200) text = text.Substring(0, 200);
            await _page!.Keyboard.TypeAsync(text);
        }
        else if (key != null && AllowedKeys.Contains(key))
        {
            await _page!.Keyboard.PressAsync(key);
        }
        else
        {
            return;
        }
        await _page.WaitForTimeoutAsync(150);
        if (key == "Enter") await SettleAsync(6, 1.5);
    }

    public async Task ScrollAsync(int dy)
    {
        dy = Math.Clamp(dy, -100000, 100000);
        await _page!.Mouse.MoveAsync(Settings.Cols * CellMetrics.W / 2f, Settings.Rows * CellMetrics.H / 2f);
        await _page.Mouse.WheelAsync(0, dy);
        await _page.WaitForTimeoutAsync(120);
    }

    public async Task SelectAsync(string rid, int index)
    {
        if (!_regions.TryGetValue(rid, out var region) || region.Kind != "select") return;
        await _page!.EvaluateAsync(
            @"([x, y, i]) => {
                const e = document.elementFromPoint(x, y);
                const s = e && e.closest('select');
                if (!s) return false;
                s.selectedIndex = i;
                s.dispatchEvent(new Event('input', { bubbles: true }));
                s.dispatchEvent(new Event('change', { bubbles: true }));
                return true;
            }",
            new double[] { region.X, region.Y, index });
        await _page.WaitForTimeoutAsync(200);
    }

    public Task ApplySettingsAsync(JsonElement update)
    {
        Settings.Apply(update);
        return Task.CompletedTask;
    }

    /// <summary>Fits the grid to a desktop window. Touch devices are sized from their <see cref="DeviceProfile"/> instead.</summary>
    public async Task FitAsync(int cols, int rows)
    {
        if (_device == null && Settings.Fit(Math.Clamp(cols, 40, 400), Math.Clamp(rows, 12, 200))) await ResizeViewportAsync();
    }

    /// <summary>Matches the browser to the device now showing this session (null for a desktop). A new size, such as after a
    /// rotation, only resizes. Changing between desktop and touch (e.g. DevTools device mode) needs a new browser context, because
    /// the user agent and touch support are fixed when one is created; cookies and the current address are carried over.</summary>
    public async Task UseDeviceAsync(DeviceProfile? device)
    {
        bool sameKind = (device == null) == (_device == null);
        _device = device;
        var (cols, rows) = device != null ? (device.Cols, device.Rows) : sameKind ? (Settings.Cols, Settings.Rows) : DesktopSize;
        bool resized = Settings.Fit(cols, rows);
        if (sameKind)
        {
            if (resized) await ResizeViewportAsync();
            return;
        }

        var url = _page!.Url;
        var old = _ctx!;
        var storage = await old.StorageStateAsync();
        _ctx = null;                    // so closing the old pages is not treated as a tab closing
        await old.CloseAsync();
        await OpenContextAsync(storage);
        if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase) || url.StartsWith("file", StringComparison.OrdinalIgnoreCase))
            await GotoAsync(url);
        else
            await OpenStartPageAsync();
    }

    private async Task ResizeViewportAsync()
    {
        await _page!.SetViewportSizeAsync(Settings.Cols * CellMetrics.W, Settings.Rows * CellMetrics.H);
        await _page.WaitForTimeoutAsync(200);
    }

    /// <summary>The icon of the page being viewed, fetched with the session's cookies, or null if it has none.</summary>
    public async Task<(byte[] Data, string Type)?> FaviconAsync()
    {
        const int MaxBytes = 1_000_000;
        IBrowserContext? context;
        string href;
        await Gate.WaitAsync();
        try
        {
            context = _ctx;
            // Only web pages: nothing is read from disk for a file:// page.
            if (context == null || _page == null || !_page.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
            href = await _page.EvaluateAsync<string>(
                @"() => document.querySelector('link[rel~=""icon""]')?.href || new URL('/favicon.ico', location.href).href");
        }
        finally
        {
            Gate.Release();
        }

        // Downloaded outside the lock, so a slow icon does not hold up clicks and typing.
        if (href.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            var comma = href.IndexOf(',');
            if (comma < 0 || href.Length > MaxBytes) return null;
            var header = href[5..comma];
            var body = href[(comma + 1)..];
            var data = header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                ? Convert.FromBase64String(Uri.UnescapeDataString(body))
                : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(body));
            return (data, header.Split(';')[0]);
        }
        if (!href.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;

        var response = await context.APIRequest.GetAsync(href, new APIRequestContextOptions { Timeout = 5000 });
        try
        {
            if (!response.Ok || !response.Headers.TryGetValue("content-type", out var type) ||
                !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;
            var data = await response.BodyAsync();
            return data.Length is > 0 and <= MaxBytes ? (data, type) : null;
        }
        finally
        {
            await response.DisposeAsync();
        }
    }

    // ---- frame production ---------------------------------------------------------------------------------------

    private async Task<string> ExtractJsonAsync()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await _page!.EvaluateAsync<string>(ExtractScript, new { cw = CellMetrics.W, ch = CellMetrics.H });
            }
            catch (PlaywrightException ex) when (attempt < 3 &&
                (ex.Message.Contains("context was destroyed", StringComparison.OrdinalIgnoreCase) ||
                 ex.Message.Contains("navigat", StringComparison.OrdinalIgnoreCase)))
            {
                await WaitStateAsync(LoadState.DOMContentLoaded, 5);     // a navigation swapped the document under us
            }
        }
    }

    private static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    private sealed class ShotInfo
    {
        public bool Loaded;
        public int Width;
        public int Height;
    }

    private async Task<Dictionary<ExtractItem, ArtImage>> BuildArtAsync(ExtractResult data, RenderSettings cfg, Stopwatch artTimer)
    {
        var art = new Dictionary<ExtractItem, ArtImage>();
        if (cfg.Mode == "semantic") return art;

        var shot = new ShotInfo();

        foreach (var it in data.Items)
        {
            if (it.T != "vis") continue;
            if (it.Tag == "img" && !it.Loaded) continue;

            var (r0, c0, dr, dc) = AsciiRenderer.CellSpan(it);
            int nr = dr + 1;
            int nc = Math.Min(dc + 1, cfg.Cols - c0);
            if (nr <= 0 || nc <= 0 || nr * nc > 400 * 200) continue;

            // Detail: each cell is drawn as k x k smaller characters. Large images drop back a step so a frame stays cheap.
            int k = Math.Clamp(cfg.Detail, 1, 3);
            while (k > 1 && (long)nr * nc * k * k > MaxDetailChars) k--;
            var (sx, sy) = ImageAscii.SamplesPerCell(cfg, k);

            bool light = ImageAscii.IsLight(BackgroundBehind(data, it));

            bool clipped = it.Cut || it.X < 0 || it.Y < 0 || it.X + it.W > cfg.Cols * CellMetrics.W || it.Y + it.H > cfg.Rows * CellMetrics.H;
            string? key = null;
            if (it.Tag == "img" && !string.IsNullOrEmpty(it.Src) && !clipped)
            {
                key = string.Join("|", it.Src, nr, nc, cfg.Palette, cfg.Charset, cfg.Color, light, cfg.Brightness, cfg.Contrast, cfg.Invert, k);
                if (_artCache.TryGetValue(key, out var cached))
                {
                    _metrics.AddCache(true);
                    art[it] = cached;
                    continue;
                }
                _metrics.AddCache(false);
            }

            artTimer.Start();
            try
            {
                if (!shot.Loaded)
                {
                    var png = await _page!.ScreenshotAsync(new PageScreenshotOptions { Type = ScreenshotType.Png });
                    var size = await _sampler!.LoadAsync(png);
                    shot.Loaded = true; shot.Width = size.Width; shot.Height = size.Height;
                }

                double x0 = Math.Max(0, Math.Floor(it.X)), y0 = Math.Max(0, Math.Floor(it.Y));
                double x1 = Math.Min(shot.Width, Math.Floor(it.X + it.W)), y1 = Math.Min(shot.Height, Math.Floor(it.Y + it.H));
                if (x1 <= x0 || y1 <= y0) continue;

                var px = await _sampler!.SampleAsync(x0, y0, x1 - x0, y1 - y0, nc * k * sx, nr * k * sy);
                var cells = new ArtImage(ImageAscii.Convert(px, nc * k, nr * k, cfg, light, k), k);
                art[it] = cells;

                if (key != null)
                {
                    _artCache[key] = cells;
                    _artOrder.Enqueue(key);
                    while (_artOrder.Count > 150) _artCache.Remove(_artOrder.Dequeue());
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Image conversion failed");
            }
            finally
            {
                artTimer.Stop();
            }
        }
        return art;
    }

    /// <summary>The background colour an image sits on: the last one painted under its centre, else the page's.</summary>
    private static string? BackgroundBehind(ExtractResult data, ExtractItem image)
    {
        double x = image.X + image.W / 2, y = image.Y + image.H / 2;
        var colour = data.PageBg;
        foreach (var it in data.Items)
        {
            if (ReferenceEquals(it, image)) break;
            if (it.T == "bg" && x >= it.X && x < it.X + it.W && y >= it.Y && y < it.Y + it.H) colour = it.C;
        }
        return colour;
    }

    private async Task<AsciiGrid?> SnapshotAsync(bool force)
    {
        var cfg = Settings.Clone();
        var sw = Stopwatch.StartNew();
        string json = await ExtractJsonAsync();
        double extractMs = sw.Elapsed.TotalMilliseconds;

        string hash = Sha(json + JsonSerializer.Serialize(cfg) + _http + "|" + _error);
        if (!force && hash == _lastHash) return null;
        _lastHash = hash;

        var data = JsonSerializer.Deserialize<ExtractResult>(json, JsonOpts) ?? new ExtractResult();
        _meta = data;

        var composeTimer = Stopwatch.StartNew();
        var artTimer = new Stopwatch();
        AsciiGrid grid;

        if (cfg.Mode == "screenshot")
        {
            artTimer.Start();
            var png = await _page!.ScreenshotAsync(new PageScreenshotOptions { Type = ScreenshotType.Png });
            var size = await _sampler!.LoadAsync(png);
            var (sx, sy) = ImageAscii.SamplesPerCell(cfg);
            var px = await _sampler.SampleAsync(0, 0, size.Width, size.Height, cfg.Cols * sx, cfg.Rows * sy);
            var cells = ImageAscii.Convert(px, cfg.Cols, cfg.Rows, cfg, ImageAscii.IsLight(data.PageBg));
            artTimer.Stop();

            grid = new AsciiGrid(cfg.Cols, cfg.Rows, cfg.Charset == "ascii", cfg.Color == "rgb");
            for (int r = 0; r < cfg.Rows; r++)
            {
                for (int c = 0; c < cfg.Cols; c++)
                {
                    var cell = grid.Cells[r][c];
                    cell.Ch = cells[r][c].Ch;
                    cell.Fg = grid.Fg(cells[r][c].Hex);
                    cell.Bg = grid.Fg(cells[r][c].BgHex);
                    cell.K = 1;
                }
            }
        }
        else
        {
            var art = await BuildArtAsync(data, cfg, artTimer);
            grid = AsciiRenderer.Compose(data, cfg, art);
        }

        double artMs = artTimer.Elapsed.TotalMilliseconds;
        double composeMs = Math.Max(0, composeTimer.Elapsed.TotalMilliseconds - artMs);
        _metrics.AddFrame(extractMs, artMs, composeMs);
        _timing = new TimingInfo { Extract = (long)extractMs, Compose = (long)composeMs, Art = (long)artMs };
        _regions = grid.Regions;
        return grid;
    }

    private StatusInfo BuildStatus(string? errorOverride = null)
    {
        return new StatusInfo
        {
            Url = _meta?.Url,
            Title = _meta?.Title,
            ScrollY = _meta?.ScrollY ?? 0,
            ScrollMax = _meta?.ScrollMax ?? 0,
            Editable = _meta?.Editable ?? false,
            Bg = Settings.Color == "rgb" ? _meta?.PageBg : null,
            Http = _http,
            NavMs = (long)_navMs,
            Timing = _timing,
            Mode = Settings.Mode,
            Cols = Settings.Cols,
            Error = errorOverride ?? _error,
            Cfg = Settings.Clone(),
        };
    }

    private async Task<FramePayload?> ProduceAsync(bool force, bool statusIfUnchanged)
    {
        var grid = await SnapshotAsync(force);
        if (grid == null)
        {
            return statusIfUnchanged
                ? new FramePayload { Unchanged = true, Id = _sentId, Status = BuildStatus() }
                : null;
        }

        var rows = AsciiRenderer.ToRows(grid);
        var serialised = rows.Select(r => JsonSerializer.Serialize(r)).ToList();
        bool full = force || serialised.Count != _sentRows.Count;

        var changed = new Dictionary<int, List<object?[]>>();
        for (int i = 0; i < rows.Count; i++)
        {
            if (full || serialised[i] != _sentRows[i]) changed[i] = rows[i];
        }
        _sentRows = serialised;
        _frameId++;
        _sentId = _frameId;

        var regions = new Dictionary<string, RegionInfo>();
        foreach (var kv in grid.Regions)
        {
            regions[kv.Key] = new RegionInfo { K = kv.Value.Kind, Href = kv.Value.Href, Opts = kv.Value.Opts, Sel = kv.Value.Sel };
        }

        // Pictures in a smaller font: the page keeps the ones it has by key, so a picture's lines are only sent once.
        var imgs = new List<ImageOverlay>();
        var sentNow = new HashSet<string>();
        int imageBytes = 0;
        foreach (var o in grid.Overlays)
        {
            var key = Sha(JsonSerializer.Serialize(o.Lines))[..16];
            bool known = !full && _sentImages.Contains(key);
            sentNow.Add(key);
            imgs.Add(new ImageOverlay { Key = key, R = o.R, C = o.C, Rows = o.Rows, Cols = o.Cols, K = o.K, Lines = known ? null : o.Lines });
            if (!known) imageBytes += o.Lines.Sum(l => l.Sum(run => ((string)run[0]!).Length));
        }
        _sentImages = sentNow;

        int bytes = changed.Values.Sum(r => r.Sum(run => ((string)run[0]!).Length)) + imageBytes;
        _metrics.AddFrameBytes(bytes);

        return new FramePayload
        {
            Id = _frameId,
            Full = full,
            Rows = changed,
            Regions = regions,
            Imgs = imgs,
            Cols = Settings.Cols,
            NRows = Settings.Rows,
            Bytes = bytes,
            Status = BuildStatus(),
        };
    }
}
