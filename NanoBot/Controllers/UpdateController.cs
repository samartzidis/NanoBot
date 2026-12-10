using Microsoft.AspNetCore.Mvc;
using NanoBot.Services;

namespace NanoBot.Controllers;

/// <summary>
/// Software updates from the GitHub releases (see <see cref="SoftwareUpdateService"/>).
/// Blocked in WiFi setup mode like the rest of the API.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class UpdateController : ControllerBase
{
    private readonly ISoftwareUpdateService _updateService;

    public UpdateController(ISoftwareUpdateService updateService)
    {
        _updateService = updateService;
    }

    [HttpGet("Status")]
    public IActionResult Status() => Ok(_updateService.GetStatus());

    /// <summary>Checks GitHub for the latest release; a recent check is reused unless force is set.</summary>
    [HttpPost("Check")]
    public async Task<IActionResult> Check([FromQuery] bool force, CancellationToken cancellationToken) =>
        Ok(await _updateService.CheckAsync(force, cancellationToken));

    public sealed record InstallRequest(string Version);

    /// <summary>Starts installing the latest release; the version must match it. Progress via Status.</summary>
    [HttpPost("Install")]
    public IActionResult Install([FromBody] InstallRequest request)
    {
        var result = _updateService.TryStartInstall(request?.Version, out var error);
        return result == SoftwareUpdateStartResult.Started
            ? Accepted(_updateService.GetStatus())
            : Conflict(new { error, result });
    }
}
