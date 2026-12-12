using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NanoBot.Events;
using NanoBot.Util;

namespace NanoBot.Services;

public interface IVolumeKeysService : IHostedService
{
}

/// <summary>
/// Volume buttons of any brand (Linux), always on. Speakerphones send the standard USB "Volume
/// Increment/Decrement" codes, which the kernel turns into KEY_VOLUMEUP/KEY_VOLUMEDOWN on a /dev/input/eventN
/// device, the same as a keyboard's volume keys. This service reads every input device that has those keys and
/// publishes the volume events; device drivers such as S330DeviceService handle only their other buttons and
/// lights. Some devices send several presses for one tap (the RayBit sends 3 within ~130 ms), so each key gives
/// at most one step per <see cref="MinStepInterval"/>: a tap is one step, holding gives about 5 steps/s.
/// </summary>
public class VolumeKeysService : BackgroundService, IVolumeKeysService
{
    private const string InputClassDir = "/sys/class/input";
    private const ushort EvKey = 0x01;
    private const ushort KeyVolumeDown = 114;
    private const ushort KeyVolumeUp = 115;
    private static readonly TimeSpan RescanInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MinStepInterval = TimeSpan.FromMilliseconds(200);

    // struct input_event: struct timeval (two longs), __u16 type, __u16 code, __s32 value
    private static readonly int TimevalSize = 2 * IntPtr.Size;
    private static readonly int EventSize = TimevalSize + 8;

    private readonly ILogger _logger;
    private readonly IEventBus _bus;
    private readonly ConcurrentDictionary<string, Thread> _readers = new();
    private readonly object _stepLock = new();
    private long _lastVolumeUpTicks = long.MinValue / 2;
    private long _lastVolumeDownTicks = long.MinValue / 2;

    public VolumeKeysService(ILogger<VolumeKeysService> logger, IEventBus bus)
    {
        _logger = logger;
        _bus = bus;
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        if (!PlatformUtil.IsLinuxPlatform())
            return;

        var noneFoundLogged = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                foreach (var (eventName, deviceName) in FindVolumeKeyDevices())
                {
                    var path = $"/dev/input/{eventName}";
                    if (_readers.ContainsKey(path))
                        continue;

                    var thread = new Thread(() => ReadEvents(path, cancellationToken))
                    {
                        IsBackground = true,
                        Name = $"VolumeKeys {eventName}"
                    };
                    if (_readers.TryAdd(path, thread))
                    {
                        _logger.LogInformation($"Volume keys: reading {path} ({deviceName}).");
                        thread.Start();
                    }
                }

                if (_readers.IsEmpty && !noneFoundLogged)
                {
                    _logger.LogInformation("Volume keys: no input device with volume keys found; will keep looking.");
                    noneFoundLogged = true;
                }
                else if (!_readers.IsEmpty)
                {
                    noneFoundLogged = false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Volume keys: device scan failed.");
            }

            try { await Task.Delay(RescanInterval, cancellationToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    // Input devices whose key capabilities include KEY_VOLUMEUP or KEY_VOLUMEDOWN: (eventN, device name).
    private IEnumerable<(string EventName, string DeviceName)> FindVolumeKeyDevices()
    {
        if (!Directory.Exists(InputClassDir))
            yield break;

        foreach (var dir in Directory.GetDirectories(InputClassDir, "event*"))
        {
            string capabilities;
            string name;
            try
            {
                capabilities = File.ReadAllText(Path.Combine(dir, "device", "capabilities", "key"));
                var nameFile = Path.Combine(dir, "device", "name");
                name = File.Exists(nameFile) ? File.ReadAllText(nameFile).Trim() : "unknown";
            }
            catch (IOException)
            {
                continue; // no key capabilities, or the device went away
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            if (HasKey(capabilities, KeyVolumeUp) || HasKey(capabilities, KeyVolumeDown))
                yield return (Path.GetFileName(dir), name);
        }
    }

    // The capabilities file is a bitmap written as hex words of the kernel's long size, most significant
    // word first, e.g. "3 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 1c000000000000 0".
    private static bool HasKey(string capabilities, int key)
    {
        var words = capabilities.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var bitsPerWord = IntPtr.Size * 8;
        var wordIndex = key / bitsPerWord; // counted from the last word
        if (wordIndex >= words.Length)
            return false;

        if (!ulong.TryParse(words[words.Length - 1 - wordIndex], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var word))
            return false;

        return (word & (1UL << (key % bitsPerWord))) != 0;
    }

    // Runs on its own thread: a read on an input device blocks until there is an event, and cannot be
    // cancelled. It ends when the device is unplugged (the read fails) and is started again by the scan
    // when the device comes back. At shutdown the background thread simply ends with the process.
    private void ReadEvents(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 0);
            var buffer = new byte[EventSize * 64];

            while (!cancellationToken.IsCancellationRequested)
            {
                var bytesRead = stream.Read(buffer, 0, buffer.Length);
                if (bytesRead <= 0)
                    break;

                for (var offset = 0; offset + EventSize <= bytesRead; offset += EventSize)
                {
                    var type = BitConverter.ToUInt16(buffer, offset + TimevalSize);
                    var code = BitConverter.ToUInt16(buffer, offset + TimevalSize + 2);
                    var value = BitConverter.ToInt32(buffer, offset + TimevalSize + 4);

                    // value: 1 = pressed, 2 = auto-repeat while held, 0 = released
                    if (type == EvKey && value is 1 or 2)
                        HandleKey(code);
                }
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation($"Volume keys: stopped reading {path} ({ex.Message}).");
        }
        catch
        {
            // Shutting down
        }
        finally
        {
            _readers.TryRemove(path, out _);
        }
    }

    private void HandleKey(ushort code)
    {
        var now = Environment.TickCount64;

        if (code == KeyVolumeUp && TryTakeStep(ref _lastVolumeUpTicks, now))
            _bus.Publish(new VolumeCtrlUpInputEvent(this));
        else if (code == KeyVolumeDown && TryTakeStep(ref _lastVolumeDownTicks, now))
            _bus.Publish(new VolumeCtrlDownInputEvent(this));
    }

    // Several devices may report keys at once, each on its own thread.
    private bool TryTakeStep(ref long lastStepTicks, long now)
    {
        lock (_stepLock)
        {
            if (now - lastStepTicks < (long)MinStepInterval.TotalMilliseconds)
                return false;

            lastStepTicks = now;
            return true;
        }
    }
}
