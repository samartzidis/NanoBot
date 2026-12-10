using System.Diagnostics;
using Microsoft.Extensions.Logging;
using NanoBot.Util;

namespace NanoBot.Services;

public sealed record ServiceRestartInfo(
    bool CanRestart,
    // Why NanoBot cannot restart itself here (null when it can).
    string Reason,
    // Changes with every start of the process, so the web page can tell when the restart has happened.
    string InstanceId);

public interface IServiceRestartService
{
    ServiceRestartInfo GetInfo();

    /// <summary>Says "Restarting" and asks systemd to restart NanoBot's service, in the background.</summary>
    bool TryRestart(out string error);
}

/// <summary>
/// Restarts NanoBot's own systemd service on request from the web page (Linux, running as a service as root).
/// Uses "systemctl --no-block restart": systemd queues the restart and carries it out itself, so it is
/// not affected by this process (and the systemctl call) being stopped as part of it.
/// </summary>
public class ServiceRestartService : IServiceRestartService
{
    private static readonly string InstanceId = Guid.NewGuid().ToString("N");

    private const string RestartingIpa = "ɹɪstˈɑːtɪŋ"; // Restarting

    private readonly ILogger<ServiceRestartService> _logger;
    private readonly ILocalTtsService _localTtsService;
    private readonly Lazy<string> _problem;
    private int _restarting;

    public ServiceRestartService(ILogger<ServiceRestartService> logger, ILocalTtsService localTtsService)
    {
        _logger = logger;
        _localTtsService = localTtsService;
        _problem = new Lazy<string>(FindProblem);
    }

    public ServiceRestartInfo GetInfo() => new(_problem.Value == null, _problem.Value, InstanceId);

    public bool TryRestart(out string error)
    {
        error = _problem.Value;
        if (error != null)
            return false;

        if (Interlocked.Exchange(ref _restarting, 1) == 1)
        {
            error = "A restart is already in progress.";
            return false;
        }

        _ = Task.Run(RestartAsync);
        return true;
    }

    private static string FindProblem()
    {
        if (!OperatingSystem.IsLinux())
            return "Restarting from the web page is only available on Linux.";

        if (Environment.UserName != "root")
            return "NanoBot must run as root to restart its service.";

        if (SystemdUtil.OwnServiceUnit == null)
            return "NanoBot is not running as a systemd service.";

        if (!File.Exists(SystemdUtil.SystemctlPath))
            return $"{SystemdUtil.SystemctlPath} was not found.";

        return null;
    }

    private async Task RestartAsync()
    {
        var unit = SystemdUtil.OwnServiceUnit;
        _logger.LogInformation($"Restarting {unit} on request from the web page.");

        try
        {
            using var speakCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await _localTtsService.SpeakIpaAsync(RestartingIpa, speakCts.Token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning($"Could not speak restart message: {ex.Message}");
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = SystemdUtil.SystemctlPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var arg in new[] { "--no-block", "restart", unit })
                startInfo.ArgumentList.Add(arg);

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start systemctl.");
            var stderr = process.StandardError.ReadToEndAsync();
            await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
                throw new InvalidOperationException((await stderr).Trim());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Could not restart {unit}: {ex.Message}");
            Interlocked.Exchange(ref _restarting, 0);
        }
    }
}
