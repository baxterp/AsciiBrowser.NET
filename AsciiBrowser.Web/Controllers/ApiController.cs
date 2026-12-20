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

    [HttpGet("metrics")]
    public IActionResult Metrics() => Ok(_metrics.Snapshot(_sessions.Count));
}
