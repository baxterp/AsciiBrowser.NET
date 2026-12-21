using AsciiBrowser.Web.Hubs;
using AsciiBrowser.Core.Options;
using AsciiBrowser.Core.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace AsciiBrowser.Web.Services;

/// <summary>Closes idle sessions once a minute so Chromium contexts do not pile up.</summary>
public sealed class SessionReaper : BackgroundService
{
    private readonly SessionManager _sessions;
    private readonly ILogger<SessionReaper> _log;

    public SessionReaper(SessionManager sessions, ILogger<SessionReaper> log)
    {
        _sessions = sessions;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
            catch (OperationCanceledException) { break; }

            try { await _sessions.ReapAsync(); }
            catch (Exception ex) { _log.LogWarning(ex, "Session cleanup failed"); }
        }
    }
}

/// <summary>Watches every connected session for page changes (timers, scripts, animations) and pushes only the changed rows.
/// It never takes screenshots unless the DOM actually changed.</summary>
public sealed class FramePump : BackgroundService
{
    private readonly SessionManager _sessions;
    private readonly IHubContext<BrowserHub> _hub;
    private readonly AsciiBrowserOptions _opt;

    public FramePump(SessionManager sessions, IHubContext<BrowserHub> hub, IOptions<AsciiBrowserOptions> options)
    {
        _sessions = sessions;
        _hub = hub;
        _opt = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = TimeSpan.FromMilliseconds(Math.Max(500, _opt.FramePumpMs));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(delay, stoppingToken); }
            catch (OperationCanceledException) { break; }

            var tasks = _sessions.ActiveSessions().Select(s =>
            {
                var group = _hub.Clients.Group(s.Id);
                return s.PollAsync(p => group.SendAsync("frame", p, stoppingToken));
            });
            await Task.WhenAll(tasks);
        }
    }
}
