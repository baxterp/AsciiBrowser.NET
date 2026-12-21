using AsciiBrowser.Core.Services;
using AsciiBrowser.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace AsciiBrowser.Web.Controllers;

[ApiController]
[Route("api")]
public class ApiController : ControllerBase
{
    private readonly SessionManager _sessions;
    private readonly RenderMetrics _metrics;

    public ApiController(SessionManager sessions, RenderMetrics metrics)
    {
        _sessions = sessions;
        _metrics = metrics;
    }

    /// <summary>Interrupts a page load. This is a plain HTTP call because the hub processes one command at a time.</summary>
    [HttpPost("stop")]
    public IActionResult Stop([FromQuery] string sid)
    {
        if (!SessionManager.IsValidId(sid)) return BadRequest();
        _sessions.Stop(sid);
        return Ok();
    }

    // A blank sheet. Answering "not found" instead would leave the previous page's icon showing.
    private const string PlainIcon = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'>" +
        "<path d='M3 1h7l3 3v11H3z' fill='#fff' stroke='#555'/><path d='M10 1v3h3' fill='none' stroke='#555'/></svg>";

    private ContentResult NoIcon() => Content(PlainIcon, "image/svg+xml");

    /// <summary>The icon of the page the session is viewing, or a plain one if it has none.</summary>
    [HttpGet("favicon")]
    public async Task<IActionResult> Favicon([FromQuery] string sid)
    {
        if (!SessionManager.IsValidId(sid)) return BadRequest();
        try
        {
            if (_sessions.Find(sid) is not { } session || await session.FaviconAsync() is not { } icon) return NoIcon();
            // The bytes come from another site: never let them run as a document of this one (an SVG can hold script).
            Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
            Response.Headers.XContentTypeOptions = "nosniff";
            return File(icon.Data, icon.Type);
        }
        catch (Exception)
        {
            return NoIcon();      // the page navigated away, the download failed, or the type made no sense
        }
    }

    [HttpGet("metrics")]
    public IActionResult Metrics() => Ok(_metrics.Snapshot(_sessions.Count));
}
