using System.Collections.Concurrent;
using System.Text.Json;
using AsciiBrowser.Core.Models;
using AsciiBrowser.Core.Services;
using Microsoft.AspNetCore.SignalR;

namespace AsciiBrowser.Web.Hubs;

/// <summary>Real-time channel between a terminal page and its Chromium session. The page sends commands (navigate, click, type,
/// scroll...) and receives "frame" messages containing only the rows that changed. All the work is done by the
/// <see cref="BrowserEngine"/>; this class only carries messages to and from it.</summary>
public sealed class BrowserHub : Hub
{
    private readonly BrowserEngine _engine;
    private readonly HubConnections _connections;

    public BrowserHub(BrowserEngine engine, HubConnections connections)
    {
        _engine = engine;
        _connections = connections;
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
        _connections.Add(Context.ConnectionId, _engine.Connect(sid, new ClientSink(Clients.Client(Context.ConnectionId)), Device));
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (_connections.Remove(Context.ConnectionId) is { } connection) await connection.DisposeAsync();
        await base.OnDisconnectedAsync(exception);
    }

    private Task Run(string method, params object?[] args)
    {
        if (!_connections.TryGet(Context.ConnectionId, out var connection)) throw new HubException("Not connected.");
        return connection.InvokeAsync(method, args.Select(a => JsonSerializer.SerializeToElement(a)).ToArray());
    }

    // ---- commands from the page ---------------------------------------------------------------------------------

    /// <summary>First call from a desktop page after connecting (and after reconnecting), with the grid size that fits its
    /// window: sends a complete frame.</summary>
    public Task Hello(int cols, int rows) => Run("Hello", cols, rows);

    /// <summary>Used by desktop pages when their window changes size.</summary>
    public Task Size(int cols, int rows) => Run("Size", cols, rows);

    /// <summary>Asks for a complete frame again, used when the page notices it missed an update.</summary>
    public Task Resync() => Run("Resync");

    /// <summary>Used by touch devices in place of Hello, and after rotating: the terminal area in CSS pixels.</summary>
    public Task Viewport(int width, int height) => Run("Viewport", width, height);

    public Task Navigate(string url) => Run("Navigate", url);

    public Task Nav(string action) => Run("Nav", action);

    public Task Click(string? rid, int row, int col) => Run("Click", rid, row, col);

    public Task SelectOption(string rid, int index) => Run("SelectOption", rid, index);

    public Task KeyPress(string key) => Run("KeyPress", key);

    public Task TypeText(string text) => Run("TypeText", text);

    public Task Scroll(int dy) => Run("Scroll", dy);

    public Task Settings(JsonElement update) => Run("Settings", update);

    private sealed class ClientSink : IFrameSink
    {
        private readonly IClientProxy _client;
        public ClientSink(IClientProxy client) => _client = client;

        public Task SendFrameAsync(FramePayload frame, CancellationToken ct) => _client.SendAsync("frame", frame, ct);

        public Task SendFatalAsync(string message, CancellationToken ct) => _client.SendAsync("fatal", message, ct);
    }
}

/// <summary>The engine connection belonging to each SignalR connection (hubs are created per call, so it is kept here).</summary>
public sealed class HubConnections
{
    private readonly ConcurrentDictionary<string, BrowserConnection> _map = new();

    public void Add(string id, BrowserConnection connection) => _map[id] = connection;

    public BrowserConnection? Remove(string id) => _map.TryRemove(id, out var c) ? c : null;

    public bool TryGet(string id, out BrowserConnection connection) => _map.TryGetValue(id, out connection!);
}
