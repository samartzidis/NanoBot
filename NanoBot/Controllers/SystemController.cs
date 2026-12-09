using NanoBot.Configuration;
using NanoBot.Services;
using NanoBot.Util;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NanoBot.Controllers;

[ApiController]
[Route("api/[controller]")]
public class SystemController : ControllerBase
{
    private readonly ILogger<SystemController> _logger;
    private readonly AppConfig _appConfig;
    private readonly ISystemInfoService _systemInfoService;
    private readonly IServiceRestartService _serviceRestartService;

    public SystemController(ILogger<SystemController> logger,
        IOptions<AppConfig> appConfig,
        ISystemInfoService systemInfoService,
        IServiceRestartService serviceRestartService
        )
    {
        _logger = logger;
        _appConfig = appConfig.Value;
        _systemInfoService = systemInfoService;
        _serviceRestartService = serviceRestartService;
    }

    // Also reachable in WiFi setup mode (see WifiSetupPortalMiddleware), for the version in the page header.
    [HttpGet("Version")]
    public IActionResult Version() => Ok(new { version = AppVersion.Short });

    /// <summary>Whether NanoBot can restart its own service, and an id that changes with every start.</summary>
    [HttpGet("Service")]
    public IActionResult Service() => Ok(_serviceRestartService.GetInfo());

    /// <summary>Restarts NanoBot's systemd service (Linux, running as a service as root).</summary>
    [HttpPost("Restart")]
    public IActionResult Restart() =>
        _serviceRestartService.TryRestart(out var error) ? Accepted() : Conflict(new { error });

    [HttpGet("GetStatus")]
    public async Task<IActionResult> GetStatus(CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _systemInfoService.GetStatusAsync(cancellationToken));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading system status.");
            return StatusCode(500, new { error = "Failed to read system status" });
        }
    }

    [HttpGet("GetLogs")]
    public async Task<IActionResult> GetLogs(long lastPosition = 0, string lastFile = null)
    {
        try
        {
            // Path to the log directory
            var logDirectory = Directory.GetCurrentDirectory();
            var logFiles = Directory.GetFiles(logDirectory, "log*.txt")
                .Select(file => new FileInfo(file))
                .OrderByDescending(fileInfo => fileInfo.LastWriteTime)
                .FirstOrDefault();

            if (logFiles == null)
            {
                return Ok(new { fileName = (string)null, lines = new List<string>(), totalLines = 0, fileChanged = false, newPosition = 0L });
            }

            // Check if file has changed (rotation detection)
            bool fileChanged = lastFile != null && lastFile != logFiles.Name;
            
            // If file changed, start from beginning, otherwise start from last position
            long startPosition = fileChanged ? 0 : lastPosition;
            
            var (lines, newPosition) = await ReadLinesFromPositionAsync(logFiles.FullName, startPosition, CancellationToken.None);

            return Ok(new { 
                fileName = logFiles.Name, 
                lines = lines, 
                totalLines = lines.Count,
                hasNewLines = lines.Count > 0,
                fileChanged = fileChanged,
                newPosition = newPosition
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading log file.");
            return StatusCode(500, new { error = "Failed to read log file" });
        }
    }

    private async Task<(List<string> lines, long newPosition)> ReadLinesFromPositionAsync(string filePath, long startPosition, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        long currentPosition = startPosition;
        
        try
        {
            await using var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            
            // If we're not at the beginning, seek to the start position
            if (startPosition > 0)
            {
                fileStream.Seek(startPosition, SeekOrigin.Begin);
            }
            
            using var streamReader = new StreamReader(fileStream);
            
            // Read ALL lines from the current position to the end of file
            string line;
            while ((line = await streamReader.ReadLineAsync(cancellationToken)) != null)
            {
                lines.Add(line);
                currentPosition = fileStream.Position;
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected while reading - return what we have so far
            _logger.LogDebug("Reading log file cancelled by client");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error reading from position {StartPosition}, falling back to reading entire file", startPosition);
            // Fallback to reading entire file if position-based reading fails
            var fallbackLines = await ReadEntireFileAsync(filePath, cancellationToken);
            return (fallbackLines, 0);
        }
        
        return (lines, currentPosition);
    }

    private async Task<List<string>> ReadEntireFileAsync(string filePath, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        
        try
        {
            await using var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var streamReader = new StreamReader(fileStream);
            
            // Read all lines from the file
            string line;
            while ((line = await streamReader.ReadLineAsync(cancellationToken)) != null)
            {
                lines.Add(line);
            }
        }
        catch (OperationCanceledException)
        {
            // Client disconnected while reading - return what we have so far
            _logger.LogDebug("Reading entire file cancelled by client");
        }
        
        return lines;
    }
}