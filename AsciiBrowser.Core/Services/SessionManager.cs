using System.Collections.Concurrent;
using AsciiBrowser.Core.Models;
using AsciiBrowser.Core.Options;
using Microsoft.Extensions.Options;

namespace AsciiBrowser.Core.Services;

/// <summary>Creates, finds and expires browsing sessions. A session is keyed by the random id the page generates, and the
/// first access starts its isolated Chromium context.</summary>
public sealed class SessionManager
{
    private readonly ConcurrentDictionary<string, Lazy<Task<BrowserSession>>> _sessions = new();
    private readonly ConcurrentDictionary<string, int> _connections = new();
    private readonly ChromiumHost _chromium;
    private readonly AsciiBrowserOptions _opt;
    private readonly RenderMetrics _metrics;
    private readonly ILogger<SessionManager> _log;

    public SessionManager(ChromiumHost chromium, IOptions<AsciiBrowserOptions> options, RenderMetrics metrics, ILogger<SessionManager> log)
    {
        _chromium = chromium;
        _opt = options.Value;
        _metrics = metrics;
        _log = log;
    }

    public int Count => _sessions.Count;

    public static bool IsValidId(string? sid) =>
        !string.IsNullOrEmpty(sid) && sid.Length >= 16 && sid.Length <= 64 && sid.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');

    public async Task<BrowserSession> GetAsync(string sid, DeviceProfile? device)
    {
        var lazy = _sessions.GetOrAdd(sid, id => new Lazy<Task<BrowserSession>>(() => CreateAsync(id, device)));
        try
        {
            var session = await lazy.Value;
            session.Touch();
            return session;
        }
        catch
        {
            _sessions.TryRemove(sid, out _);
            throw;
        }
    }

    private async Task<BrowserSession> CreateAsync(string id, DeviceProfile? device)
    {
        await EvictIfFullAsync(id);
        var browser = await _chromium.GetBrowserAsync();
        return await BrowserSession.CreateAsync(id, browser, _opt, _metrics, _log, device);
    }

    private async Task EvictIfFullAsync(string keepId)
    {
        while (_sessions.Count > _opt.MaxSessions)
        {
            var oldest = _sessions
                .Where(kv => kv.Key != keepId && kv.Value.IsValueCreated && kv.Value.Value.IsCompletedSuccessfully)
                .Select(kv => kv.Value.Value.Result)
                .OrderBy(s => s.LastUsedUtc)
                .FirstOrDefault();
            if (oldest == null) return;
            await RemoveAsync(oldest.Id);
        }
    }

    public async Task RemoveAsync(string sid)
    {
        if (_sessions.TryRemove(sid, out var lazy) && lazy.IsValueCreated)
        {
            try
            {
                var session = await lazy.Value;
                await session.DisposeAsync();
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Error closing session {Sid}", sid);
            }
        }
    }

    /// <summary>The session with this id if it is already running; unlike <see cref="GetAsync"/> it never starts one.</summary>
    public BrowserSession? Find(string sid) =>
        _sessions.TryGetValue(sid, out var lazy) && lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully ? lazy.Value.Result : null;

    public void Stop(string sid)
    {
        if (_sessions.TryGetValue(sid, out var lazy) && lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully)
        {
            lazy.Value.Result.RequestStop();
        }
    }

    public void Connected(string sid) => _connections.AddOrUpdate(sid, 1, (_, n) => n + 1);

    public void Disconnected(string sid) => _connections.AddOrUpdate(sid, 0, (_, n) => Math.Max(0, n - 1));

    private bool HasConnections(string sid) => _connections.TryGetValue(sid, out var n) && n > 0;

    /// <summary>Sessions that currently have a page open in someone's browser (these get live updates).</summary>
    public IReadOnlyList<BrowserSession> ActiveSessions()
    {
        var list = new List<BrowserSession>();
        foreach (var kv in _sessions)
        {
            if (HasConnections(kv.Key) && kv.Value.IsValueCreated && kv.Value.Value.IsCompletedSuccessfully)
            {
                list.Add(kv.Value.Value.Result);
            }
        }
        return list;
    }

    /// <summary>Closes sessions nobody is connected to that have been idle longer than the configured time-to-live.</summary>
    public async Task ReapAsync()
    {
        var ttl = TimeSpan.FromMinutes(_opt.SessionTtlMinutes);
        foreach (var kv in _sessions)
        {
            if (HasConnections(kv.Key)) continue;
            if (!kv.Value.IsValueCreated || !kv.Value.Value.IsCompletedSuccessfully) continue;
            if (DateTime.UtcNow - kv.Value.Value.Result.LastUsedUtc > ttl)
            {
                await RemoveAsync(kv.Key);
            }
        }
    }
}
