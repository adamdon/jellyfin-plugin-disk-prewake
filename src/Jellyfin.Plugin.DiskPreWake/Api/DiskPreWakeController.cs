using System.Net.Mime;
using Jellyfin.Plugin.DiskPreWake.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.DiskPreWake.Api;

/// <summary>
/// Admin-only API endpoints powering the Disk Pre-Wake Dashboard status and manual test controls.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("DiskPreWake")]
[Produces(MediaTypeNames.Application.Json)]
public sealed class DiskPreWakeController : ControllerBase
{
    private readonly DiskWakeCoordinator _coordinator;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiskPreWakeController"/> class.
    /// </summary>
    /// <param name="coordinator">Disk wake coordinator.</param>
    public DiskPreWakeController(DiskWakeCoordinator coordinator)
    {
        _coordinator = coordinator;
    }

    /// <summary>
    /// Gets current Disk Pre-Wake telemetry and last wake status.
    /// </summary>
    /// <returns>Current status snapshot.</returns>
    [HttpGet("Status")]
    [ProducesResponseType(typeof(WakeStatusSnapshot), StatusCodes.Status200OK)]
    public ActionResult<WakeStatusSnapshot> GetStatus() => Ok(_coordinator.GetStatus());

    /// <summary>
    /// Triggers an immediate manual disk wake regardless of idle threshold or cooldown.
    /// </summary>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <returns>Measured wake result.</returns>
    [HttpPost("Test")]
    [ProducesResponseType(typeof(WakeResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<WakeResult>> TestWakeAsync(CancellationToken cancellationToken)
    {
        WakeResult result = await _coordinator.ForceWakeAsync(cancellationToken).ConfigureAwait(false);
        return Ok(result);
    }
}
