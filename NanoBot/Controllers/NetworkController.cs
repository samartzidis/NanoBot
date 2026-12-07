using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NanoBot.Services;

namespace NanoBot.Controllers;

/// <summary>WiFi setup mode API, used by the /wifi page (the only API reachable in setup mode).</summary>
[ApiController]
[Route("api/[controller]")]
public class NetworkController : ControllerBase
{
    private readonly IWifiProvisioningService _wifiProvisioningService;

    public NetworkController(IWifiProvisioningService wifiProvisioningService)
    {
        _wifiProvisioningService = wifiProvisioningService;
    }

    public sealed record ConnectRequest(string Ssid, string Password, bool Hidden, string Pin);

    [HttpGet("Status")]
    public IActionResult Status() => Ok(new
    {
        setupMode = _wifiProvisioningService.IsSetupMode,
        ssid = _wifiProvisioningService.SetupSsid,
        lastError = _wifiProvisioningService.LastError,
        connecting = _wifiProvisioningService.IsConnecting
    });

    [HttpGet("Networks")]
    public IActionResult Networks() => Ok(_wifiProvisioningService.CachedNetworks
        .Select(n => new { ssid = n.Ssid, signal = n.Signal, secured = n.Secured }));

    [HttpPost("Connect")]
    public IActionResult Connect([FromBody] ConnectRequest request)
    {
        var ssid = request?.Ssid ?? string.Empty;
        var password = request?.Password ?? string.Empty;

        var ssidBytes = Encoding.UTF8.GetByteCount(ssid);
        if (ssidBytes < 1 || ssidBytes > 32 || ssid.Any(char.IsControl))
            return BadRequest(new { error = "The network name must be 1 to 32 bytes long." });

        if (password.Length > 0 && (password.Length < 8 || password.Length > 63 || password.Any(char.IsControl)))
            return BadRequest(new { error = "A WiFi password must be 8 to 63 characters long." });

        return _wifiProvisioningService.TryStartConnect(ssid, password, request?.Hidden ?? false, request?.Pin) switch
        {
            WifiConnectStartResult.Started => Accepted(new { status = "connecting" }),
            WifiConnectStartResult.NotInSetupMode => Conflict(new { error = "NanoBot is not in WiFi setup mode." }),
            WifiConnectStartResult.Busy => Conflict(new { error = "A connection attempt is already in progress." }),
            WifiConnectStartResult.WrongPin => StatusCode(StatusCodes.Status403Forbidden, new { error = "Wrong PIN. Press NanoBot's button to hear it again." }),
            _ => StatusCode(StatusCodes.Status403Forbidden, new { error = "Too many wrong PINs. NanoBot is saying a new PIN." })
        };
    }
}
