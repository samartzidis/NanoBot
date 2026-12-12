using Microsoft.Extensions.Logging;
using NanoBot.Events;

namespace NanoBot.Services;

public interface IVolumeAnnouncerService
{
    /// <summary>
    /// Call after each volume step from a button. The new level is spoken once the steps stop.
    /// </summary>
    void Schedule();
}

/// <summary>
/// Speaks the new volume level ("seven") after the volume buttons were used, so the exact level can be heard,
/// at the loudness of speech. Steps that follow each other within <see cref="SettleDelay"/> are spoken once
/// (holding a button speaks the final level). Nothing is spoken while the agent is speaking: its speech already
/// shows the new level, and words on top of it could reach the microphone.
/// </summary>
public sealed class VolumeAnnouncerService : IVolumeAnnouncerService, IDisposable
{
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(300);

    // The agent's playback meter ticks about 10 times per second while it speaks; a tick this recent means
    // it is still speaking (a time window, so a conversation that ends without a "stopped" tick cannot
    // silence the announcement for good).
    private const long SpeakingWindowMs = 500;

    // Levels 0-10 as IPA (espeak-ng -q --ipa -v en-gb-x-rp), spoken without running espeak-ng.
    private static readonly string[] LevelIpa =
    [
        "zˈiəɹəʊ", // zero
        "wˈɒn",    // one
        "tˈuː",    // two
        "θɹˈiː",   // three
        "fˈɔː",    // four
        "fˈaɪv",   // five
        "sˈɪks",   // six
        "sˈɛvən",  // seven
        "ˈeɪt",    // eight
        "nˈaɪn",   // nine
        "tˈɛn"     // ten
    ];

    private readonly ILogger _logger;
    private readonly ILocalTtsService _localTtsService;
    private readonly IAlsaControllerService _alsaControllerService;
    private readonly Timer _timer;
    private long _lastTalkLevelTicks = long.MinValue / 2;
    private int _speaking;

    public VolumeAnnouncerService(
        ILogger<VolumeAnnouncerService> logger,
        ILocalTtsService localTtsService,
        IAlsaControllerService alsaControllerService,
        IEventBus bus)
    {
        _logger = logger;
        _localTtsService = localTtsService;
        _alsaControllerService = alsaControllerService;
        _timer = new Timer(_ => OnSettled(), null, Timeout.Infinite, Timeout.Infinite);

        bus.Subscribe<TalkLevelEvent>(e =>
            Interlocked.Exchange(ref _lastTalkLevelTicks, e.Level != null ? Environment.TickCount64 : long.MinValue / 2));
    }

    public void Schedule() => _timer.Change(SettleDelay, Timeout.InfiniteTimeSpan);

    private void OnSettled()
    {
        if (Environment.TickCount64 - Interlocked.Read(ref _lastTalkLevelTicks) < SpeakingWindowMs)
            return;

        if (Interlocked.Exchange(ref _speaking, 1) == 1)
            return;

        _ = AnnounceAsync();
    }

    private async Task AnnounceAsync()
    {
        try
        {
            var level = _alsaControllerService.GetPlaybackVolume();
            if (level >= 0 && level < LevelIpa.Length)
                await _localTtsService.SpeakIpaAsync(LevelIpa[level]);
        }
        catch (Exception ex)
        {
            _logger.LogWarning($"Could not speak the volume level: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _speaking, 0);
        }
    }

    public void Dispose() => _timer.Dispose();
}
