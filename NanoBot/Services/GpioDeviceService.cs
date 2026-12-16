using NanoBot.Events;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Device.Gpio;
using System.Device.Gpio.Drivers;
using System.Device.Pwm;
using NanoBot.Util;

namespace NanoBot.Services;

public enum GpioDeviceLedColor
{
    Off,
    White,
    Red,
    Green,
    LightGreen,
    Blue,    
    Yellow,
    Cyan,
    Magenta,
    Orange,
    Rainbow // cycles through the colour wheel (eye colour only; animated while the eyes are idle)
}

public interface IGpioDeviceService : IHostedService
{
    public GpioDeviceLedColor DefaultLedColour { get; set; }

    /// <summary>
    /// Shows <paramref name="colour"/> for <paramref name="duration"/>, overriding every other LED
    /// state (except shutdown) while it lasts; the LED then returns to whatever it would show anyway.
    /// A new blink replaces one still in progress. Defaults to red for one second.
    /// </summary>
    void Blink(GpioDeviceLedColor colour = GpioDeviceLedColor.Red, TimeSpan? duration = null);
}

public class GpioDeviceService : BackgroundService, IGpioDeviceService
{
    public GpioDeviceLedColor DefaultLedColour { get; set; } = GpioDeviceLedColor.White;

    // Per-board wiring: red/green are hardware PWM channels on pwmchip0, blue and the button are GPIO line
    // offsets on the GPIO chip given by GpioChip (null = the library's default chip).
    private sealed record BoardPins(int RedPwmChannel, int GreenPwmChannel, int BluePin, int ButtonPin, int? GpioChip = null);

    // GPIO18 (Physical Pin 12) = PWM0, GPIO19 (Physical Pin 35) = PWM1, blue GPIO16 (Pin 36), button GPIO26 (Pin 37).
    private static readonly BoardPins RaspberryPiPins = new(RedPwmChannel: 0, GreenPwmChannel: 1, BluePin: 16, ButtonPin: 26);

    // Orange Pi Zero 2W (H616): red PWM on Pin 32, green PWM on Pin 33, blue PC12 (Pin 36) = 2*32+12,
    // button PI16 (Pin 37) = 8*32+16. The main 288-line pinctrl (300b000.pinctrl) is gpiochip1 here; gpiochip0
    // is the 32-line PL bank (needs libgpiod 2.x, libgpiod.so.3). Line offsets to be confirmed with gpioinfo.
    private static readonly BoardPins OrangePiPins = new(RedPwmChannel: 1, GreenPwmChannel: 2, BluePin: 76, ButtonPin: 272, GpioChip: 1);

    private readonly BoardPins _pins = PlatformUtil.IsOrangePi() ? OrangePiPins : RaspberryPiPins;

    private readonly ILogger _logger;
    private readonly IEventBus _bus;
    private readonly GpioController _gpioController;
    private readonly PwmChannel _redPwmChannel;
    private readonly PwmChannel _greenPwmChannel;

    private const int PwmFrequency = 1000; // 1kHz frequency for smooth LED control

    // Rainbow eye colour: one trip round the colour wheel per cycle, stepped about 30 times per second.
    // Blue is an on/off GPIO pin, so it switches halfway between green and cyan and between magenta and red.
    private const int RainbowCycleMs = 1000;
    private static readonly TimeSpan RainbowStepInterval = TimeSpan.FromMilliseconds(33);

    // Holding the button this long starts WiFi setup when it is let go (so a stuck button never does);
    // a shorter press is the usual hang-up / wake-up, also sent on release.
    private static readonly TimeSpan LongPressTime = TimeSpan.FromSeconds(5);

    private bool _buttonPressed;
    private long _buttonPressedAtMs;
    private bool _isLongPress; // shown on the eyes while the button is still held
    private bool _isShutdown, _isListening, _isFunctionInvoking, _isWakeWordDetected, _isError, _isNoiseDetected, _isNightMode, _isWifiSetup, _isUpdating;
    private byte? _talkLevel;

    // Active Blink override (null = none). UpdateLed runs on bus publisher threads and on the blink
    // timer, so LED decisions and writes are serialised with _ledLock.
    private GpioDeviceLedColor? _blinkColor;
    private CancellationTokenSource _blinkCts;
    private readonly object _ledLock = new();

    // Track the last LED state actually applied so we can short-circuit redundant updates.
    // The TalkLevelEvent published by Speaker fires ~10x per second while audio is in the
    // playback buffer; without this, every tick re-asserts (and re-logs) whichever higher-
    // priority colour UpdateLed picks (Blue during function-invoking, Red during error, etc.).
    // Exactly one of these will be non-null at any time, matching how UpdateLed sets the LED:
    // _lastAppliedColor when an enum colour was applied, _lastAppliedRgb when a raw byte
    // triple was applied (the talk-level brightness modulation path).
    private GpioDeviceLedColor? _lastAppliedColor;
    private (byte r, byte g, bool b)? _lastAppliedRgb;

    public GpioDeviceService(ILogger<GpioDeviceService> logger, IEventBus bus)
    {
        _logger = logger;
        _bus = bus;

        if (PlatformUtil.IsSupportedBoard())
        {
            _gpioController = _pins.GpioChip is { } chip
                ? new GpioController(new LibGpiodV2Driver(chip))
                : new GpioController();

            // Initialize PWM channels for Red and Green LEDs
            // Red and Green use hardware PWM - on the Raspberry Pi this requires dtoverlay=pwm-2chan in /boot/config.txt
            _redPwmChannel = PwmChannel.Create(0, _pins.RedPwmChannel, PwmFrequency);
            _redPwmChannel.DutyCycle = 0.0;
            _redPwmChannel.Start();


            _greenPwmChannel = PwmChannel.Create(0, _pins.GreenPwmChannel, PwmFrequency);
            _greenPwmChannel.DutyCycle = 0.0;
            _greenPwmChannel.Start();

            // Blue LED uses simple GPIO output - no PWM
            _gpioController.OpenPin(_pins.BluePin, PinMode.Output);
        }

        WireUpEventHandlers();
    }        
    
    private void WireUpEventHandlers()
    {
        _bus.Subscribe<ShutdownEvent>(e => { ResetTransientStates();  _isShutdown = true; UpdateLed(); });

        _bus.Subscribe<SystemErrorEvent>(e => { ResetTransientStates(); _isError = true; UpdateLed(); });
        _bus.Subscribe<SystemOkEvent>(e => { ResetTransientStates(); _isError = false; UpdateLed(); });

        _bus.Subscribe<StartListeningEvent>(e => { ResetTransientStates(); _isListening = true; UpdateLed(); });
        _bus.Subscribe<StopListeningEvent>(e => { ResetTransientStates(); _isListening = false; UpdateLed(); });

        _bus.Subscribe<FunctionInvokingEvent>(e => { ResetTransientStates(); _isFunctionInvoking = true; UpdateLed(); });
        _bus.Subscribe<FunctionInvokedEvent>(e => { ResetTransientStates(); _isFunctionInvoking = false; UpdateLed(); });

        _bus.Subscribe<WakeWordDetectedEvent>(e => { ResetTransientStates(); _isWakeWordDetected = true; UpdateLed(); });

        _bus.Subscribe<NoiseDetectedEvent>(e => { ResetTransientStates(); _isNoiseDetected = true; UpdateLed(); });
        _bus.Subscribe<SilenceDetectedEvent>(e => { ResetTransientStates(); _isNoiseDetected = false; UpdateLed(); });

        _bus.Subscribe<TalkLevelEvent>(e => { ResetTransientStates(); _talkLevel = e.Level; UpdateLed(); });

        _bus.Subscribe<NightModeActivatedEvent>(e => { _isNightMode = true; UpdateLed(); });
        _bus.Subscribe<NightModeDeactivatedEvent>(e => { _isNightMode = false; UpdateLed(); });

        _bus.Subscribe<WifiSetupStartedEvent>(e => { _isWifiSetup = true; UpdateLed(); });
        _bus.Subscribe<WifiSetupEndedEvent>(e => { _isWifiSetup = false; UpdateLed(); });

        _bus.Subscribe<SoftwareUpdateStartedEvent>(e => { _isUpdating = true; UpdateLed(); });
        _bus.Subscribe<SoftwareUpdateEndedEvent>(e => { _isUpdating = false; UpdateLed(); });

        _bus.Subscribe<LedBlinkEvent>(e => Blink(e.Colour ?? GpioDeviceLedColor.Red, e.Duration));
    }

    public void Blink(GpioDeviceLedColor colour = GpioDeviceLedColor.Red, TimeSpan? duration = null)
    {
        var blinkDuration = duration ?? TimeSpan.FromSeconds(1);

        CancellationToken token;
        lock (_ledLock)
        {
            _blinkCts?.Cancel();
            _blinkCts = new CancellationTokenSource();
            token = _blinkCts.Token;
            _blinkColor = colour;
            UpdateLed();
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(blinkDuration, token);
            }
            catch (OperationCanceledException)
            {
                return; // replaced by a newer blink, which owns _blinkColor now
            }

            lock (_ledLock)
            {
                if (token.IsCancellationRequested)
                    return;
                _blinkColor = null;
                UpdateLed();
            }
        });
    }

    private void ResetTransientStates()
    {
        _isWakeWordDetected = false;
        _isNoiseDetected = false;
        _talkLevel = null;
    }

    private void UpdateLed()
    {
        lock (_ledLock)
            ApplyLed();
    }

    private void ApplyLed()
    {
        // First decide what the LED *should* show, then short-circuit if it's already showing
        // exactly that. This avoids redundant log spam and PWM/GPIO writes when an event fires
        // that doesn't actually change the visible state (e.g. TalkLevelEvent ticks while a
        // higher-priority state like Blue/Red owns the LED).
        GpioDeviceLedColor? desiredColor = null;
        (byte r, byte g, bool b)? desiredRgb = null;

        if (_isShutdown)
            desiredColor = GpioDeviceLedColor.Off;
        else if (_isLongPress)
            desiredColor = GpioDeviceLedColor.Magenta; // letting go of the button now starts WiFi setup
        else if (_blinkColor.HasValue)
            desiredColor = _blinkColor;
        else if (_isUpdating)
            desiredRgb = GetRainbowColour(); // downloading/installing a software update
        else if (_isError)
            desiredColor = GpioDeviceLedColor.Red;
        else if (_isWifiSetup)
            desiredColor = GpioDeviceLedColor.Magenta; // WiFi setup hotspot is up (no network)
        else if (_isFunctionInvoking)
            desiredColor = GpioDeviceLedColor.Blue;
        else if (_talkLevel.HasValue)
            desiredRgb = (0, _talkLevel.Value, false);
        else if (_isListening)
            desiredColor = GpioDeviceLedColor.LightGreen;
        else if (_isWakeWordDetected)
            desiredColor = GpioDeviceLedColor.Orange;
        else if (_isNoiseDetected)
            desiredColor = GpioDeviceLedColor.Yellow;
        else if (_isNightMode)
            desiredColor = GpioDeviceLedColor.Off;
        else if (DefaultLedColour == GpioDeviceLedColor.Rainbow)
            desiredRgb = GetRainbowColour(); // advanced by AnimateRainbowAsync
        else
            desiredColor = DefaultLedColour;

        if (desiredColor.HasValue)
        {
            if (desiredColor == _lastAppliedColor)
                return;
            _lastAppliedColor = desiredColor;
            _lastAppliedRgb = null;
            SetLedColor(desiredColor.Value);
        }
        else if (desiredRgb.HasValue)
        {
            if (desiredRgb == _lastAppliedRgb)
                return;
            _lastAppliedRgb = desiredRgb;
            _lastAppliedColor = null;
            SetLedColor(desiredRgb.Value.r, desiredRgb.Value.g, desiredRgb.Value.b, log: false);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        if (!PlatformUtil.IsSupportedBoard())
        {
            _logger.LogDebug($"{nameof(ExecuteAsync)} exiting immediately because executing platform is not a Raspberry Pi or Orange Pi.");
            return;
        }

        _gpioController.OpenPin(_pins.ButtonPin, PinMode.InputPullUp);

        _ = AnimateRainbowAsync(cancellationToken);

        while (!cancellationToken.IsCancellationRequested)
        {
            var pinValue = _gpioController.Read(_pins.ButtonPin);
            if (pinValue == PinValue.Low && !_buttonPressed)
            {
                _logger.LogDebug("Button pressed.");
                _buttonPressed = true;
                _buttonPressedAtMs = Environment.TickCount64;
            }
            else if (pinValue == PinValue.Low)
            {
                if (!_isLongPress && Environment.TickCount64 - _buttonPressedAtMs >= LongPressTime.TotalMilliseconds)
                {
                    _logger.LogInformation($"Button held {LongPressTime.TotalSeconds.ToString("0")} s: letting go now starts WiFi setup.");
                    _isLongPress = true;
                    UpdateLed();
                    _bus.Publish(new ButtonLongPressEvent(this, released: false));
                }
            }
            else if (_buttonPressed)
            {
                _logger.LogDebug("Button released.");
                _buttonPressed = false;

                if (_isLongPress)
                {
                    _isLongPress = false;
                    UpdateLed();
                    _bus.Publish(new ButtonLongPressEvent(this, released: true));
                }
                else
                {
                    _bus.Publish<HangupInputEvent>(this);
                }
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    // While a software update runs or the eye colour is Rainbow, re-evaluates the LED on every step. ApplyLed
    // shows the rainbow only when no higher-priority state owns the LED, and skips the write when nothing changed.
    private async Task AnimateRainbowAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(RainbowStepInterval);
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                if (_isUpdating || DefaultLedColour == GpioDeviceLedColor.Rainbow)
                    UpdateLed();
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Rainbow eye animation stopped.");
        }
    }

    // The colour wheel in 6 segments of 255 steps, at the current point of the cycle.
    private static (byte r, byte g, bool b) GetRainbowColour()
    {
        var h = (int)(Environment.TickCount64 % RainbowCycleMs * 1530 / RainbowCycleMs);
        var f = (byte)(h % 255);
        return (h / 255) switch
        {
            0 => (255, f, false),                // red -> yellow
            1 => ((byte)(255 - f), 255, false),  // yellow -> green
            2 => (0, 255, f >= 128),             // green -> cyan (blue switches on)
            3 => (0, (byte)(255 - f), true),     // cyan -> blue
            4 => (f, 0, true),                   // blue -> magenta
            _ => (255, 0, f < 128)               // magenta -> red (blue switches off)
        };
    }

    private void SetLedColor(GpioDeviceLedColor color, bool log = true)
    {
        if (log)
            _logger.LogDebug($"{nameof(SetLedColor)}: {@color}");

        switch (color)
        {
            case GpioDeviceLedColor.Red:
                SetLedColor(255, 0, false, log);
                break;
            case GpioDeviceLedColor.Green:
                SetLedColor(0, 255, false, log);
                break;
            case GpioDeviceLedColor.LightGreen:
                SetLedColor(0, 16, false, log);
                break;
            case GpioDeviceLedColor.Blue:
                SetLedColor(0, 0, true, log);
                break;            
            case GpioDeviceLedColor.Cyan:
                SetLedColor(0, 255, true, log);
                break;
            case GpioDeviceLedColor.Magenta:
                SetLedColor(255, 0, true, log);
                break;
            case GpioDeviceLedColor.White:
                SetLedColor(255, 255, true, log);
                break;
            case GpioDeviceLedColor.Yellow:
                SetLedColor(255, 128, false, log);
                break;
            case GpioDeviceLedColor.Orange:
                SetLedColor(255, 64, false, log);
                break;
            case GpioDeviceLedColor.Off:
                SetLedColor(0, 0, false, log);
                break;
            default:
                break;
        }
    }

    private void SetLedColor(byte red, byte green, bool blue, bool log = true)
    {
        if (log)
            _logger.LogDebug($"{nameof(SetLedColor)}: r={red}, g={green}, b={blue}");

        if (PlatformUtil.IsSupportedBoard())
        {
            if (_redPwmChannel != null)
                _redPwmChannel.DutyCycle = (double)red / 255.0;

            if (_greenPwmChannel != null)
                _greenPwmChannel.DutyCycle = (double)green / 255.0;

            _gpioController.Write(_pins.BluePin, blue ? PinValue.High : PinValue.Low);
        }
    }    
    
    public override void Dispose()
    {
        if (PlatformUtil.IsSupportedBoard())
        {
            // Clean up PWM channels
            if (_redPwmChannel != null)
            {
                _redPwmChannel.Stop();
                _redPwmChannel.Dispose();
            }
            if (_greenPwmChannel != null)
            {
                _greenPwmChannel.Stop();
                _greenPwmChannel.Dispose();
            }

            // Clean up GPIO resources
            _gpioController.ClosePin(_pins.BluePin);
            //_gpioController.ClosePin(SpeakerPin);
            _gpioController.Dispose();
            base.Dispose();
        }
    }
}