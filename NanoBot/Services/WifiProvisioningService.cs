using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NanoBot.Configuration;
using NanoBot.Events;
using NanoBot.Util;

namespace NanoBot.Services;

public enum WifiConnectStartResult
{
    Started,
    NotInSetupMode,
    Busy,
    WrongPin,

    /// <summary>Too many wrong PINs: a new PIN was made and is being spoken.</summary>
    PinChanged
}

public interface IWifiProvisioningService : IHostedService
{
    /// <summary>True while the setup hotspot is (meant to be) up and the device has no network.</summary>
    bool IsSetupMode { get; }

    /// <summary>True while a connect attempt started from the setup page is running.</summary>
    bool IsConnecting { get; }

    /// <summary>The setup hotspot's network name (e.g. NanoBot-3F7A), or null outside setup mode.</summary>
    string SetupSsid { get; }

    /// <summary>Why the last connect attempt failed, or null.</summary>
    string LastError { get; }

    /// <summary>Networks seen in the scan made just before the hotspot started.</summary>
    IReadOnlyList<WifiNetwork> CachedNetworks { get; }

    /// <summary>
    /// Checks the spoken PIN and starts joining a network in the background (the hotspot goes down, so
    /// the caller's phone loses its connection).
    /// </summary>
    WifiConnectStartResult TryStartConnect(string ssid, string password, bool hidden, string pin);

    /// <summary>Records a request to the setup hotspot's web server, which keeps the hotspot up.</summary>
    void NotePortalActivity();

    /// <summary>
    /// Called on the wake word or button. In setup mode it repeats the PIN; after the hotspot timed out
    /// unused and the device is still offline, it starts the hotspot again. Returns true when it handled
    /// the wake word (no conversation should start).
    /// </summary>
    Task<bool> HandleWakeWordAsync(CancellationToken cancellationToken);
}

/// <summary>
/// WiFi setup mode: when the device has no network within a grace period after NanoBot starts, it starts
/// an open hotspot and speaks a 4-digit PIN; the web UI's /wifi page lets a phone on the hotspot pick the
/// network to join, and only accepts it with that PIN. The hotspot is open because the Orange Pi's WiFi
/// driver cannot run a secured one (see <see cref="NmcliClient.StartHotspotAsync"/>), so it turns itself
/// off after a few minutes without use; the wake word or button then starts it again while the device is
/// still offline. Only start-up is watched: once the device has been online, connection drops are left
/// to NetworkManager's own reconnects, so changing networks later takes a restart. Runs only on supported
/// boards with NetworkManager.
/// </summary>
public class WifiProvisioningService : BackgroundService, IWifiProvisioningService
{
    private const string SsidPrefix = "NanoBot-";
    private const int MaxWrongPins = 5;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    // The open hotspot goes down after this long without setup page requests or wake words.
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(5);

    // Lets the HTTP 202 reach the phone before the hotspot it is connected through goes down.
    private static readonly TimeSpan ConnectResponseDelay = TimeSpan.FromSeconds(2);

    // Pause between the two readings of the PIN, so they don't run together into 8 digits.
    private static readonly TimeSpan PinRepeatPause = TimeSpan.FromSeconds(1.5);

    private readonly ILogger<WifiProvisioningService> _logger;
    private readonly INetworkManagerClient _networkManager;
    private readonly IOptionsMonitor<AppConfig> _appConfigMonitor;
    private readonly IEventBus _bus;
    private readonly ILocalTtsService _localTtsService;

    // Serialises every NetworkManager change (the poll loop, connect attempts and wake-word restarts).
    private readonly AsyncLock _lock = new();

    // Guards the PIN check and the check-and-set of _isConnecting in TryStartConnect (web requests).
    private readonly object _connectStartLock = new();

    private string _device;
    private volatile string _pin;
    private int _wrongPins;
    private volatile bool _isSetupMode;
    private volatile bool _isConnecting;

    // The hotspot timed out unused while the device was offline; the wake word can start it again.
    private volatile bool _isSetupTimedOut;
    private volatile string _setupSsid;
    private volatile string _lastError;
    private volatile IReadOnlyList<WifiNetwork> _networks = [];
    private long _lastActivityTicks;
    private DateTime? _offlineSince;
    private CancellationToken _stoppingToken;

    public WifiProvisioningService(
        ILogger<WifiProvisioningService> logger,
        INetworkManagerClient networkManager,
        IOptionsMonitor<AppConfig> appConfigMonitor,
        IEventBus bus,
        ILocalTtsService localTtsService)
    {
        _logger = logger;
        _networkManager = networkManager;
        _appConfigMonitor = appConfigMonitor;
        _bus = bus;
        _localTtsService = localTtsService;
    }

    public bool IsSetupMode => _isSetupMode;
    public bool IsConnecting => _isConnecting;
    public string SetupSsid => _isSetupMode ? _setupSsid : null;
    public string LastError => _lastError;
    public IReadOnlyList<WifiNetwork> CachedNetworks => _networks;

    public void NotePortalActivity() => Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);

    private bool IsIdle => DateTime.UtcNow - new DateTime(Interlocked.Read(ref _lastActivityTicks), DateTimeKind.Utc) > IdleTimeout;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!PlatformUtil.IsSupportedBoard())
        {
            _logger.LogDebug($"{nameof(ExecuteAsync)} exiting immediately because executing platform is not a Raspberry Pi or Orange Pi.");
            return;
        }

        if (!_appConfigMonitor.CurrentValue.WifiSetupEnabled)
        {
            _logger.LogInformation("WiFi setup mode is disabled in the configuration.");
            return;
        }

        if (!await _networkManager.IsRunningAsync(stoppingToken))
        {
            _logger.LogInformation("NetworkManager is not running; WiFi setup mode is not available.");
            return;
        }

        _device = await _networkManager.GetWifiDeviceAsync(stoppingToken);
        if (_device == null)
        {
            _logger.LogInformation("No WiFi device found; WiFi setup mode is not available.");
            return;
        }

        _stoppingToken = stoppingToken;
        _setupSsid = SsidPrefix + _networkManager.GetMacSuffix(_device);
        _logger.LogInformation($"WiFi setup mode is armed on {_device}: hotspot {_setupSsid} if there is no network within {_appConfigMonitor.CurrentValue.WifiSetupOfflineGraceSeconds} s.");

        // Clean up after a crash or restart that happened in setup mode or mid-connect.
        using (await _lock.LockAsync())
        {
            await _networkManager.StopHotspotAsync(stoppingToken);
            await _networkManager.DeleteCandidateAsync(stoppingToken);
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(PollInterval, stoppingToken);
                    if (await TickAsync(stoppingToken))
                    {
                        _logger.LogInformation("Network connection is up; WiFi setup mode stays off until NanoBot restarts.");
                        break;
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, $"WiFi setup check failed: {ex.Message}");
                }
            }
        }
        finally
        {
            // Don't leave a hotspot with no portal behind when NanoBot stops.
            if (_isSetupMode)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    await _networkManager.StopHotspotAsync(cts.Token);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, $"Could not stop the setup hotspot on shutdown: {ex.Message}");
                }
            }
        }
    }

    // Returns true once the device is online; from then on the service stops watching.
    private async Task<bool> TickAsync(CancellationToken cancellationToken)
    {
        using (await _lock.LockAsync())
        {
            if (_isConnecting)
                return false;

            if (_isSetupMode)
            {
                // Waiting for the setup page; an open hotspot nobody uses goes down.
                if (IsIdle)
                {
                    _logger.LogInformation($"WiFi setup hotspot unused for {IdleTimeout.TotalMinutes.ToString("0")} minutes; turning it off (the wake word or button starts it again).");
                    await _networkManager.StopHotspotAsync(cancellationToken);
                    ExitSetupMode();
                    _isSetupTimedOut = true;
                }
                return false;
            }

            // With the hotspot down, NetworkManager retries the saved networks by itself.
            if (await _networkManager.IsOnlineAsync(cancellationToken))
                return true;

            // After a timeout only the wake word starts the hotspot again.
            if (_isSetupTimedOut)
                return false;

            _offlineSince ??= DateTime.UtcNow;
            if (DateTime.UtcNow - _offlineSince.Value < TimeSpan.FromSeconds(_appConfigMonitor.CurrentValue.WifiSetupOfflineGraceSeconds))
                return false;

            _logger.LogWarning($"No network connection after {_appConfigMonitor.CurrentValue.WifiSetupOfflineGraceSeconds} s; starting the WiFi setup hotspot {_setupSsid}.");
            if (!await EnterSetupModeAsync(cancellationToken))
                return false;
        }

        // Speak outside the lock: the announcement takes several seconds.
        await AnnounceSetupAsync(cancellationToken);
        return false;
    }

    public async Task<bool> HandleWakeWordAsync(CancellationToken cancellationToken)
    {
        if (!_isSetupMode && !_isSetupTimedOut)
            return false;

        using (await _lock.LockAsync())
        {
            if (_isSetupMode)
            {
                NotePortalActivity();
            }
            else if (_isSetupTimedOut && !_isConnecting)
            {
                if (await _networkManager.IsOnlineAsync(cancellationToken))
                    return false; // NetworkManager got back online; the poll loop will notice too

                _logger.LogInformation($"Wake word while offline; starting the WiFi setup hotspot {_setupSsid} again.");
                if (!await EnterSetupModeAsync(cancellationToken))
                    return false;
            }
            else
            {
                return false;
            }
        }

        await AnnounceSetupAsync(cancellationToken);
        return true;
    }

    // Returns true when the hotspot is up.
    private async Task<bool> EnterSetupModeAsync(CancellationToken cancellationToken)
    {
        // Scan first: a single radio cannot scan properly while it is an access point.
        _networks = await _networkManager.ScanAsync(_device, cancellationToken);
        _lastError = null;
        NewPin();

        if (!await TryStartHotspotAsync(cancellationToken))
            return false;

        _isSetupMode = true;
        _isSetupTimedOut = false;
        NotePortalActivity();
        _bus.Publish<WifiSetupStartedEvent>(this);
        return true;
    }

    private void NewPin()
    {
        _pin = RandomNumberGenerator.GetInt32(10000).ToString("D4");
        _wrongPins = 0;
    }

    // On failure the offline timer restarts, so the next attempt waits a full grace period
    // (e.g. dnsmasq is missing) instead of retrying every poll.
    private async Task<bool> TryStartHotspotAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _networkManager.StartHotspotAsync(_device, _setupSsid, cancellationToken);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError($"{ex.Message} (see the README's WiFi setup preparation steps)");
            _offlineSince = DateTime.UtcNow;
            return false;
        }
    }

    private void ExitSetupMode()
    {
        var wasSetupMode = _isSetupMode;
        _isSetupMode = false;
        _offlineSince = null;
        if (wasSetupMode)
            _bus.Publish<WifiSetupEndedEvent>(this);
    }

    public WifiConnectStartResult TryStartConnect(string ssid, string password, bool hidden, string pin)
    {
        lock (_connectStartLock)
        {
            if (!_isSetupMode)
                return WifiConnectStartResult.NotInSetupMode;
            if (_isConnecting)
                return WifiConnectStartResult.Busy;

            if (!PinMatches(pin))
            {
                if (++_wrongPins < MaxWrongPins)
                    return WifiConnectStartResult.WrongPin;

                // Stops anyone on the open hotspot from trying all 10,000 PINs.
                _logger.LogWarning($"WiFi setup: {MaxWrongPins} wrong PINs; making a new PIN.");
                NewPin();
                NotePortalActivity();
                _ = Task.Run(() => AnnounceSetupAsync(_stoppingToken));
                return WifiConnectStartResult.PinChanged;
            }

            _isConnecting = true;
        }

        _lastError = null;
        _ = Task.Run(() => ConnectAsync(ssid, password, hidden));
        return WifiConnectStartResult.Started;
    }

    private bool PinMatches(string pin)
    {
        var expected = _pin;
        return expected != null && pin != null
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(pin.Trim()), Encoding.ASCII.GetBytes(expected));
    }

    private async Task ConnectAsync(string ssid, string password, bool hidden)
    {
        var cancellationToken = _stoppingToken;
        string announcement;

        try
        {
            using (await _lock.LockAsync())
            {
                await Task.Delay(ConnectResponseDelay, cancellationToken);

                _logger.LogInformation($"WiFi setup: connecting to '{ssid}'.");
                await _networkManager.StopHotspotAsync(cancellationToken);

                var error = await _networkManager.ConnectAsync(_device, ssid, password, hidden, cancellationToken);
                if (error == null)
                {
                    var address = await _networkManager.GetIpv4Async(_device, cancellationToken);
                    _logger.LogInformation($"WiFi setup: connected to '{ssid}', address {address}.");
                    ExitSetupMode();
                    announcement = "Connected.";
                }
                else
                {
                    _logger.LogWarning($"WiFi setup: could not connect to '{ssid}': {error}");
                    _lastError = $"Could not connect to {ssid}: {error}";
                    announcement = $"Could not connect to {ssid}.";
                    await RestoreHotspotAsync(cancellationToken);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"WiFi setup: connecting to '{ssid}' failed: {ex.Message}");
            _lastError = $"Could not connect to {ssid}: {ex.Message}";
            announcement = $"Could not connect to {ssid}.";

            using (await _lock.LockAsync())
                await RestoreHotspotAsync(cancellationToken);
        }
        finally
        {
            _isConnecting = false;
        }

        await SpeakAsync(announcement, cancellationToken);
    }

    // After a failed attempt: the hotspot comes back (same PIN), and its idle timer starts over.
    private async Task RestoreHotspotAsync(CancellationToken cancellationToken)
    {
        if (await TryStartHotspotAsync(cancellationToken))
            NotePortalActivity();
        else
            ExitSetupMode();
    }

    private async Task AnnounceSetupAsync(CancellationToken cancellationToken)
    {
        var pin = _pin;
        if (!_isSetupMode || pin == null)
            return;

        // Just the digits, each its own sentence: espeak's pause after a full stop keeps them apart,
        // and anything longer is hard to make out. Said twice, with a pause in between.
        var digits = string.Join(" ", pin.Select(d => d + "."));
        await SpeakAsync(digits, cancellationToken);
        try
        {
            await Task.Delay(PinRepeatPause, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await SpeakAsync(digits, cancellationToken);
    }

    private async Task SpeakAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            await _localTtsService.SpeakAsync(text, maxLength: 300, cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning($"Could not speak WiFi setup message: {ex.Message}");
        }
    }
}
