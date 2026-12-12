using System.ComponentModel;
using Microsoft.Extensions.Logging;
using NanoBot.Services;
using NanoBot.Util;

namespace NanoBot.Plugins;

public class SystemManagerPlugin
{
    private readonly ILogger _logger;
    private readonly ISystemService _systemService;
    private readonly IAlsaControllerService _alsaControllerService;
    private readonly ILocalTtsService _localTtsService;

    public SystemManagerPlugin(
        ILogger<SystemManagerPlugin> logger,
        ISystemService systemService,
        IAlsaControllerService alsaControllerService,
        ILocalTtsService localTtsService)
    {
        _logger = logger;
        _systemService = systemService;
        _alsaControllerService = alsaControllerService;
        _localTtsService = localTtsService;
    }

    [Description(
        "*ALWAYS* call this tool when the user decided to end the conversation by saying any of these (or similar): 'Stop', 'OK, stop', 'OK', 'OK, thanks', 'Bye'.")]
    public async Task NotifyConversationStopRequested()
    {
        _logger.LogDebug($"{nameof(NotifyConversationStopRequested)} tool invoked.");

        await _systemService.NotifyConversationEnd();
    }

    [Description("Turns off the system. Only call this tool when you are clearly asked to turn yourself (the system) off.")]
    public async Task TurnOff()
    {
        _logger.LogDebug($"{nameof(TurnOff)} tool invoked.");

        await _localTtsService.SpeakIpaAsync("tˈɜːnɪŋ maɪsˈɛlf ˈɒf"); //Turning myself off

        _systemService.DisposeRealtimeAgent();

        if (PlatformUtil.IsLinuxPlatform())
        {
            ShellExecute("sudo", "shutdown now");
        }
    }

    [Description("Restarts the system. Only call this tool when you are clearly asked to restart yourself (the system).")]
    public async Task Restart()
    {
        _logger.LogDebug($"{nameof(Restart)} tool invoked.");

        await _localTtsService.SpeakIpaAsync("ɹɪstˈɑːtɪŋ"); //Restarting

        _systemService.DisposeRealtimeAgent();

        if (PlatformUtil.IsLinuxPlatform())
        {
            ShellExecute("sudo", "reboot");
        }
    }

    // Volume by voice: set and read only. For "louder"/"quieter" the model reads the level and sets a new one.
    // The speakerphone's volume buttons go through AlsaControllerService.VolumeUp/Down directly.
    [Description("Sets the playback volume to a level from 1 to 10. Example: user says 'volume 5'. For 'louder' or 'quieter', read the current level with GetVolume first and set a higher or lower one.")]
    public void SetVolume(
        [Description("The volume level to set (1-10).")] int volume)
    {
        _logger.LogDebug($"{nameof(SetVolume)} tool invoked with volume: {volume}");

        if (volume < 1 || volume > 10)
        {
            _logger.LogWarning($"Invalid volume value: {volume}. Must be between 1 and 10.");
            throw new ArgumentOutOfRangeException(nameof(volume), "Volume must be between 1 and 10.");
        }

        _alsaControllerService.SetPlaybackVolume(volume);
    }
    
    [Description("Gets the current playback volume level (0-10). Example: user says 'what is the volume'.")]
    public int GetVolume()
    {
        _logger.LogDebug($"{nameof(GetVolume)} tool invoked.");
        
        return _alsaControllerService.GetPlaybackVolume();
    }

    private async void ShellExecute(string cmd, string pars)
    {
        if (PlatformUtil.IsSupportedBoard())
        {
            try
            {
                // Create a new process to execute the shutdown command
                var processStartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = cmd,
                    Arguments = pars,
                    UseShellExecute = false,  // Ensure the process is started without a shell
                    RedirectStandardOutput = false,  // Capture output (optional)
                    RedirectStandardError = false  // Capture error output (optional)
                };

                // Start the process
                using var process = System.Diagnostics.Process.Start(processStartInfo);
                if (process != null)
                    await process.WaitForExitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error: {ex.Message}");
            }
        }
    }
}