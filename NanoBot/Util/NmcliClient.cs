using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace NanoBot.Util;

/// <summary>A WiFi network seen in a scan. <see cref="Signal"/> is 0-100.</summary>
public sealed record WifiNetwork(string Ssid, int Signal, bool Secured);

/// <summary>
/// The NetworkManager operations WiFi setup mode needs. Implemented with the nmcli command line;
/// behind an interface so the setup logic can run against a fake.
/// </summary>
public interface INetworkManagerClient
{
    Task<bool> IsRunningAsync(CancellationToken cancellationToken);

    /// <summary>
    /// False while NetworkManager is still bringing up its saved connections after it started (what
    /// NetworkManager-wait-online waits for); true once it is done, whether or not they connected.
    /// </summary>
    Task<bool> IsStartupCompleteAsync(CancellationToken cancellationToken);

    /// <summary>The first WiFi device (e.g. wlan0), or null if there is none.</summary>
    Task<string> GetWifiDeviceAsync(CancellationToken cancellationToken);

    /// <summary>
    /// True when a WiFi or ethernet device is connected to a network. The setup hotspot itself does not
    /// count. Internet access is deliberately not checked: a router that is up while the internet is down
    /// is not something new WiFi credentials would fix.
    /// </summary>
    Task<bool> IsOnlineAsync(CancellationToken cancellationToken);

    /// <summary>Scans for networks: one entry per SSID (strongest first), hidden networks left out.</summary>
    Task<IReadOnlyList<WifiNetwork>> ScanAsync(string device, CancellationToken cancellationToken);

    /// <summary>Starts the open setup hotspot at <see cref="NmcliClient.HotspotAddress"/>. Throws on failure.</summary>
    Task StartHotspotAsync(string device, string ssid, CancellationToken cancellationToken);

    /// <summary>Stops the setup hotspot if it is up.</summary>
    Task StopHotspotAsync(CancellationToken cancellationToken);

    /// <summary>Removes a temporary connect-attempt profile left behind by a crash.</summary>
    Task DeleteCandidateAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Joins a network through a temporary profile, so a mistyped password never touches an existing,
    /// working profile for the same network. Returns null on success, otherwise the error text.
    /// </summary>
    Task<string> ConnectAsync(string device, string ssid, string password, CancellationToken cancellationToken);

    /// <summary>The device's IPv4 address without prefix length, or null.</summary>
    Task<string> GetIpv4Async(string device, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes every saved WiFi network profile (with its password) except the setup hotspot's; the
    /// active one disconnects. Returns how many were deleted; failures are logged.
    /// </summary>
    Task<int> DeleteSavedWifiNetworksAsync(CancellationToken cancellationToken);

    /// <summary>Last 4 hex digits of the device's MAC address (upper case), used in the hotspot name.</summary>
    string GetMacSuffix(string device);
}

/// <summary>
/// nmcli-based <see cref="INetworkManagerClient"/>. Read-only queries run nmcli directly; changes run
/// "sudo -n nmcli": NanoBot runs as root (see the README), where sudo just runs nmcli; a non-root user
/// would need a NOPASSWD sudoers rule for /usr/bin/nmcli, since the target images have no polkit to
/// authorise network changes. Arguments are always
/// passed as an argument list, never through a shell, so SSIDs and passwords cannot inject commands.
/// </summary>
public sealed class NmcliClient : INetworkManagerClient
{
    public const string HotspotProfile = "nanobot-setup";
    public const string CandidateProfile = "nanobot-candidate";
    public const string HotspotAddress = "10.42.0.1";

    private const string NmcliPath = "/usr/bin/nmcli";
    private const string SudoPath = "/usr/bin/sudo";

    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ChangeTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ActivateTimeout = TimeSpan.FromSeconds(45);

    // Arguments whose following value is a secret and must never be logged.
    private static readonly HashSet<string> SecretArguments = ["wifi-sec.psk", "password"];

    private readonly ILogger<NmcliClient> _logger;

    public NmcliClient(ILogger<NmcliClient> logger)
    {
        _logger = logger;
    }

    public async Task<bool> IsRunningAsync(CancellationToken cancellationToken)
    {
        try
        {
            var result = await RunAsync(false, QueryTimeout, cancellationToken, "-t", "-f", "RUNNING", "general");
            return result.Success && result.Output == "running";
        }
        catch (Win32Exception)
        {
            return false; // nmcli not installed
        }
    }

    public async Task<bool> IsStartupCompleteAsync(CancellationToken cancellationToken)
    {
        // A failed query must not hold start-up back, so only an explicit "starting" means not done.
        var result = await RunAsync(false, QueryTimeout, cancellationToken, "-t", "-f", "STARTUP", "general");
        return !result.Success || result.Output != "starting";
    }

    public async Task<string> GetWifiDeviceAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(false, QueryTimeout, cancellationToken, "-t", "-f", "DEVICE,TYPE", "device");
        return Rows(result).FirstOrDefault(r => r.Length >= 2 && r[1] == "wifi")?[0];
    }

    public async Task<bool> IsOnlineAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(false, QueryTimeout, cancellationToken, "-t", "-f", "TYPE,STATE,CONNECTION", "device");
        if (!result.Success)
            throw new InvalidOperationException($"nmcli device status failed: {result.Error}");

        // While the hotspot runs, the WiFi device also reports "connected" (to the hotspot profile).
        return Rows(result).Any(r => r.Length >= 3
            && (r[0] == "wifi" || r[0] == "ethernet")
            && r[1] == "connected"
            && r[2] != HotspotProfile);
    }

    public async Task<IReadOnlyList<WifiNetwork>> ScanAsync(string device, CancellationToken cancellationToken)
    {
        // Scanning needs authorisation, hence sudo; "--rescan yes" waits for a fresh scan.
        var result = await RunAsync(true, ScanTimeout, cancellationToken,
            "-t", "-f", "SSID,SIGNAL,SECURITY", "device", "wifi", "list", "ifname", device, "--rescan", "yes");
        if (!result.Success)
        {
            _logger.LogWarning($"WiFi scan failed: {result.Error}");
            return [];
        }

        return Rows(result)
            .Where(r => r.Length >= 3 && !string.IsNullOrEmpty(r[0]))
            .Select(r => new WifiNetwork(
                r[0],
                int.TryParse(r[1], out var signal) ? signal : 0,
                !string.IsNullOrEmpty(r[2]) && r[2] != "--"))
            .GroupBy(n => n.Ssid)
            .Select(g => g.MaxBy(n => n.Signal))
            .OrderByDescending(n => n.Signal)
            .ToList();
    }

    public async Task StartHotspotAsync(string device, string ssid, CancellationToken cancellationToken)
    {
        await RunAsync(true, ChangeTimeout, cancellationToken, "connection", "delete", HotspotProfile); // may not exist

        // Open (no WiFi password): the Orange Pi Zero 2W's Unisoc UWE5622 driver (sprdwl_ng) cannot run a
        // secured hotspot through NetworkManager. With default WPA2 settings the hotspot fails to start
        // (the driver rejects the PMF key, "set_key default failed; err=-95"), WPA/TKIP fails to start too,
        // and WPA2 with PMF off starts but the driver never reports a joining phone, so the handshake never
        // begins. Instead the setup page asks for the spoken PIN, and the hotspot turns itself off when
        // unused. 2.4 GHz (bg) is joinable by every phone.
        var add = await RunAsync(true, ChangeTimeout, cancellationToken,
            "connection", "add", "type", "wifi", "ifname", device, "con-name", HotspotProfile,
            "autoconnect", "no", "ssid", ssid,
            "802-11-wireless.mode", "ap", "802-11-wireless.band", "bg",
            "ipv4.method", "shared", "ipv4.addresses", HotspotAddress + "/24", "ipv6.method", "disabled");
        if (!add.Success)
            throw new InvalidOperationException($"Could not create the setup hotspot: {add.Error}");

        var up = await RunAsync(true, ActivateTimeout, cancellationToken, "--wait", "30", "connection", "up", HotspotProfile);
        if (!up.Success)
            throw new InvalidOperationException($"Could not start the setup hotspot: {up.Error}");
    }

    public async Task StopHotspotAsync(CancellationToken cancellationToken)
    {
        // Fails harmlessly when the hotspot is not active.
        await RunAsync(true, ChangeTimeout, cancellationToken, "connection", "down", HotspotProfile);
    }

    public async Task DeleteCandidateAsync(CancellationToken cancellationToken)
    {
        await RunAsync(true, ChangeTimeout, cancellationToken, "connection", "delete", CandidateProfile);
    }

    public async Task<string> ConnectAsync(string device, string ssid, string password, CancellationToken cancellationToken)
    {
        await DeleteCandidateAsync(cancellationToken);

        var args = new List<string>
        {
            "connection", "add", "type", "wifi", "ifname", device, "con-name", CandidateProfile, "ssid", ssid
        };
        if (!string.IsNullOrEmpty(password))
            args.AddRange(["wifi-sec.key-mgmt", "wpa-psk", "wifi-sec.psk", password]);

        var add = await RunAsync(true, ChangeTimeout, cancellationToken, args.ToArray());
        if (!add.Success)
            return CleanError(add.Error);

        var up = await RunAsync(true, ActivateTimeout, cancellationToken, "--wait", "30", "connection", "up", CandidateProfile);
        if (!up.Success)
        {
            await DeleteCandidateAsync(cancellationToken);
            return CleanError(up.Error);
        }

        // It works: drop older profiles for the same network (they may hold an outdated password),
        // then give the new profile the network's name. Failures here are cosmetic, so only log them.
        foreach (var uuid in await GetWifiProfileUuidsAsync(ssid, cancellationToken))
        {
            var delete = await RunAsync(true, ChangeTimeout, cancellationToken, "connection", "delete", "uuid", uuid);
            if (!delete.Success)
                _logger.LogWarning($"Could not delete the old profile {uuid} for network '{ssid}': {delete.Error}");
        }

        var rename = await RunAsync(true, ChangeTimeout, cancellationToken,
            "connection", "modify", CandidateProfile, "connection.id", ssid);
        if (!rename.Success)
            _logger.LogWarning($"Could not rename the new profile for network '{ssid}': {rename.Error}");

        return null;
    }

    public async Task<string> GetIpv4Async(string device, CancellationToken cancellationToken)
    {
        var result = await RunAsync(false, QueryTimeout, cancellationToken, "-g", "IP4.ADDRESS", "device", "show", device);
        if (!result.Success || string.IsNullOrWhiteSpace(result.Output))
            return null;

        // "192.168.0.187/24", several addresses are separated by " | ".
        var first = result.Output.Split('|')[0].Trim();
        var slash = first.IndexOf('/');
        return slash > 0 ? first[..slash] : first;
    }

    public async Task<int> DeleteSavedWifiNetworksAsync(CancellationToken cancellationToken)
    {
        var list = await RunAsync(false, QueryTimeout, cancellationToken, "-t", "-f", "UUID,TYPE,NAME", "connection", "show");
        if (!list.Success)
            throw new InvalidOperationException($"nmcli connection show failed: {list.Error}");

        var deleted = 0;
        foreach (var row in Rows(list).Where(r => r.Length >= 3 && r[1] == "802-11-wireless" && r[2] != HotspotProfile))
        {
            var delete = await RunAsync(true, ChangeTimeout, cancellationToken, "connection", "delete", "uuid", row[0]);
            if (delete.Success)
                deleted++;
            else
                _logger.LogWarning($"Could not delete the saved WiFi network '{row[2]}': {delete.Error}");
        }

        return deleted;
    }

    public string GetMacSuffix(string device)
    {
        try
        {
            var mac = File.ReadAllText($"/sys/class/net/{device}/address").Trim().Replace(":", "");
            if (mac.Length >= 4)
                return mac[^4..].ToUpperInvariant();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, $"Could not read the MAC address of {device}.");
        }

        return "0000";
    }

    // UUIDs of the WiFi profiles (other than the temporary one) whose SSID is the given one.
    private async Task<List<string>> GetWifiProfileUuidsAsync(string ssid, CancellationToken cancellationToken)
    {
        var uuids = new List<string>();
        var list = await RunAsync(false, QueryTimeout, cancellationToken, "-t", "-f", "UUID,TYPE,NAME", "connection", "show");
        foreach (var row in Rows(list))
        {
            if (row.Length < 3 || row[1] != "802-11-wireless" || row[2] == CandidateProfile || row[2] == HotspotProfile)
                continue;

            var show = await RunAsync(false, QueryTimeout, cancellationToken, "-t", "-g", "802-11-wireless.ssid", "connection", "show", "uuid", row[0]);
            if (show.Success && SplitTerse(show.Output).FirstOrDefault() == ssid)
                uuids.Add(row[0]);
        }

        return uuids;
    }

    private sealed record NmcliResult(int ExitCode, string Output, string Error)
    {
        public bool Success => ExitCode == 0;
    }

    private async Task<NmcliResult> RunAsync(bool privileged, TimeSpan timeout, CancellationToken cancellationToken, params string[] args)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = privileged ? SudoPath : NmcliPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        if (privileged)
        {
            startInfo.ArgumentList.Add("-n"); // never wait for a password prompt
            startInfo.ArgumentList.Add(NmcliPath);
        }
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);
        startInfo.Environment["LC_ALL"] = "C"; // stable, untranslated output

        var description = Describe(privileged, args);
        _logger.LogDebug($"Running: {description}");

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start nmcli.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
            var stderr = process.StandardError.ReadToEndAsync(cts.Token);
            await process.WaitForExitAsync(cts.Token);

            var result = new NmcliResult(process.ExitCode, (await stdout).Trim(), (await stderr).Trim());
            if (!result.Success)
                _logger.LogDebug($"Exit code {result.ExitCode} from: {description}: {result.Error}");
            return result;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) { _logger.LogDebug(ex, "Could not kill nmcli."); }

            if (cancellationToken.IsCancellationRequested)
                throw;

            _logger.LogWarning($"Timed out after {timeout.TotalSeconds.ToString("0")}s: {description}");
            return new NmcliResult(-1, string.Empty, $"nmcli timed out after {timeout.TotalSeconds.ToString("0")} seconds");
        }
    }

    private static string Describe(bool privileged, string[] args)
    {
        var shown = new List<string>(args.Length + 2);
        if (privileged)
            shown.Add("sudo -n");
        shown.Add("nmcli");
        for (var i = 0; i < args.Length; i++)
        {
            shown.Add(args[i]);
            if (SecretArguments.Contains(args[i]) && i + 1 < args.Length)
            {
                shown.Add("***");
                i++;
            }
        }
        return string.Join(' ', shown);
    }

    // "Error: Connection activation failed: Secrets were required, but not provided." -> without "Error: ".
    private static string CleanError(string error)
    {
        var text = string.IsNullOrWhiteSpace(error) ? "Unknown error." : error.Trim();
        return text.StartsWith("Error: ", StringComparison.Ordinal) ? text["Error: ".Length..] : text;
    }

    private static IEnumerable<string[]> Rows(NmcliResult result) => result.Success
        ? result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => SplitTerse(l.TrimEnd('\r')))
        : [];

    // nmcli terse output separates fields with ':' and escapes ':' and '\' inside values with '\'.
    internal static string[] SplitTerse(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\' && i + 1 < line.Length)
                current.Append(line[++i]);
            else if (c == ':')
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
                current.Append(c);
        }
        fields.Add(current.ToString());
        return fields.ToArray();
    }
}
