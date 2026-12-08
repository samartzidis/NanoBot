using HidSharp;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NanoBot.Configuration;
using NanoBot.Events;

namespace NanoBot.Services;

public interface IRayBitDeviceService : IHostedService
{
}

/// <summary>
/// Driver for the RayBit USB speakerphone (USB "USB Speaker Phone", Anhui LISTENAI, VID 0xF201 / PID 0x3220).
/// Only the volume up/down buttons are used. They arrive on the Consumer Control collection as input
/// report 0x01: bit 0 = Volume Increment, bit 1 = Volume Decrement, bit 2 = Mute (not used by the device).
/// One tap sends a burst of 3-4 "pressed" reports within about 130 ms, and holding a button sends a fast
/// auto-repeat stream starting about 1.1 s after the press, so presses are rate-limited per button:
/// a tap gives one volume step and holding gives a step every <see cref="MinStepInterval"/>.
/// </summary>
public class RayBitDeviceService : BackgroundService, IRayBitDeviceService
{
    private const int VendorId = 0xF201;
    private const int ProductId = 0x3220;
    private const uint ConsumerControlUsage = 0x000C0001; // Usage Page 0x0C (Consumer), Usage 0x01 (Consumer Control)
    private const byte ConsumerReportId = 0x01;
    private const byte VolumeUpBit = 0x01;
    private const byte VolumeDownBit = 0x02;
    private static readonly TimeSpan MinStepInterval = TimeSpan.FromMilliseconds(200);

    private readonly ILogger _logger;
    private readonly IEventBus _bus;
    private volatile bool _enabled;
    private long _lastVolumeUpTicks = long.MinValue / 2;
    private long _lastVolumeDownTicks = long.MinValue / 2;

    public RayBitDeviceService(
        ILogger<RayBitDeviceService> logger,
        IOptionsMonitor<AppConfig> appConfigOptionsMonitor,
        IEventBus bus)
    {
        _logger = logger;
        _bus = bus;
        _enabled = appConfigOptionsMonitor.CurrentValue.RayBitEnabled;
        appConfigOptionsMonitor.OnChange(appConfig => _enabled = appConfig.RayBitEnabled);
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        var notFoundLogged = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!_enabled)
                {
                    notFoundLogged = false;
                    await Task.Delay(1000, cancellationToken);
                    continue;
                }

                var device = FindConsumerControlDevice();
                if (device == null)
                {
                    if (!notFoundLogged)
                    {
                        _logger.LogWarning("RayBit speakerphone not found; will keep looking.");
                        notFoundLogged = true;
                    }
                    await Task.Delay(5000, cancellationToken);
                    continue;
                }

                notFoundLogged = false;
                _logger.LogInformation($"RayBit speakerphone found: {device.DevicePath}");
                await ReadReportsAsync(device, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RayBit speakerphone error; reconnecting.");
                try { await Task.Delay(5000, cancellationToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    // On Windows each top-level collection is a separate HID device; on Linux the whole interface
    // (Consumer Control + Telephony collections) is one hidraw node. Either way pick the one that
    // contains the Consumer Control collection.
    private HidDevice FindConsumerControlDevice()
    {
        foreach (var device in DeviceList.Local.GetHidDevices(VendorId, ProductId))
        {
            try
            {
                var descriptor = device.GetReportDescriptor();
                if (descriptor.DeviceItems.Any(item => item.Usages.GetAllValues().Contains(ConsumerControlUsage)))
                    return device;
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"Skipping {device.DevicePath}: {ex.Message}");
            }
        }

        return null;
    }

    private async Task ReadReportsAsync(HidDevice device, CancellationToken cancellationToken)
    {
        if (!device.TryOpen(out var stream))
            throw new IOException($"Failed to open device stream: {device.DevicePath}");

        await using (stream)
        {
            stream.ReadTimeout = 200;
            var buffer = new byte[Math.Max(device.GetMaxInputReportLength(), 2)];

            while (_enabled && !cancellationToken.IsCancellationRequested)
            {
                int bytesRead;
                try
                {
                    bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                }
                catch (TimeoutException)
                {
                    continue;
                }

                if (bytesRead == 0)
                    throw new IOException("Device stream closed.");

                DispatchReport(buffer, bytesRead);
            }
        }
    }

    private void DispatchReport(byte[] report, int length)
    {
        if (length < 2 || report[0] != ConsumerReportId)
            return;

        var now = Environment.TickCount64;

        if ((report[1] & VolumeUpBit) != 0 && TryTakeStep(ref _lastVolumeUpTicks, now))
            _bus.Publish(new VolumeCtrlUpInputEvent(this));

        if ((report[1] & VolumeDownBit) != 0 && TryTakeStep(ref _lastVolumeDownTicks, now))
            _bus.Publish(new VolumeCtrlDownInputEvent(this));
    }

    private static bool TryTakeStep(ref long lastStepTicks, long now)
    {
        if (now - lastStepTicks < (long)MinStepInterval.TotalMilliseconds)
            return false;

        lastStepTicks = now;
        return true;
    }
}
