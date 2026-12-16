using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NanoBot.Configuration;
using NanoBot.Events;
using NanoBot.Util;

namespace NanoBot.Services;

public interface ISystemService : IHostedService
{
    Task NotifyConversationEnd();
    void ResetSession();
    Task AddImageAsync(byte[] data, string mimeType);
}

public class SystemService : BackgroundService, ISystemService
{
    private readonly ILogger<SystemService> _logger;
    private readonly IWakeWordService _wakeWordService;
    private readonly IOptionsMonitor<AppConfig> _appConfigMonitor;   
    private readonly IEventBus _bus;
    private readonly IAlsaControllerService _alsaControllerService;
    private readonly IHostApplicationLifetime _applicationLifetime;
    private CancellationTokenSource _hangupCancellationTokenSource;
    private readonly object _hangupCancellationTokenLock = new();
    private readonly IRealtimeAgentFactory _realtimeAgentFactory;
    private readonly ILocalTtsService _localTtsService;
    private readonly IWifiProvisioningService _wifiProvisioningService;
    private readonly IVolumeAnnouncerService _volumeAnnouncerService;
    private readonly ISoftwareUpdateService _softwareUpdateService;
    private RealtimeAgent _realtimeAgent;
    private DateTime? _realtimeAgentCreatedAt;
    private DateTime? _realtimeAgentLastUsedAt;

    // A config change arrives on a web request thread. Disposing the agent while it runs tears its
    // microphone, speaker and VAD model down under the capture loop (NullReferenceException in the
    // VAD), so a change during a run only asks the run to end and the agent is rebuilt afterwards.
    private readonly object _agentRunLock = new();
    private bool _agentRunning;
    private bool _agentRebuildPending;

    // The Realtime API closes a session after a maximum duration (60 minutes), so a session that is
    // never idle long enough to expire is still recycled before it can be cut off mid-conversation.
    private static readonly TimeSpan MaxRealtimeAgentAge = TimeSpan.FromMinutes(50);

    // Longest the start-up update check may hold up "I'm ready".
    private static readonly TimeSpan StartupUpdateCheckTimeout = TimeSpan.FromSeconds(5);

    // Images uploaded while no live session can take them; the agent drains this once its session is up.
    private readonly PendingImageQueue _pendingImages = new();

    // Images of the current session, addressable by label (e.g. by PowerAI); cleared when the agent is disposed.
    private readonly IUploadedImageStore _imageStore;

    // True while the main loop is idle waiting for a wake word; an image upload may then wake the agent.
    private volatile bool _waitingForWakeWord;

    // Night mode tracking
    private DateTime _lastActivityTime = DateTime.UtcNow;
    private bool _nightModeActive = false;
    
    public SystemService(
        ILogger<SystemService> logger,
        IOptionsMonitor<AppConfig> appConfigMonitor, 
        IWakeWordService wakeWordService,
        IEventBus bus,
        IAlsaControllerService alsaControllerService,
        IHostApplicationLifetime applicationLifetime,
        IRealtimeAgentFactory realtimeAgentFactory,
        ILocalTtsService localTtsService,
        IUploadedImageStore imageStore,
        IWifiProvisioningService wifiProvisioningService,
        IVolumeAnnouncerService volumeAnnouncerService,
        ISoftwareUpdateService softwareUpdateService)
    {
        _imageStore = imageStore;
        _volumeAnnouncerService = volumeAnnouncerService;
        _softwareUpdateService = softwareUpdateService;
        _logger = logger;
        _appConfigMonitor = appConfigMonitor;
        _wakeWordService = wakeWordService;
        _bus = bus;
        _alsaControllerService = alsaControllerService;
        _applicationLifetime = applicationLifetime;
        _realtimeAgentFactory = realtimeAgentFactory;
        _localTtsService = localTtsService;
        _wifiProvisioningService = wifiProvisioningService;

        WireUpEventHandlers();
    }    

    private void WireUpEventHandlers()
    {
        _bus.Subscribe<HangupInputEvent>(e => {
            _logger.LogDebug($"Received {e.GetType().Name}");
            ResetNightMode();
            CancelHangupToken();
        });

        _bus.Subscribe<VolumeCtrlUpInputEvent>(e => {
            _logger.LogDebug($"Received {e.GetType().Name}");
            _alsaControllerService.VolumeUp();
            _volumeAnnouncerService.Schedule();
        });

        _bus.Subscribe<VolumeCtrlDownInputEvent>(e => {
            _logger.LogDebug($"Received {e.GetType().Name}");
            _alsaControllerService.VolumeDown();
            _volumeAnnouncerService.Schedule();
        });

        _bus.Subscribe<ConfigChangedEvent>(async e => {
            _logger.LogDebug($"Received {e.GetType().Name}");

            // Rebuild RealtimeAgent
            ResetSession();
        });

        _bus.Subscribe<ButtonLongPressEvent>(OnButtonLongPress);
    }

    // Button held 5 s: WiFi setup mode when let go. Published on the button's polling thread, so the
    // work runs in the background.
    private void OnButtonLongPress(ButtonLongPressEvent e)
    {
        ResetNightMode();

        if (!e.Released)
        {
            // The hotspot takes the network away, so a conversation cannot go on: end it now, before
            // the spoken hint, instead of letting it fail with an error.
            ResetSession();

            _ = Task.Run(async () =>
            {
                try { await _localTtsService.SpeakIpaAsync(IpaPhrases.ConnectionReset, _applicationLifetime.ApplicationStopping); }
                catch (Exception ex) { _logger.LogWarning($"Could not speak the button hint: {ex.Message}"); }
            });
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (!await _wifiProvisioningService.StartSetupOnRequestAsync(_applicationLifetime.ApplicationStopping))
                    _bus.Publish(new LedBlinkEvent(this, GpioDeviceLedColor.Red, TimeSpan.FromSeconds(2)));
            }
            catch (OperationCanceledException)
            {
                // Shutting down
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Starting WiFi setup from the button failed: {ex.Message}");
                _bus.Publish(new LedBlinkEvent(this, GpioDeviceLedColor.Red, TimeSpan.FromSeconds(2)));
            }
        });
    }

    private bool IsRealtimeAgentSessionExpired()
    {
        if (_realtimeAgent == null || _realtimeAgentCreatedAt == null || _realtimeAgentLastUsedAt == null)
            return false;

        if (DateTime.UtcNow - _realtimeAgentCreatedAt.Value >= MaxRealtimeAgentAge)
            return true;

        var sessionTimeoutMinutes = _appConfigMonitor.CurrentValue.SessionTimeoutMinutes;
        if (sessionTimeoutMinutes <= 0)
            return false;

        // Idle time since the last conversation ended (or since the agent was created)
        var idle = DateTime.UtcNow - _realtimeAgentLastUsedAt.Value;
        return idle.TotalMinutes >= sessionTimeoutMinutes;
    }

    private RealtimeAgent GetOrCreateRealtimeAgent(AgentConfig agentConfig)
    {
        // Check if existing agent has exceeded session timeout
        if (IsRealtimeAgentSessionExpired())
        {
            var idle = DateTime.UtcNow - _realtimeAgentLastUsedAt!.Value;
            var age = DateTime.UtcNow - _realtimeAgentCreatedAt!.Value;
            _logger.LogInformation($"Session timeout exceeded (idle {idle.TotalMinutes.ToString("F1")} minutes, age {age.TotalMinutes.ToString("F1")} minutes). Disposing and recreating realtime agent.");
            
            DisposeRealtimeAgent();
        }

        // Create new agent if needed
        if (_realtimeAgent == null)
        {
            _realtimeAgent = _realtimeAgentFactory.Create(agentConfig);
            _realtimeAgentCreatedAt = DateTime.UtcNow;
            _realtimeAgentLastUsedAt = _realtimeAgentCreatedAt;
            _logger.LogDebug($"Created new realtime agent at {_realtimeAgentCreatedAt.Value.ToString("O")}");
        }

        return _realtimeAgent;
    }

    public async Task AddImageAsync(byte[] data, string mimeType)
    {
        ResetNightMode();

        // Send straight into a live session; otherwise queue it for the agent to deliver once
        // its session is up (the wake-up below starts one if the agent is idle).
        var image = _imageStore.Add(data, mimeType);
        var sent = false;
        try
        {
            sent = _realtimeAgent != null && await _realtimeAgent.TryAddImageAsync(image);
        }
        catch (ObjectDisposedException)
        {
            // Agent was rebuilt concurrently; the queue outlives it
        }

        if (!sent)
        {
            _pendingImages.Enqueue(image);
            _logger.LogDebug($"[Image {image.Label} queued ({_pendingImages.Count} pending)]");
        }

        // Wake the agent into listening mode if it is idle waiting for a wake word. A live
        // conversation is already listening, so it is left alone.
        var wakeAgent = _waitingForWakeWord;

        // Audible acknowledgement; never let a TTS failure fail the upload. When waking the
        // agent, wake only after the announcement so the microphone doesn't pick it up.
        _ = Task.Run(async () =>
        {
            try { await _localTtsService.SpeakIpaAsync(IpaPhrases.PictureReceived); }
            catch (Exception ex) { _logger.LogWarning($"Could not announce picture: {ex.Message}"); }

            if (wakeAgent && _waitingForWakeWord)
            {
                _logger.LogDebug("Image uploaded while idle -> waking agent.");
                CancelHangupToken();
            }
        });
    }

    protected override Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var appConfig = _appConfigMonitor.CurrentValue;

        // Set initial playback volume from config
        if (appConfig.PlaybackVolume.HasValue)
        {
            if (appConfig.PlaybackVolume >= 0 && appConfig.PlaybackVolume <= 10)
            {
                _alsaControllerService.SetPlaybackVolume(appConfig.PlaybackVolume.Value);
            }
            else
            {
                _logger.LogWarning($"Invalid PlaybackVolume value: {appConfig.PlaybackVolume}. Must be between 0 and 10.");
            }
        }

        // Enable keyboard hangup listener only when not in console debug mode
        if (appConfig.ConsoleDebugMode)
        {
            // Fire-and-forget keyboard listener; do not block ExecuteAsync
            _ = StartKeyboardSpacebarListener(cancellationToken);
        }

        // Start night mode monitor
        _ = MonitorNightModeAsync(cancellationToken);        

        return Task.Run(async () =>
        {
            // Without a network a conversation cannot work: WiFi setup then says "Please set up network"
            // and the PIN instead of "I'm ready".
            if (!await WaitForWifiStartupCheckAsync(cancellationToken))
            {
                // "Update available" comes first, so "I'm ready" stays the last thing said before
                // listening for the wake word starts.
                if (await IsUpdateAvailableAsync(cancellationToken))
                    await _localTtsService.SpeakIpaAsync(IpaPhrases.UpdateAvailable);
                await _localTtsService.SpeakIpaAsync(IpaPhrases.ImReady);
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {                                        
                    _bus.Publish<SystemOkEvent>(this);

                    // Wait for wake word (or hangup button as legitimate wake-up)
                    var wakeWord = await WaitForWakeWord(cancellationToken);

                    // App shutdown: exit without publishing or starting agent
                    if (wakeWord == null && cancellationToken.IsCancellationRequested)
                        continue;

                    // Reset night mode on activity
                    ResetNightMode();

                    // Transient notification that we got out of wake word waiting
                    _bus.Publish<WakeWordDetectedEvent>(this);

                    // No network: a conversation cannot work, so the wake word repeats the WiFi setup PIN
                    // (or restarts the setup hotspot after it timed out) instead of failing with an error.
                    if (await _wifiProvisioningService.HandleWakeWordAsync(cancellationToken))
                        continue;

                    // Retrieve agent: match wake word, or first agent when wakeWord is null (hangup wake-up)
                    var appConfig = _appConfigMonitor.CurrentValue;
                    var agentConfig = appConfig.Agents?.FirstOrDefault(t =>
                        !t.Disabled && (wakeWord == null || string.Equals(t.WakeWord, wakeWord, StringComparison.OrdinalIgnoreCase)));
                    if (agentConfig == null)
                    {
                        _logger.LogError($"Could not establish agent associated to wake word: {wakeWord}");
                        continue;
                    }

                    _logger.LogDebug($"Established agent: {agentConfig.Name}");

                    var hangupToken = GetOrCreateHangupToken(cancellationToken);

                    RealtimeAgent agent;
                    lock (_agentRunLock)
                    {
                        agent = GetOrCreateRealtimeAgent(agentConfig);
                        _agentRunning = true;
                    }

                    try
                    {
                        var runResult = await agent.RunAsync(
                            stateUpdateAction: (state) => {
                                if (state == StateUpdate.Ready)
                                    _bus.Publish<StartListeningEvent>(this);
                                else if (state == StateUpdate.SpeakingStopped)
                                    _bus.Publish<TalkLevelEvent>(new TalkLevelEvent(this, null, false));
                                else if (state == StateUpdate.SessionReplaced)
                                    ClearImagesOfEndedSession();
                            },
                            meterAction: level => _bus.Publish<TalkLevelEvent>(new TalkLevelEvent(this, level, true)),
                            pendingImages: _pendingImages,
                            cancellationToken: hangupToken);
                    }
                    finally
                    {
                        _realtimeAgentLastUsedAt = DateTime.UtcNow;

                        lock (_agentRunLock)
                        {
                            _agentRunning = false;
                            if (_agentRebuildPending)
                            {
                                _agentRebuildPending = false;
                                DisposeRealtimeAgent();
                            }
                        }

                        _bus.Publish<StopListeningEvent>(this);
                    }
                    
                }
                catch (OperationCanceledException)
                {
                    // Only exit the loop if the main cancellation token is cancelled (app shutdown)
                    // If it was just a hangup cancellation, continue the loop
                    if (cancellationToken.IsCancellationRequested)
                    {
                        _logger.LogInformation("Main loop exiting due to application shutdown.");
                        break;
                    }
                    
                    _logger.LogDebug("Operation cancelled (hangup), continuing main loop.");
                }
                catch (Exception ex)
                {
                    _bus.Publish<SystemErrorEvent>(this);

                    _logger.LogError(ex, ex.Message);

                    // Release the failed agent (and its audio devices) before speaking, so the TTS
                    // output isn't contending with the dead session's speaker/microphone.
                    _logger.LogDebug("Error recovery: disposing realtime agent.");
                    try { DisposeRealtimeAgent(); }
                    catch (Exception disposeEx) { _logger.LogWarning($"Error disposing realtime agent: {disposeEx.Message}"); }
                    _logger.LogDebug("Error recovery: agent disposed, speaking error.");

                    // The error report must never take down the main loop (an exception or hang
                    // here would leave the eyes red forever with no wake word handling).
                    try
                    {
                        using var speakCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        speakCts.CancelAfter(TimeSpan.FromSeconds(20));
                        await _localTtsService.SpeakAsync(ex.Message, maxLength: 100, cancellationToken: speakCts.Token);
                        _logger.LogDebug("Error recovery: error spoken.");
                    }
                    catch (Exception speakEx)
                    {
                        _logger.LogWarning($"Could not speak error message: {speakEx.Message}");
                    }

                    try { await Task.Delay(5000, cancellationToken); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }, cancellationToken);
    }

    // Whether a newer release that this installation can install is out. Capped, so a slow GitHub only
    // delays "I'm ready" briefly; any failure counts as no update.
    private async Task<bool> IsUpdateAvailableAsync(CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(StartupUpdateCheckTimeout);
        try
        {
            var status = await _softwareUpdateService.CheckAsync(force: false, timeoutCts.Token);
            if (status.CanInstall)
                _logger.LogInformation($"Update available: {status.Latest.Version} (installed {status.CurrentVersion}).");
            return status.CanInstall;
        }
        catch (Exception ex)
        {
            _logger.LogWarning($"Start-up update check skipped: {ex.Message}");
            return false;
        }
    }

    // Returns true when start-up went into WiFi setup mode. The wait is capped, so a stuck network
    // check never leaves NanoBot silent and deaf: the wait for NetworkManager to finish connecting,
    // the grace period, plus time for the scan, the hotspot to come up and the PIN announcement.
    private async Task<bool> WaitForWifiStartupCheckAsync(CancellationToken cancellationToken)
    {
        var timeout = WifiProvisioningService.NetworkManagerStartupTimeout
            + TimeSpan.FromSeconds(_appConfigMonitor.CurrentValue.WifiSetupOfflineGraceSeconds + 90);
        try
        {
            return await _wifiProvisioningService.StartupCheck.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning($"WiFi setup start-up check did not finish within {timeout.TotalSeconds.ToString("0")} s; carrying on.");
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<string> WaitForWakeWord(CancellationToken cancellationToken)
    {
        // Wait for wake word
        var hangupToken = GetOrCreateHangupToken(cancellationToken);
        _waitingForWakeWord = true;
        try
        {
            var wakeWord = await _wakeWordService.WaitForWakeWordAsync(hangupToken);
            if (wakeWord == null) // Got cancelled
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning($"{nameof(_wakeWordService.WaitForWakeWordAsync)} cancelled.");
                    return null;
                }

                _logger.LogWarning($"{nameof(_wakeWordService.WaitForWakeWordAsync)} cancelled due to hangup event.");
                return null;
            }
            else // Got wake word
            {
                _logger.LogDebug($"Got wake word: {wakeWord}");
                return wakeWord;
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning($"{nameof(_wakeWordService.WaitForWakeWordAsync)} cancelled.");
            return null;
        }
        finally
        {
            _waitingForWakeWord = false;
        }
    }
    private Task StartKeyboardSpacebarListener(CancellationToken cancellationToken)
    {
        return Task.Run(async () =>
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    // Skip if no console or input is redirected (e.g., service/daemon)
                    if (!Console.IsInputRedirected && Console.KeyAvailable)
                    {
                        var key = Console.ReadKey(intercept: true);
                        if (key.Key == ConsoleKey.Spacebar)
                        {
                            _logger.LogDebug("Spacebar pressed -> publishing HangupInputEvent.");
                            _bus.Publish<HangupInputEvent>(this);
                        }
                    }

                    await Task.Delay(50, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                // normal on shutdown
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Keyboard listener failed.");
            }
        }, cancellationToken);
    }

    public async Task NotifyConversationEnd()
    {
        CancelHangupToken();
    }

    /// <summary>
    /// Ends the realtime session so that the next conversation starts a new one: the model loses
    /// everything said in it, and the uploaded pictures and their transcripts are dropped with it.
    /// During a conversation this hangs up and the main loop disposes the agent when the
    /// conversation ends; otherwise the agent is disposed at once.
    /// </summary>
    public void ResetSession()
    {
        lock (_agentRunLock)
        {
            if (_agentRunning)
            {
                _agentRebuildPending = true;
                CancelHangupToken(); // ends the conversation; the main loop then disposes the agent
            }
            else
                DisposeRealtimeAgent();
        }
    }

    // Only safe while no conversation is running (the agent's session and audio devices would be
    // disposed under it): during one, use ResetSession, which defers this to the main loop.
    private void DisposeRealtimeAgent()
    {
        _realtimeAgent?.Dispose();
        _realtimeAgent = null;
        _realtimeAgentCreatedAt = null;
        _realtimeAgentLastUsedAt = null;

        ClearImagesOfEndedSession();
    }

    // Images already in an ended session are gone from the model's context; keep only those still
    // queued for delivery to the next session. Called when the agent is disposed, and when it
    // replaces a lost session with a new one (a silent reconnect).
    private void ClearImagesOfEndedSession()
    {
        _imageStore.Clear(keep: _pendingImages.Snapshot());
    }

    private CancellationToken GetOrCreateHangupToken(CancellationToken baseToken)
    {
        lock (_hangupCancellationTokenLock)
        {
            // If current token is cancelled or doesn't exist, create new one
            if (_hangupCancellationTokenSource == null || _hangupCancellationTokenSource.Token.IsCancellationRequested)
            {
                _hangupCancellationTokenSource?.Dispose();
                _hangupCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(baseToken);
            }
            return _hangupCancellationTokenSource.Token;
        }
    }

    private void CancelHangupToken()
    {
        lock (_hangupCancellationTokenLock)
        {
            _hangupCancellationTokenSource?.Cancel();
        }
    }

    private async Task MonitorNightModeAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var config = _appConfigMonitor.CurrentValue;

                if (config.NightModeEnabled)
                {
                    var idleDuration = DateTime.UtcNow - _lastActivityTime;
                    var timeout = TimeSpan.FromMinutes(config.NightModeIdleTimeoutMinutes);

                    if (idleDuration >= timeout && !_nightModeActive)
                    {
                        _logger.LogInformation("Night mode activated.");

                        _nightModeActive = true;
                        _bus.Publish<NightModeActivatedEvent>(this);
                    }
                }
                else if (_nightModeActive)
                {
                    // Night mode was disabled in config while active
                    ResetNightMode();
                }

                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in night mode monitor.");
            }
        }
    }

    private void ResetNightMode()
    {
        _lastActivityTime = DateTime.UtcNow;

        if (_nightModeActive)
        {
            _logger.LogInformation("Night mode deactivated.");

            _nightModeActive = false;
            _bus.Publish<NightModeDeactivatedEvent>(this);
        }
    }
}
