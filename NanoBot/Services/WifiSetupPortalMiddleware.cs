using Microsoft.AspNetCore.Http;
using NanoBot.Util;

namespace NanoBot.Services;

/// <summary>
/// Captive portal for WiFi setup mode. While the setup hotspot is up, phones' connectivity checks (and
/// any request for another host, since the hotspot's DNS answers every name with the device's address)
/// are redirected to the /wifi page, and the rest of the web UI and API is blocked: the UI has no
/// authentication and the configuration API exposes the OpenAI key. Outside setup mode it does nothing.
/// </summary>
public class WifiSetupPortalMiddleware
{
    private static readonly string PortalUrl = $"http://{NmcliClient.HotspotAddress}/wifi";

    // Connectivity-check URLs of Android, Apple and Windows.
    private static readonly HashSet<string> ProbePaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/generate_204", "/gen_204",
        "/hotspot-detect.html", "/library/test/success.html",
        "/connecttest.txt", "/ncsi.txt", "/redirect"
    };

    private readonly RequestDelegate _next;
    private readonly IWifiProvisioningService _wifiProvisioningService;

    public WifiSetupPortalMiddleware(RequestDelegate next, IWifiProvisioningService wifiProvisioningService)
    {
        _next = next;
        _wifiProvisioningService = wifiProvisioningService;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!_wifiProvisioningService.IsSetupMode)
        {
            await _next(context);
            return;
        }

        // Any request (the setup page's polling, a phone's connectivity checks) keeps the open hotspot up.
        _wifiProvisioningService.NotePortalActivity();

        var path = context.Request.Path.Value ?? "/";

        if (ProbePaths.Contains(path) || context.Request.Host.Host != NmcliClient.HotspotAddress)
        {
            RedirectToPortal(context);
            return;
        }

        // The setup API, and the version shown in the page header (nothing sensitive).
        if (path.StartsWith("/api/Network/", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/System/Version", StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "Not available in WiFi setup mode." });
            return;
        }

        // The setup page itself and the static files it loads (index.html, /assets/*.js, images).
        if (path.Equals("/wifi", StringComparison.OrdinalIgnoreCase) || Path.HasExtension(path))
        {
            await _next(context);
            return;
        }

        RedirectToPortal(context);
    }

    private static void RedirectToPortal(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Redirect(PortalUrl);
    }
}
