using System.Text.Json;
using AsciiBrowser.Core.Models;
using AsciiBrowser.Core.Services;
using Microsoft.AspNetCore.SignalR;

namespace AsciiBrowser.Web.Hubs;

/// <summary>Real-time channel between a terminal page and its Chromium session. The page sends commands (navigate, click, type,
/// scroll...) and receives "frame" messages containing only the rows that changed.</summary>
public sealed class BrowserHub : Hub
{
    private readonly SessionManager _sessions;

    public BrowserHub(SessionManager sessions)
    {
        _sessions = sessions;
    }

    private string Sid
    {
        get
        {
            var sid = Context.GetHttpContext()?.Request.Query["sid"].ToString();
            if (!SessionManager.IsValidId(sid)) throw new HubException("Missing or invalid session id.");
            return sid!;
        }
    }

    /// <summary>Touch devices add their screen to the connection URL, so a new session is created at the right size.</summary>
    private DeviceProfile? Device
    {
        get
        {
            var query = Context.GetHttpContext()?.Request.Query;
            if (query == null || query["touch"] != "1") return null;
            if (!int.TryParse(query["w"], out var width) || !int.TryParse(query["h"], out var height)) return null;
            return new DeviceProfile(width, height, query["tablet"] == "1");
        }
    }

    public override async Task OnConnectedAsync()
    {
        var sid = Sid;
        await Groups.AddToGroupAsync(Context.ConnectionId, sid);
        _sessions.Connected(sid);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        var sid = Context.GetHttpContext()?.Request.Query["sid"].ToString();
        if (SessionManager.IsValidId(sid)) _sessions.Disconnected(sid!);
        return base.OnDisconnectedAsync(exception);
    }

    private async Task Run(Func<BrowserSession, Task>? action, bool force = false)
    {
        var sid = Sid;
        BrowserSession session;
        try
        {
            session = await _sessions.GetAsync(sid, Device);
        }
        catch (Exception ex)
        {
            var first = ex.Message.Split('\n')[0];
            await Clients.Caller.SendAsync("fatal", "Could not start Chromium: " + first);
            return;
        }

        var group = Clients.Group(sid);
        await session.RunAsync(action, force, p => group.SendAsync("frame", p));
    }

    // ---- commands from the page ---------------------------------------------------------------------------------

    /// <summary>First call from a desktop page after connecting (and after reconnecting), with the grid size that fits its
    /// window: sends a complete frame.</summary>
    public Task Hello(int cols, int rows) => Run(async s =>
    {
        await s.UseDeviceAsync(Device);
        await s.FitAsync(cols, rows);
    }, true);

    /// <summary>Used by desktop pages when their window changes size.</summary>
    public Task Size(int cols, int rows) => Run(s => s.FitAsync(cols, rows), true);

    /// <summary>Asks for a complete frame again, used when the page notices it missed an update.</summary>
    public Task Resync() => Run(null, true);

    /// <summary>Used by touch devices in place of Hello, and after rotating: the terminal area in CSS pixels.</summary>
    public Task Viewport(int width, int height) =>
        Run(s => s.UseDeviceAsync(Device is { } d ? d with { Width = width, Height = height } : null), true);

    public Task Navigate(string url) => Run(s => s.GotoAsync(url));

    public Task Nav(string action) => Run(s => s.HistoryAsync(action));

    public Task Click(string? rid, int row, int col) => Run(s => s.ClickAsync(rid, row, col));

    public Task SelectOption(string rid, int index) => Run(s => s.SelectAsync(rid, index));

    public Task KeyPress(string key) => Run(s => s.KeyAsync(key, null));

    public Task TypeText(string text) => Run(s => s.KeyAsync(null, text));

    public Task Scroll(int dy) => Run(s => s.ScrollAsync(dy));

    public Task Settings(JsonElement update) => Run(s => s.ApplySettingsAsync(update), true);
}
