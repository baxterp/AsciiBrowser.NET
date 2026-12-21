using System.Collections.Concurrent;
using System.Text.Json;
using AsciiBrowser.Core.Models;
using AsciiBrowser.Core.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AsciiBrowser.Core.Services;

/// <summary>Where an engine delivers what a browsing session produces: one implementation per front end (a WebView2 bridge,
/// a SignalR connection...).</summary>
public interface IFrameSink
{
    Task SendFrameAsync(FramePayload frame, CancellationToken ct);

    /// <summary>The session could not start (for example Chromium is missing); the message is meant for the user.</summary>
    Task SendFatalAsync(string message, CancellationToken ct);
}

/// <summary>The whole ASCII browser behind one object, with no web server and no transport: sessions, the shared Chromium, idle
/// cleanup and the background pump that notices pages changing by themselves. A front end calls <see cref="Connect"/> and then
/// <see cref="BrowserConnection.InvokeAsync"/> with the same command names the page uses (Hello, Navigate, Click...).</summary>
public sealed class BrowserEngine : IAsyncDisposable
{
    private readonly SessionManager _sessions;
    private readonly ChromiumHost _chromium;
    private readonly AsciiBrowserOptions _opt;
    private readonly ILogger _log;
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<BrowserConnection, byte>> _connections = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly object _startLock = new();
    private Task[]? _workers;

    public RenderMetrics Metrics { get; }
    public int SessionCount => _sessions.Count;

    public BrowserEngine(AsciiBrowserOptions options, ILoggerFactory? loggerFactory = null)
        : this(Microsoft.Extensions.Options.Options.Create(options), new RenderMetrics(), loggerFactory ?? NullLoggerFactory.Instance)
    {
    }

    /// <summary>For dependency injection, sharing the metrics registered with the container.</summary>
    public BrowserEngine(IOptions<AsciiBrowserOptions> options, RenderMetrics metrics, ILoggerFactory loggerFactory)
    {
        _opt = options.Value;
        Metrics = metrics;
        _log = loggerFactory.CreateLogger<BrowserEngine>();
        _chromium = new ChromiumHost(options, loggerFactory.CreateLogger<ChromiumHost>());
        _sessions = new SessionManager(_chromium, options, metrics, loggerFactory.CreateLogger<SessionManager>());
    }

    /// <summary>Opens a connection for the session <paramref name="sid"/> (16 to 64 letters, digits, '-' or '_'). Several
    /// connections may share a session; each receives every frame. <paramref name="device"/> is null for a desktop.</summary>
    public BrowserConnection Connect(string sid, IFrameSink sink, DeviceProfile? device = null)
    {
        if (!SessionManager.IsValidId(sid)) throw new ArgumentException("Missing or invalid session id.", nameof(sid));
        EnsureWorkers();
        var connection = new BrowserConnection(this, sid, sink, device);
        _connections.GetOrAdd(sid, _ => new()).TryAdd(connection, 0);
        _sessions.Connected(sid);
        return connection;
    }

    internal void Disconnect(BrowserConnection connection)
    {
        if (_connections.TryGetValue(connection.Sid, out var set) && set.TryRemove(connection, out _))
            _sessions.Disconnected(connection.Sid);
    }

    internal Task<BrowserSession> GetSessionAsync(string sid, DeviceProfile? device) => _sessions.GetAsync(sid, device);

    internal Task BroadcastAsync(string sid, FramePayload frame, CancellationToken ct)
    {
        if (!_connections.TryGetValue(sid, out var set)) return Task.CompletedTask;
        return Task.WhenAll(set.Keys.Select(c => c.Sink.SendFrameAsync(frame, ct)));
    }

    /// <summary>Interrupts a page load. Separate from the connection's commands, which run one at a time.</summary>
    public void Stop(string sid) => _sessions.Stop(sid);

    /// <summary>The icon of the page the session is viewing, or null if it has none.</summary>
    public async Task<(byte[] Data, string Type)?> FaviconAsync(string sid)
    {
        if (!SessionManager.IsValidId(sid) || _sessions.Find(sid) is not { } session) return null;
        return await session.FaviconAsync();
    }

    public object MetricsSnapshot() => Metrics.Snapshot(_sessions.Count);

    // ---- background work ----------------------------------------------------------------------------------------

    private void EnsureWorkers()
    {
        if (_workers != null) return;
        lock (_startLock) _workers ??= new[] { Task.Run(ReapLoopAsync), Task.Run(PumpLoopAsync) };
    }

    /// <summary>Closes idle sessions once a minute so Chromium contexts do not pile up.</summary>
    private async Task ReapLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(1), _cts.Token); }
            catch (OperationCanceledException) { break; }

            try { await _sessions.ReapAsync(); }
            catch (Exception ex) { _log.LogWarning(ex, "Session cleanup failed"); }
        }
    }

    /// <summary>Watches every connected session for page changes (timers, scripts, animations) and sends only changed rows.</summary>
    private async Task PumpLoopAsync()
    {
        var delay = TimeSpan.FromMilliseconds(Math.Max(500, _opt.FramePumpMs));
        while (!_cts.IsCancellationRequested)
        {
            try { await Task.Delay(delay, _cts.Token); }
            catch (OperationCanceledException) { break; }

            try
            {
                await Task.WhenAll(_sessions.ActiveSessions().Select(s => s.PollAsync(p => BroadcastAsync(s.Id, p, _cts.Token))));
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Frame pump failed");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_workers != null)
        {
            try { await Task.WhenAll(_workers); } catch { /* cancelled */ }
        }
        foreach (var s in _connections.Keys) await _sessions.RemoveAsync(s);
        await _chromium.DisposeAsync();
        _cts.Dispose();
    }
}

/// <summary>One front end's link to a browsing session. Commands run strictly one at a time, in the order they were sent.</summary>
public sealed class BrowserConnection : IAsyncDisposable
{
    private static readonly JsonElement[] NoArgs = Array.Empty<JsonElement>();

    private readonly BrowserEngine _engine;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private DeviceProfile? _device;
    private int _disposed;

    internal BrowserConnection(BrowserEngine engine, string sid, IFrameSink sink, DeviceProfile? device)
    {
        _engine = engine;
        Sid = sid;
        Sink = sink;
        _device = device;
    }

    public string Sid { get; }
    internal IFrameSink Sink { get; }

    private static int Int(JsonElement[] a, int i) => a[i].GetInt32();
    private static string Str(JsonElement[] a, int i) => a[i].GetString() ?? "";

    /// <summary>Runs a command. Names and arguments are those of the page's hub calls: Hello(cols, rows), Size(cols, rows),
    /// Resync(), Viewport(width, height), Navigate(url), Nav(action), Click(rid, row, col), SelectOption(rid, index),
    /// KeyPress(key), TypeText(text), Scroll(dy), Settings(object). Failures reaching Chromium go to the sink as "fatal";
    /// a malformed command throws.</summary>
    public async Task InvokeAsync(string method, JsonElement[]? args = null)
    {
        var a = args ?? NoArgs;
        await _turn.WaitAsync(_cts.Token);
        try
        {
            await DispatchAsync(method, a);
        }
        finally
        {
            _turn.Release();
        }
    }

    private Task DispatchAsync(string method, JsonElement[] a)
    {
        {
            switch (method)
            {
                case "Hello": return Run(a, async s => { await s.UseDeviceAsync(_device); await s.FitAsync(Int(a, 0), Int(a, 1)); }, true);
                case "Size": return Run(a, s => s.FitAsync(Int(a, 0), Int(a, 1)), true);
                case "Resync": return Run(a, null, true);
                case "Viewport":
                    _device = _device is { } d ? d with { Width = Int(a, 0), Height = Int(a, 1) } : null;
                    return Run(a, s => s.UseDeviceAsync(_device), true);
                case "Navigate": return Run(a, s => s.GotoAsync(Str(a, 0)));
                case "Nav": return Run(a, s => s.HistoryAsync(Str(a, 0)));
                case "Click": return Run(a, s => s.ClickAsync(a[0].ValueKind == JsonValueKind.Null ? null : a[0].GetString(), Int(a, 1), Int(a, 2)));
                case "SelectOption": return Run(a, s => s.SelectAsync(Str(a, 0), Int(a, 1)));
                case "KeyPress": return Run(a, s => s.KeyAsync(Str(a, 0), null));
                case "TypeText": return Run(a, s => s.KeyAsync(null, Str(a, 0)));
                case "Scroll": return Run(a, s => s.ScrollAsync(Int(a, 0)));
                case "Settings": return Run(a, s => s.ApplySettingsAsync(a[0]), true);
                default: throw new ArgumentException("Unknown command: " + method);
            }
        }
    }

    private async Task Run(JsonElement[] args, Func<BrowserSession, Task>? action, bool force = false)
    {
        var ct = _cts.Token;
        BrowserSession session;
        try
        {
            session = await _engine.GetSessionAsync(Sid, _device);
        }
        catch (Exception ex)
        {
            await Sink.SendFatalAsync("Could not start Chromium: " + ex.Message.Split('\n')[0], ct);
            return;
        }
        await session.RunAsync(action, force, p => _engine.BroadcastAsync(Sid, p, ct));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        _engine.Disconnect(this);
    }
}
