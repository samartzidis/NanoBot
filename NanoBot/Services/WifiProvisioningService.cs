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
    WifiConnectStartResult TryStartConnect(string ssid, string password, string pin);

    /// <summary>Records a request to the setup hotspot's web server, which keeps the hotspot up.</summary>
    void NotePortalActivity();

    /// <summary>
    /// Called on the wake word or button. In setup mode it repeats the PIN; after the hotspot timed out
    /// unused and the device is still offline, it starts the hotspot again. Returns true when it handled
    /// the wake word (no conversation should start).
    /// </summary>
    Task<bool> HandleWakeWordAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Resets the network on request (the button held for 5 s): deletes every saved WiFi network, so the
    /// current one drops, and starts setup mode. If setup is not finished, the hotspot times out like at
    /// start-up and the wake word or button brings it back. Already in setup mode, it repeats the PIN.
    /// Returns false when setup mode is not available or cannot start now.
    /// </summary>
    Task<bool> StartSetupOnRequestAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Completes once start-up has settled the network: true when the device had no network and the setup
    /// hotspot started (its announcement already spoken), false when it is online, setup mode is not
    /// available, or the hotspot could not start.
    /// </summary>
    Task<bool> StartupCheck { get; }
}

/// <summary>
/// WiFi setup mode: when the device has no network within a grace period after NanoBot starts, it starts
/// an open hotspot and speaks a 4-digit PIN; the web UI's /wifi page lets a phone on the hotspot pick the
/// network to join, and only accepts it with that PIN. The hotspot is open because the Orange Pi's WiFi
/// driver cannot run a secured one (see <see cref="NmcliClient.StartHotspotAsync"/>), so it turns itself
/// off after a few minutes without use; the wake word or button then starts it again while the device is
/// still offline. Only start-up is watched: once the device has been online, connection drops are left
/// to NetworkManager's own reconnects. To change networks later, holding the button for 5 s forgets the
/// saved networks and starts setup mode (<see cref="StartSetupOnRequestAsync"/>), and the watching starts
/// again until the device is back online. Runs only on supported boards with NetworkManager.
/// </summary>
public class WifiProvisioningService : BackgroundService, IWifiProvisioningService
{
    private const string SsidPrefix = "NanoBot-";
    private const int MaxWrongPins = 5;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    // Longest wait for NetworkManager to finish joining the saved networks at boot (nm-online's default).
    public static readonly TimeSpan NetworkManagerStartupTimeout = TimeSpan.FromSeconds(60);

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

    // Set once the checks at start have passed and setup mode can be used.
    private volatile bool _isArmed;

    // Released when setup mode is started on request after the device was online, so the poll loop,
    // which stops once online, watches again (idle timeout, back online).
    private readonly SemaphoreSlim _watchAgain = new(0, 1);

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
    private readonly TaskCompletionSource<bool> _startupCheck = new(TaskCreationOptions.RunContinuationsAsynchronously);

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
    public Task<bool> StartupCheck => _startupCheck.Task;

    public void NotePortalActivity() => Interlocked.Exchange(ref _lastActivityTicks, DateTime.UtcNow.Ticks);

    private bool IsIdle => DateTime.UtcNow - new DateTime(Interlocked.Read(ref _lastActivityTicks), DateTimeKind.Utc) > IdleTimeout;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken);
        }
        finally
        {
            // Whatever ended the service, start-up must not wait for it.
            _startupCheck.TrySetResult(false);
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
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
        _isArmed = true;
        _logger.LogInformation($"WiFi setup mode is armed on {_device}: hotspot {_setupSsid} if there is no network within {_appConfigMonitor.CurrentValue.WifiSetupOfflineGraceSeconds} s.");

        // Clean up after a crash or restart that happened in setup mode or mid-connect.
        using (await _lock.LockAsync())
        {
            await _networkManager.StopHotspotAsync(stoppingToken);
            await _networkManager.DeleteCandidateAsync(stoppingToken);
        }

        // NanoBot may start before NetworkManager has finished joining a saved network (the service
        // file's network-online.target only waits when NetworkManager-wait-online is enabled); a slow
        // join must not be taken for no network, since the hotspot would take the radio away from it.
        await WaitForNetworkManagerStartupAsync(stoppingToken);

        try
        {
            while (await WatchUntilOnlineAsync(stoppingToken))
            {
                _logger.LogInformation("Network connection is up; WiFi setup mode stays off until the button is held for 5 seconds or NanoBot restarts.");

                try
                {
                    await _watchAgain.WaitAsync(stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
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

    // Checks now, then every poll interval. Returns true once the device is online, false when NanoBot stops.
    private async Task<bool> WatchUntilOnlineAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // The first check is immediate, so start-up learns early that the device is online.
            try
            {
                if (await TickAsync(stoppingToken))
                    return true;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"WiFi setup check failed: {ex.Message}");
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    private async Task WaitForNetworkManagerStartupAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + NetworkManagerStartupTimeout;
        var waiting = false;
        while (!await _networkManager.IsStartupCompleteAsync(cancellationToken))
        {
            if (DateTime.UtcNow >= deadline)
            {
                _logger.LogWarning($"NetworkManager is still starting after {NetworkManagerStartupTimeout.TotalSeconds.ToString("0")} s; checking the network anyway.");
                return;
            }

            if (!waiting)
            {
                _logger.LogInformation("Waiting for NetworkManager to finish connecting at start-up.");
                waiting = true;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }

        if (waiting)
            _logger.LogInformation("NetworkManager has finished connecting at start-up.");
    }

    // Returns true once the device is online; from then on the service stops watching.
    private async Task<bool> TickAsync(CancellationToken cancellationToken)
    {
        // The first setup mode since start-up replaces "I'm ready", so it says why nothing else works.
        var atStartup = !_startupCheck.Task.IsCompleted;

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
            {
                _isSetupTimedOut = false;
                _startupCheck.TrySetResult(false);
                return true;
            }

            // After a timeout only the wake word starts the hotspot again.
            if (_isSetupTimedOut)
                return false;

            _offlineSince ??= DateTime.UtcNow;
            if (DateTime.UtcNow - _offlineSince.Value < TimeSpan.FromSeconds(_appConfigMonitor.CurrentValue.WifiSetupOfflineGraceSeconds))
                return false;

            _logger.LogWarning($"No network connection after {_appConfigMonitor.CurrentValue.WifiSetupOfflineGraceSeconds} s; starting the WiFi setup hotspot {_setupSsid}.");
            if (!await EnterSetupModeAsync(cancellationToken))
            {
                // No hotspot to point to: start-up carries on as normal (retries announce just the PIN).
                _startupCheck.TrySetResult(false);
                return false;
            }
        }

        // Speak outside the lock: the announcement takes several seconds. Start-up waits for it, so
        // the wake word engine is not listening while the PIN is said.
        await AnnounceSetupAsync(cancellationToken, introIpa: atStartup ? IpaPhrases.PleaseSetUpNetwork : null);
        _startupCheck.TrySetResult(true);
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

    public async Task<bool> StartSetupOnRequestAsync(CancellationToken cancellationToken)
    {
        if (!_isArmed)
        {
            _logger.LogWarning("WiFi setup was requested, but WiFi setup mode is not available here (see the start-up log).");
            return false;
        }

        using (await _lock.LockAsync())
        {
            if (_isConnecting)
            {
                _logger.LogInformation("WiFi setup was requested while joining a network; ignored.");
                return false;
            }

            await ForgetSavedNetworksAsync(cancellationToken);

            if (_isSetupMode)
            {
                NotePortalActivity();
            }
            else
            {
                _logger.LogInformation($"WiFi setup requested with the button; starting the setup hotspot {_setupSsid}.");
                if (!await EnterSetupModeAsync(cancellationToken))
                    return false;

                if (_watchAgain.CurrentCount == 0)
                    _watchAgain.Release();
            }
        }

        await AnnounceSetupAsync(cancellationToken, introIpa: IpaPhrases.PleaseSetUpNetwork);

        // Requested before the start-up check finished: the PIN was spoken, so no "I'm ready".
        _startupCheck.TrySetResult(true);
        return true;
    }

    // A failure only leaves networks behind, so setup mode still starts.
    private async Task ForgetSavedNetworksAsync(CancellationToken cancellationToken)
    {
        try
        {
            var deleted = await _networkManager.DeleteSavedWifiNetworksAsync(cancellationToken);
            _logger.LogInformation($"WiFi setup requested with the button: deleted {deleted} saved WiFi network(s).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, $"Could not delete the saved WiFi networks: {ex.Message}");
        }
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

    public WifiConnectStartResult TryStartConnect(string ssid, string password, string pin)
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
        _ = Task.Run(() => ConnectAsync(ssid, password));
        return WifiConnectStartResult.Started;
    }

    private bool PinMatches(string pin)
    {
        var expected = _pin;
        return expected != null && pin != null
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(pin.Trim()), Encoding.ASCII.GetBytes(expected));
    }

    private async Task ConnectAsync(string ssid, string password)
    {
        var cancellationToken = _stoppingToken;
        var connected = false;
        string address = null;

        try
        {
            using (await _lock.LockAsync())
            {
                await Task.Delay(ConnectResponseDelay, cancellationToken);

                _logger.LogInformation($"WiFi setup: connecting to '{ssid}'.");
                await _networkManager.StopHotspotAsync(cancellationToken);

                var error = await _networkManager.ConnectAsync(_device, ssid, password, cancellationToken);
                if (error == null)
                {
                    address = await _networkManager.GetIpv4Async(_device, cancellationToken);
                    _logger.LogInformation($"WiFi setup: connected to '{ssid}', address {address}.");
                    ExitSetupMode();
                    connected = true;
                }
                else
                {
                    _logger.LogWarning($"WiFi setup: could not connect to '{ssid}': {error}");
                    _lastError = $"Could not connect to {ssid}: {error}";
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

            using (await _lock.LockAsync())
                await RestoreHotspotAsync(cancellationToken);
        }
        finally
        {
            _isConnecting = false;
        }

        // After a failure the hotspot is back, and the setup page shows which network failed and why (LastError).
        await SpeakIpaAsync(connected ? IpaPhrases.Connected : IpaPhrases.ConnectionFailed, cancellationToken);

        // The phone was dropped from the hotspot, so the address can only be told by voice.
        if (connected && !string.IsNullOrEmpty(address))
            await AnnounceAddressAsync(address, cancellationToken);
    }

    private async Task AnnounceAddressAsync(string address, CancellationToken cancellationToken)
    {
        // "192. 168. 0. 187.": each part its own sentence, so espeak pauses at the dots instead of saying "dot".
        // Said twice, with a pause in between, like the PIN.
        var text = address.Replace(".", ". ") + ".";
        for (var i = 0; i < 2; i++)
        {
            try
            {
                await Task.Delay(PinRepeatPause, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            await SpeakAsync(text, cancellationToken);
        }
    }

    // After a failed attempt: the hotspot comes back (same PIN), and its idle timer starts over.
    private async Task RestoreHotspotAsync(CancellationToken cancellationToken)
    {
        if (await TryStartHotspotAsync(cancellationToken))
            NotePortalActivity();
        else
            ExitSetupMode();
    }

    private async Task AnnounceSetupAsync(CancellationToken cancellationToken, string introIpa = null)
    {
        var pin = _pin;
        if (!_isSetupMode || pin == null)
            return;

        if (introIpa != null)
        {
            await SpeakIpaAsync(introIpa, cancellationToken);
            try
            {
                await Task.Delay(PinRepeatPause, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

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

    private Task SpeakAsync(string text, CancellationToken cancellationToken) =>
        SpeakSafelyAsync(() => _localTtsService.SpeakAsync(text, maxLength: 300, cancellationToken: cancellationToken));

    private Task SpeakIpaAsync(string ipa, CancellationToken cancellationToken) =>
        SpeakSafelyAsync(() => _localTtsService.SpeakIpaAsync(ipa, cancellationToken));

    private async Task SpeakSafelyAsync(Func<Task> speak)
    {
        try
        {
            await speak();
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
