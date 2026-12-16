using Azure.AI.OpenAI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NanoBot.Events;
using NanoBot.Services;
using OpenAI.Realtime;
using Pv;
using System.ClientModel;
using System.Threading.Channels;
using System.Text;

namespace NanoBot.Util;

public sealed class RealtimeAgentOptions
{
    public string Model { get; set; }
    public string Voice { get; set; }
    public string Instructions { get; set; }
    public string OpenAiApiKey { get; set; }
    public string OpenAiEndpoint { get; set; }
    public float SpeechSpeed { get; set; } = 1.0f;
    public int? ConversationInactivityTimeoutSeconds { get; set; }    
}

public enum RealtimeAgentRunResult
{
    Cancelled,
    InactivityTimeout
}

public enum StateUpdate
{
    Ready,
    SpeakingStarted,
    SpeakingStopped,

    /// <summary>The previous session was lost and replaced by a new one: everything in it is gone.</summary>
    SessionReplaced
}

/// <summary>
/// Manages a realtime conversation session with OpenAI using local VAD (Voice Activity Detection).
/// The session persists across multiple RunAsync calls until the object is disposed.
/// </summary>
public sealed class RealtimeAgent : IDisposable
{
    // Audio configuration - must match Realtime API requirements.
    // Output sample rate (24kHz) is fixed by AudioOutputEngine.Format, which Speaker renders into.
    private const int VadSampleRate = 16000; // Silero VAD uses 16kHz
    private const int FrameLength = 512; // Frame size for VAD (matches 16kHz requirement)
    private const float VadThreshold = 0.7f; // Threshold for VAD to detect speech
    private const int MinSpeechFrames = 3; // Minimum consecutive speech frames to start recording
    private const int MinSpeechFramesForBargeIn = 2; // Fewer frames needed for barge-in (faster response)
    private const float BargeInVadThreshold = 0.85f; // Triggering frame must reach this; our own echo peaked at 0.70-0.80, real interruptions at 0.90+
    private const int SilenceFramesToStop = 50; // ~1.6 seconds of silence to stop recording
    private const int MinSpeechFramesToSend = 6; // ~0.2 s of speech; shorter segments (a click, a cough, our own echo) are dropped
    private const int PreBufferFrames = 15; // Keep ~0.5s of audio before speech is detected

    // Well-known Realtime API error code (RealtimeError.Code). Benign race: we sent
    // response.cancel for a barge-in but the server already finished the response naturally
    // before our cancel arrived. Logged as a warning and ignored instead of faulting the session.
    // See https://community.openai.com/t/how-to-properly-cancel-response-on-websockets/1370880
    private const string ErrCodeResponseCancelNotActive = "response_cancel_not_active";

    // The server rejects a barge-in conversation.item.truncate whose audio_end_ms is past the end
    // of the item's audio ("Audio content of Xms is already shorter than Yms"). Truncating an item
    // that has already finished is accepted; only a point past its end is rejected. The item's
    // length is counted before the SpeechSpeed change, so before the truncate point was scaled by
    // SpeechSpeed (barge-in code) a late barge-in at speed 0.9 went past the end. Since that
    // scaling, not expected (checked 2026-12-16, gpt-realtime-2.1-mini, speeds 0.5-1.5: a
    // truncate at the very end of playback lands 0 ms (speed 1.0) to ~100 ms inside the item), so
    // seeing it means the playback position maths is off. Still ignored rather than faulting the
    // session: a failed truncate only means the model assumes a little more of its answer was heard.
    // "invalid_value" alone is too generic to blanket-ignore, so this also checks the message text.
    // There is nothing better to match on (checked 2026-12-16): the server leaves event_id and
    // param empty in this error even when the truncate carries an event_id (it does echo it for
    // response_cancel_not_active), and the OpenAI SDK, up to 2.15.0, has no constants for any
    // Realtime error codes.
    private const string ErrCodeInvalidValue = "invalid_value";
    private const string ErrMessageAudioContentAlreadyShorter = "already shorter";

    // Benign: response.create was sent while another response was still active. The server rejects
    // only that request; the session and the active response carry on. CancelPendingResponseAsync
    // is meant to prevent this, so seeing it in a log means a path was missed.
    private const string ErrCodeConversationAlreadyHasActiveResponse = "conversation_already_has_active_response";

    // A cancel requested before the pending response's response.created arrived applies to the next
    // response.created, but only within this window, so a request the server never answered cannot
    // make a much later response get dropped.
    private static readonly TimeSpan PendingCancelMaxAge = TimeSpan.FromSeconds(10);

    private readonly IReadOnlyList<AIFunction> _tools;
    private readonly ILogger _logger;
    private readonly IEventBus _bus;
    private readonly RealtimeAgentOptions _options;
    private readonly AudioOutputEngine _audioOutputEngine;
    // Images a tool asked to show again; added after that tool's output (see ImageViewQueue)
    private readonly ImageViewQueue _imageViews;
    private readonly object _speakerLock = new();
    private readonly Dictionary<string, StringBuilder> _functionArgumentBuildersById = new();

    private RealtimeClient _realtimeClient;
    private RealtimeSessionClient _session;
    private bool _disposed;

    // Receive task runs for the lifetime of the session (not per RunAsync call)
    private Task _receiveTask;
    // Session CTS is independent - only cancelled on dispose, not on RunAsync cancellation
    private CancellationTokenSource _sessionCts;

    // Shared state between receive task and audio loop. _currentSpeaker is where receive-side
    // audio is written to; null during audio-device transitions and outside of RunAsync.
    private Speaker _currentSpeaker;

    // True between the start of RunAsync's audio-capture loop and the finally that tears it down.
    // Used by FaultSession to distinguish a real user-visible failure (true => publish
    // SystemErrorEvent for red eyes) from a background session ending while we're idle waiting
    // for the next wake word (false => suppress the event so the eyes don't get stuck red).
    // Set/cleared inside _speakerLock to keep its publication ordered with _currentSpeaker.
    private volatile bool _runActive;
    private volatile bool _modelIsSpeaking;
    private volatile bool _waitingForResponse;        
    private volatile bool _bargeInTriggered;
    private volatile bool _responseActive;
    
    private volatile Action<StateUpdate> _stateUpdateAction;
    private long _responseRequestedAtUtcTicks;

    // Response ids (from response.created), so the output of a response cancelled because the user
    // kept talking can be dropped (see CancelPendingResponseAsync). Shared between the capture loop
    // and the receive handler, guarded by _responseIdLock.
    private readonly object _responseIdLock = new();
    private string _currentResponseId;
    private string _cancelledResponseId;
    private long _cancelNextCreatedResponseAtTicks;

    // Liveness check of a kept-alive session (see IsSessionAliveAsync). Traffic from the server
    // within SessionProbeIdleThreshold proves the connection is up, so only longer idle gaps probe.
    private static readonly TimeSpan SessionProbeIdleThreshold = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SessionProbeTimeout = TimeSpan.FromSeconds(2);
    private long _lastServerUpdateUtcTicks;
    private volatile TaskCompletionSource _sessionUpdatedAck;

    // Long-lived audio devices (created once, reused across RunAsync calls)
    private PvRecorder _recorder;
    private Speaker _speaker;
    private SileroVadDetector _vadDetector;

    // Barge-in tracking for truncation
    private readonly object _outputAudioLock = new();
    private string _currentStreamingItemId;
    private int _audioBytesSentToSpeaker;

    public RealtimeAgent(ILogger<RealtimeAgent> logger, IReadOnlyList<AIFunction> tools, IEventBus bus, IOptions<RealtimeAgentOptions> options, AudioOutputEngine audioOutputEngine, ImageViewQueue imageViews = null)
    {
        _logger = logger;
        _tools = tools;
        _bus = bus;
        _options = options.Value;
        _audioOutputEngine = audioOutputEngine;
        _imageViews = imageViews;
    }


    /// <summary>
    /// Runs the conversation loop until cancellation is requested or VAD inactivity timeout occurs.
    /// Both cancellation and timeout preserve the session - call DisposeAsync to close the session.
    /// </summary>
    /// <returns>Why the loop returned.</returns>
    public async Task<RealtimeAgentRunResult> RunAsync(
        Action<StateUpdate> stateUpdateAction = null, 
        Action<byte> meterAction = null,
        PendingImageQueue pendingImages = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Get the Realtime client
        _realtimeClient ??= GetRealtimeConversationClient();

        // Lazily create audio devices (reused across RunAsync calls)
        _recorder ??= PvRecorder.Create(frameLength: FrameLength, deviceIndex: -1);
        if (_speaker is null)
            _speaker = new Speaker(_audioOutputEngine, bitsPerSample: 16, meterAction: meterAction);
        else
            _speaker.MeterAction = meterAction;
        _vadDetector ??= new SileroVadDetector(VadSampleRate);

        // A session kept alive since the last conversation may have been dropped by the server or
        // the network without us noticing. Check it now, before the run is marked active (a failure
        // here is not a user-visible error) and before the listening state is signalled.
        if (_session is not null && !await IsSessionAliveAsync(cancellationToken))
        {
            _logger.LogWarning("[Session connection lost - reconnecting...]");
            _bus.Publish<LedBlinkEvent>(this);
            await ResetSessionAsync();

            // Reported before the new session starts, so anything tied to the old one (e.g.
            // its uploaded images) is dropped before images are delivered to the new one
            stateUpdateAction?.Invoke(StateUpdate.SessionReplaced);
        }

        // Start a new conversation session
        if (_session is null)
        {
            _logger.LogDebug("Connecting to OpenAI Realtime API...");

            // Session CTS is independent - not linked to the RunAsync cancellation token
            _sessionCts = new CancellationTokenSource();
            _session = await _realtimeClient.StartConversationSessionAsync(
                _options.Model,
                cancellationToken: cancellationToken);

            // Configure session with LOCAL VAD (server VAD disabled)
            await ConfigureSessionAsync(_session, cancellationToken);
            Interlocked.Exchange(ref _lastServerUpdateUtcTicks, DateTime.UtcNow.Ticks);

            _logger.LogDebug("Session configured.");
        }

        // Set current speaker for receive task to use, and mark the run as active so
        // FaultSession knows a user-facing call is in progress.
        lock (_speakerLock)
        {
            _currentSpeaker = _speaker;
            _runActive = true;
        }

        _logger.LogDebug($"Using microphone: {_recorder.SelectedDevice}");

        // Deliver any images uploaded while there was no live session
        await FlushPendingImagesAsync(pendingImages, _session, cancellationToken);

        // Start the receive task if not already running
        if (_receiveTask is null || _receiveTask.IsCompleted)
            _receiveTask = RunReceiveTaskAsync(_session, _sessionCts!.Token);

        // An upload may have been queued between the flush above and the session becoming live
        await FlushPendingImagesAsync(pendingImages, _session, cancellationToken);

        _stateUpdateAction = stateUpdateAction;
        _waitingForResponse = false;
        stateUpdateAction?.Invoke(StateUpdate.Ready);

        // Start the conversation loop (audio capture). Link with the session CTS so that a
        // receive-side error (which calls FaultSession -> cancels _sessionCts) immediately tears
        // down audio capture instead of leaving it stuck waiting for a response that will never
        // come.
        RealtimeAgentRunResult result;
        try
        {
            using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _sessionCts!.Token);
            result = await AudioCaptureLoopAsync(_session, _recorder, _speaker, _vadDetector, loopCts.Token);
        }
        finally
        {
            lock (_speakerLock)
            {
                _currentSpeaker = null;
                _runActive = false;
            }

            // Observe and log any receive-task fault. This serves two purposes:
            //   1. Prevents an unobserved task exception leak when the audio loop itself threw
            //      (in which case we never reach the `await _receiveTask` below).
            //   2. Surfaces the receive-side root cause - the receive task is usually the FIRST
            //      to see a server-side WebSocket close, while the audio loop only sees the
            //      second-order symptom (e.g. WebSocketException with State='Aborted'). Without
            //      this log we'd lose visibility into the original I/O failure.
            if (_receiveTask is { IsCompleted: true, IsFaulted: true })
            {
                var receiveError = _receiveTask.Exception?.GetBaseException();
                if (receiveError is not null)
                    _logger.LogWarning($"[Receive task faulted: {receiveError.GetType().Name}: {receiveError.Message}]");
                else
                    _ = _receiveTask.Exception; // belt-and-braces: still mark observed
            }
        }

        // If the receive task faulted (Realtime API error or unexpected stream end), rethrow its
        // exception so SystemService.ExecuteAsync's catch block disposes and recreates the agent
        // (and keeps the red-eye indication for the recovery delay). await unwraps the
        // AggregateException to the original exception.
        if (_receiveTask is { IsCompleted: true, IsFaulted: true })
            await _receiveTask;

        return result;
    }

    /// <summary>
    /// Adds a user-supplied image to the conversation context. The image does not trigger a
    /// response; the user is expected to ask about it in a following voice turn.
    /// </summary>
    /// <returns>True if the image was added to the live session; false if there is no live
    /// session (or the send failed), in which case the caller should queue the image.</returns>
    public async Task<bool> TryAddImageAsync(StoredImage image, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var session = _session;
        var sessionAlive = session is not null && _receiveTask is { IsCompleted: false };
        if (!sessionAlive)
            return false;

        try
        {
            await SendImageAsync(session!, image, $"[Uploaded image {image.Label}]", cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning($"[Sending image failed: {ex.Message}]");
            return false;
        }
    }

    private async Task FlushPendingImagesAsync(PendingImageQueue pendingImages, RealtimeSessionClient session, CancellationToken cancellationToken)
    {
        if (pendingImages is null)
            return;

        while (pendingImages.TryPeek(out var image))
        {
            await SendImageAsync(session, image, $"[Uploaded image {image.Label}]", cancellationToken);
            pendingImages.RemoveFirst();
        }
    }

    /// <param name="caption">Text sent with the image; it names the image's label, which the model uses
    /// to refer to it in tool calls (e.g. PowerAI imageIds, DocumentsPlugin).</param>
    private async Task SendImageAsync(RealtimeSessionClient session, StoredImage image, string caption, CancellationToken cancellationToken)
    {
        var (label, data, mimeType) = image;

        // System.Uri rejects strings over ~65K chars on .NET 8, far below a base64 photo, and the SDK
        // part only takes a Uri. Build it with a short placeholder and overwrite image_url as a raw
        // string through the part's JsonPatch.
        var dataUrl = $"data:{mimeType};base64,{Convert.ToBase64String(data)}";
        var imagePart = new RealtimeInputImageMessageContentPart(new Uri("data:image/jpeg;base64,"));
#pragma warning disable SCME0001 // JsonPatch is an evaluation-only SDK API
        imagePart.Patch.Set("$.image_url"u8, dataUrl);
#pragma warning restore SCME0001
        var labelPart = new RealtimeInputTextMessageContentPart(caption);
        var item = RealtimeItem.CreateUserMessageItem(new RealtimeMessageContentPart[] { labelPart, imagePart });
        await session.AddItemAsync(item, cancellationToken);
        _logger.LogDebug($"[Image {label} added to conversation: {mimeType}, {data.Length} bytes]");
    }

    /// <summary>
    /// Checks that a kept-alive session still has a working connection. The receive task only
    /// learns of a dropped connection when it next does I/O, and a half-open connection (network
    /// stall, NAT mapping gone) may not be noticed until we send speech into it. So after an idle
    /// gap we re-send the (idempotent) session configuration and wait for the server's
    /// <c>session.updated</c> reply.
    /// </summary>
    /// <returns>False if the connection is dead or does not answer in time.</returns>
    private async Task<bool> IsSessionAliveAsync(CancellationToken cancellationToken)
    {
        // Never ran (no receive task to hear a reply): nothing to check against
        if (_receiveTask is null)
            return true;

        if (_receiveTask.IsCompleted)
            return false;

        var sinceLastUpdate = TimeSpan.FromTicks(DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastServerUpdateUtcTicks));
        if (sinceLastUpdate < SessionProbeIdleThreshold)
            return true;

        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _sessionUpdatedAck = ack;
        try
        {
            _logger.LogDebug($"[Checking session connection (idle {sinceLastUpdate.TotalSeconds.ToString("F0")}s)...]");
            await ConfigureSessionAsync(_session, cancellationToken);

            // A receive task that ends (WebSocket closed) answers the question sooner than the timeout
            var finished = await Task.WhenAny(ack.Task, _receiveTask).WaitAsync(SessionProbeTimeout, cancellationToken);
            return finished == ack.Task;
        }
        catch (TimeoutException)
        {
            _logger.LogWarning($"[Session did not answer within {SessionProbeTimeout.TotalSeconds.ToString("F0")}s.]");
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning($"[Session check failed: {ex.Message}]");
            return false;
        }
        finally
        {
            _sessionUpdatedAck = null;
        }
    }

    /// <summary>
    /// Resets the session state asynchronously, cleaning up the old session.
    /// </summary>
    private async Task ResetSessionAsync()
    {
        if (_sessionCts is not null)
            await _sessionCts.CancelAsync();

        if (_receiveTask is not null)
        {
            try
            {
                await _receiveTask;
            }
            catch
            {
                // Ignore errors during cleanup
            }
        }

        try
        {
            _session?.Dispose();
        }
        catch
        {
            // Ignore errors during cleanup
        }

        _sessionCts?.Dispose();
        _session = null;
        _sessionCts = null;
        _receiveTask = null;
        _functionArgumentBuildersById.Clear();

        // Responses of the old session will never finish; stale flags would make the next turn
        // cancel a response that does not exist.
        _responseActive = false;
        _waitingForResponse = false;
        lock (_responseIdLock)
        {
            _currentResponseId = null;
            _cancelledResponseId = null;
            _cancelNextCreatedResponseAtTicks = 0;
        }
    }

    /// <summary>
    /// Disposes the conversation synchronously.
    /// Prefer DisposeAsync for graceful shutdown.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) 
            return;
        _disposed = true;

        // Cancel the session
        _sessionCts?.Cancel();

        // Don't wait for receive task in sync dispose - just cancel and move on

        _session?.Dispose();

        _sessionCts?.Dispose();

        // Dispose long-lived audio devices
        _vadDetector?.Dispose();
        _speaker?.Dispose();
        _recorder?.Dispose();

        _session = null;
        _sessionCts = null;
        _receiveTask = null;
        _vadDetector = null;
        _speaker = null;
        _recorder = null;
    }

    /// <summary>
    /// Receive task that runs for the lifetime of the session.
    /// Uses the session-level cancellation token, not the per-RunAsync token.
    /// </summary>
    private async Task RunReceiveTaskAsync(RealtimeSessionClient session, CancellationToken sessionToken)
    {
        var outputAudioBuffer = new List<byte>();
        const int SpeakerChunkSize = 16384;

        // The socket is read by a separate task and handed over through a channel, so it keeps being
        // read (server pings answered, session.updated seen) while a handler below waits for playback
        // to drain or for a tool to finish. Handlers still run one at a time, in arrival order.
        using var readerCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        var updates = Channel.CreateUnbounded<RealtimeServerUpdate>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        _ = ReadUpdatesAsync(session, updates.Writer, readerCts.Token);

        try
        {
            await foreach (RealtimeServerUpdate update in updates.Reader.ReadAllAsync(sessionToken))
            {
                if (sessionToken.IsCancellationRequested)
                    break;

                // Output of a response cancelled because the user kept talking (CancelPendingResponseAsync)
                // is dropped, function calls included; its response.done is still handled below.
                var updateResponseId = GetResponseId(update);
                if (IsCancelledResponse(updateResponseId))
                {
                    if (update is RealtimeServerUpdateResponseOutputItemAdded)
                        _logger.LogDebug($"[Dropping output of cancelled response {updateResponseId}]");
                    continue;
                }

                // Each update is exactly one runtime type, so the branches below are mutually
                // exclusive - chained as else-if so we stop at the first match per iteration.

                // Session started
                if (update is RealtimeServerUpdateSessionCreated sessionCreatedUpdate)
                {
                    _logger.LogDebug($"[Session started: {sessionCreatedUpdate.EventId}]");
                }
                // The server accepted a response.create
                else if (update is RealtimeServerUpdateResponseCreated responseCreated)
                {
                    var responseId = responseCreated.Response?.Id;
                    bool cancelled;
                    lock (_responseIdLock)
                    {
                        _currentResponseId = responseId;
                        cancelled = _cancelNextCreatedResponseAtTicks != 0
                            && DateTime.UtcNow.Ticks - _cancelNextCreatedResponseAtTicks < PendingCancelMaxAge.Ticks;
                        if (cancelled)
                            _cancelledResponseId = responseId;
                        _cancelNextCreatedResponseAtTicks = 0;
                    }

                    _logger.LogDebug($"[ResponseCreated: Id={responseId ?? "null"}{(cancelled ? ", already cancelled - output will be dropped" : "")}]");
                }
                // Model started generating a response output item
                else if (update is RealtimeServerUpdateResponseOutputItemAdded outputItemAdded)
                {
                    _waitingForResponse = false;
                    _responseActive = true;
                    _modelIsSpeaking = true;
                    _stateUpdateAction?.Invoke(StateUpdate.SpeakingStarted);
                    _bargeInTriggered = false;

                    var itemId = GetItemId(outputItemAdded.Item);
                    string functionName = (outputItemAdded.Item as RealtimeFunctionCallItem)?.FunctionName;

                    lock (_outputAudioLock)
                    {
                        outputAudioBuffer.Clear();
                        _currentStreamingItemId = itemId;
                        _audioBytesSentToSpeaker = 0;
                    }

                    _logger.LogDebug($"[OutputItemAdded: FunctionName={functionName ?? "null"}, ItemId={itemId ?? "null"}]");

                    if (!string.IsNullOrEmpty(functionName))
                        _logger.LogDebug($"[Calling: {functionName}] ");
                }
                // Audio transcript delta
                else if (update is RealtimeServerUpdateResponseOutputAudioTranscriptDelta transcriptDelta)
                {
                    if (!string.IsNullOrEmpty(transcriptDelta.Delta))
                        _logger.LogDebug(transcriptDelta.Delta);
                }
                // Text delta
                else if (update is RealtimeServerUpdateResponseOutputTextDelta textDelta)
                {
                    if (!string.IsNullOrEmpty(textDelta.Delta))
                        _logger.LogDebug($"[TextDelta: {textDelta.Delta}]");
                }
                // Audio bytes delta (use lock to synchronize with barge-in)
                else if (update is RealtimeServerUpdateResponseOutputAudioDelta audioDelta)
                {
                    if (audioDelta.Delta is not null)
                    {
                        lock (_outputAudioLock)
                        {
                            if (!_bargeInTriggered)
                            {
                                var audioBytes = audioDelta.Delta.ToArray();
                                outputAudioBuffer.AddRange(audioBytes);

                                while (outputAudioBuffer.Count >= SpeakerChunkSize)
                                {
                                    byte[] chunk = new byte[SpeakerChunkSize];
                                    outputAudioBuffer.CopyTo(0, chunk, 0, SpeakerChunkSize);
                                    outputAudioBuffer.RemoveRange(0, SpeakerChunkSize);
                                    WriteSpeakerSafe(chunk);
                                    _audioBytesSentToSpeaker += SpeakerChunkSize;
                                }
                            }
                        }
                    }
                }
                // Function call arguments delta
                else if (update is RealtimeServerUpdateResponseFunctionCallArgumentsDelta funcArgsDelta)
                {
                    var argsText = funcArgsDelta.Delta?.ToString();
                    if (!string.IsNullOrWhiteSpace(argsText))
                    {
                        if (!_functionArgumentBuildersById.TryGetValue(funcArgsDelta.ItemId, out var builder))
                        {
                            _functionArgumentBuildersById[funcArgsDelta.ItemId] = builder = new StringBuilder();
                        }
                        builder.Append(argsText);

                        _logger.LogDebug($"[FunctionArgsDelta: ItemId={funcArgsDelta.ItemId}, CallId={funcArgsDelta.CallId ?? "null"}, Args={argsText}]");
                    }
                }
                // Output item finished
                else if (update is RealtimeServerUpdateResponseOutputItemDone outputItemDone)
                {
                    var funcCallItem = outputItemDone.Item as RealtimeFunctionCallItem;
                    var itemId = funcCallItem?.Id ?? (outputItemDone.Item as RealtimeMessageItem)?.Id;
                    var functionCallId = funcCallItem?.CallId;
                    var functionName = funcCallItem?.FunctionName;

                    _logger.LogDebug($"[OutputItemDone: FunctionCallId={functionCallId ?? "null"}, FunctionName={functionName ?? "null"}, ItemId={itemId ?? "null"}]");

                    if (functionCallId is not null)
                    {
                        if (_tools == null || _tools.Count == 0)
                        {
                            throw new InvalidOperationException(
                                $"Function '{functionName}' was called but no tools are registered.");
                        }

                        _logger.LogDebug($"[Executing function: {functionName}]");

                        RealtimeFunctionCallOutputItem functionOutputItem;
                        try
                        {
                            functionOutputItem = await ToolInvoker.InvokeFunctionAsync(
                                functionName,
                                functionCallId,
                                funcCallItem.Id,
                                _functionArgumentBuildersById,
                                _tools,
                                _logger,
                                _bus,
                                sessionToken);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, $"[Function '{functionName}' failed: {ex.Message}]");

                            functionOutputItem = RealtimeItem.CreateFunctionCallOutputItem(
                                callId: functionCallId,
                                functionOutput: $"Error: {ex.Message}");
                        }

                        try
                        {
                            await session.AddItemAsync(functionOutputItem, sessionToken);

                            // Images the tool asked to show go right after its output, so the
                            // follow-up response (started at ResponseDone) sees them.
                            foreach (var image in _imageViews?.TakeAll() ?? [])
                                await SendImageAsync(session, image, $"[Image {image.Label}, shown again because you asked to view it]", sessionToken);
                        }
                        finally
                        {
                            // Never carry a view over to a later tool call
                            _imageViews?.TakeAll();
                        }
                    }
                }
                // Input audio transcription completed (only if whisper transcription is enabled)
                else if (update is RealtimeServerUpdateConversationItemInputAudioTranscriptionCompleted transcriptionUpdate)
                {
                    _logger.LogDebug($"[You said: {transcriptionUpdate.Transcript}]");
                }
                // Response finished
                else if (update is RealtimeServerUpdateResponseDone responseDone)
                {
                    var response = responseDone.Response;
                    var responseId = response?.Id;
                    var outputItems = response?.OutputItems ?? [];

                    // Logged on arrival: playback of the response's audio may go on for many seconds
                    var details = response?.StatusDetails;
                    var detailsText = details?.Reason is { } reason ? $", Reason={reason}" : "";
                    if (details?.Error is { } detailsError)
                        detailsText += $", Error={detailsError.Code}: {detailsError.Message}";
                    _logger.LogDebug($"[ResponseDone: Id={responseId ?? "null"}, Status={response?.Status?.ToString() ?? "null"}{detailsText}, {outputItems.Count} items created]");

                    foreach (var item in outputItems)
                    {
                        if (item is RealtimeFunctionCallItem fc)
                            _logger.LogDebug($"  - FunctionCall: {fc.FunctionName}, CallId={fc.CallId}");
                        else if (item is RealtimeMessageItem msg)
                            _logger.LogDebug($"  - Message: Id={msg.Id}");
                        else
                            _logger.LogDebug($"  - Item: {item.GetType().Name}");
                    }

                    bool cancelledByUs;
                    lock (_responseIdLock)
                    {
                        if (_currentResponseId == responseId)
                            _currentResponseId = null;
                        cancelledByUs = responseId is not null && responseId == _cancelledResponseId;
                        if (cancelledByUs)
                            _cancelledResponseId = null;
                    }

                    // Its output was dropped, and the response flags already belong to the next turn
                    if (cancelledByUs)
                    {
                        _logger.LogDebug($"[Cancelled response {responseId} finished - output dropped]");
                        continue;
                    }

                    _waitingForResponse = false;
                    _responseActive = false;

                    // Write any remaining buffered audio
                    lock (_outputAudioLock)
                    {
                        if (outputAudioBuffer.Count > 0 && !_bargeInTriggered)
                        {
                            byte[] remainingChunk = new byte[outputAudioBuffer.Count];
                            outputAudioBuffer.CopyTo(remainingChunk, 0);
                            WriteSpeakerSafe(remainingChunk);
                            _audioBytesSentToSpeaker += remainingChunk.Length;
                            outputAudioBuffer.Clear();
                        }
                    }

                    // Wait for playback to finish (allows barge-in during playback since _modelIsSpeaking stays true)
                    await FlushSpeakerSafeAsync(sessionToken);
                    _modelIsSpeaking = false;
                    _stateUpdateAction?.Invoke(StateUpdate.SpeakingStopped);
                    _logger.LogDebug($"[Playback finished: response {responseId ?? "null"}]");

                    if (outputItems.OfType<RealtimeFunctionCallItem>().Any())
                    {
                        await StartResponseTrackedAsync(session, "function call follow-up", sessionToken);
                    }
                    else
                    {
                        _logger.LogDebug("[Ready for your next question...]");
                    }
                }
                // Explicit Realtime API error event from the server. Per the SDK's own guidance
                // ("Most errors are recoverable and the session will stay open") we don't treat
                // every error as fatal: known-benign codes are logged and ignored, everything
                // else is surfaced as a real, user-visible failure (red eyes via FaultSession)
                // and rethrown so RunAsync can dispose + recreate the agent.
                else if (update is RealtimeServerUpdateError errorUpdate)
                {
                    var err = errorUpdate.Error;
                    var code = err?.Code;
                    var kind = err?.Kind;
                    var msg = err?.Message ?? "Unknown Realtime API error";
                    // EventId is the id of the client event the server rejected (when it has one)
                    var param = err?.ParameterName;
                    var clientEventId = err?.EventId;

                    bool isTruncatePastItemEnd = code == ErrCodeInvalidValue
                        && msg.Contains(ErrMessageAudioContentAlreadyShorter, StringComparison.OrdinalIgnoreCase);

                    if (code == ErrCodeConversationAlreadyHasActiveResponse)
                    {
                        // Only our response.create was rejected; the active response still arrives
                        _waitingForResponse = false;
                        _logger.LogWarning(
                            "[Realtime API benign error - ignored: code={Code} kind={Kind} param={Param} clientEventId={ClientEventId} message={Message}]",
                            code, kind, param, clientEventId, msg);
                    }
                    else if (code == ErrCodeResponseCancelNotActive || isTruncatePastItemEnd)
                    {
                        _logger.LogWarning(
                            "[Realtime API benign error - ignored: code={Code} kind={Kind} param={Param} clientEventId={ClientEventId} message={Message}]",
                            code, kind, param, clientEventId, msg);
                    }
                    else
                    {
                        _logger.LogError(
                            "[Realtime API error: code={Code} kind={Kind} param={Param} clientEventId={ClientEventId} message={Message}]",
                            code, kind, param, clientEventId, msg);
                        FaultSession();
                        throw new InvalidOperationException(
                            $"Realtime session error (code={code ?? "<none>"}): {msg}");
                    }
                }
            }

            // The receive stream ended cleanly without us cancelling and without an explicit
            // error update. Common causes: server-side max session duration reached, idle
            // timeout, or backend rotation. Treat as a session end so the existing reconnect
            // path engages on the next RunAsync. FaultSession decides whether the user actually
            // sees red eyes - only when a RunAsync is currently active (mid-conversation).
            if (!sessionToken.IsCancellationRequested)
            {
                _logger.LogWarning("[Receive stream ended without explicit error update - treating as session end.]");
                FaultSession();
                throw new InvalidOperationException("Realtime session ended unexpectedly.");
            }
        }
        catch (OperationCanceledException)
        {
            // Normal cancellation (Dispose / FaultSession after we already published the event).
        }
        catch (System.Net.WebSockets.WebSocketException ex)
        {
            _logger.LogWarning($"[Receive task: WebSocket closed by remote: {ex.Message}]");
            FaultSession(); // cancels _sessionCts → audio loop gets OperationCanceledException via loopCts
            throw;
        }
        finally
        {
            // Stop the reader however the handler loop ended (it would otherwise keep reading unobserved)
            readerCts.Cancel();
        }
    }

    /// <summary>
    /// Reads the session's updates into <paramref name="writer"/> as fast as they arrive. Any read
    /// failure completes the channel with that exception, which the handler loop then rethrows.
    /// </summary>
    private async Task ReadUpdatesAsync(RealtimeSessionClient session, ChannelWriter<RealtimeServerUpdate> writer, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (RealtimeServerUpdate update in session.ReceiveUpdatesAsync(cancellationToken))
            {
                Interlocked.Exchange(ref _lastServerUpdateUtcTicks, DateTime.UtcNow.Ticks);

                // Reply to a session.update (acknowledges the liveness probe in IsSessionAliveAsync)
                if (update is RealtimeServerUpdateSessionUpdated)
                    _sessionUpdatedAck?.TrySetResult();

                writer.TryWrite(update);
            }

            writer.TryComplete();
        }
        catch (Exception ex)
        {
            writer.TryComplete(ex);
        }
    }

    /// <summary>
    /// Side-effect helper invoked when the realtime session is determined to be dead from the
    /// receive task's side.
    ///
    /// Behaviour depends on <see cref="_runActive"/>:
    /// <list type="bullet">
    /// <item><description>
    /// <b>Active conversation</b> (<c>_runActive == true</c>): publish
    /// <see cref="SystemErrorEvent"/> for immediate user feedback (red eyes), and cancel the
    /// session CTS so the linked audio capture loop unblocks and unwinds. RunAsync then observes
    /// the receive task fault and rethrows, which triggers SystemService to dispose + recreate
    /// the agent.
    /// </description></item>
    /// <item><description>
    /// <b>Idle</b> (<c>_runActive == false</c>, e.g. the session was being kept alive in the
    /// background while waiting for the next wake word): do NOT publish SystemErrorEvent - this
    /// is not a user-visible failure. If we did publish it, the eyes would stay red until the
    /// next wake word activation since SystemService only republishes <c>SystemOkEvent</c> at
    /// the top of each main-loop iteration. Still cancel the session CTS so any in-flight
    /// reads/writes give up promptly. The receive task will fault, the next RunAsync invocation
    /// observes <c>_receiveTask.IsCompleted</c> and silently reconnects via
    /// <c>ResetSessionAsync</c>.
    /// </description></item>
    /// </list>
    ///
    /// The actual error message is propagated through the receive task's Task.Exception, not
    /// through shared state.
    /// </summary>
    private void FaultSession()
    {
        if (_runActive)
        {
            try
            {
                _bus.Publish<SystemErrorEvent>(this);
            }
            catch (Exception ex)
            {
                _logger.LogDebug($"[FaultSession publish failed: {ex.Message}]");
            }
        }
        else
        {
            // Background session end while idle - suppress the user-visible event but keep a
            // breadcrumb so the log narrates what happened.
            _logger.LogDebug("[FaultSession: no active RunAsync - suppressing SystemErrorEvent (background session end). Will reconnect on next wake word.]");
        }

        try
        {
            _sessionCts?.Cancel();
        }
        catch (Exception ex)
        {
            _logger.LogDebug($"[FaultSession cancel failed: {ex.Message}]");
        }
    }

    /// <summary>
    /// Requests a model response and records that one is pending.
    /// </summary>
    private async Task StartResponseTrackedAsync(RealtimeSessionClient session, string reason, CancellationToken cancellationToken)
    {
        _logger.LogDebug($"[Requesting response ({reason}): responseActive={_responseActive}, waitingForResponse={_waitingForResponse}, modelIsSpeaking={_modelIsSpeaking}]");
        _waitingForResponse = true;
        _responseActive = true;
        Interlocked.Exchange(ref _responseRequestedAtUtcTicks, DateTime.UtcNow.Ticks);
        await session.StartResponseAsync(cancellationToken);
    }

    /// <summary>
    /// Cancels a requested response the user has not started hearing yet, and drops its output.
    /// Used when the user speaks again before the answer begins: the last segment was most likely a
    /// pause mid-sentence, and the next commit answers both parts together. The server also rejects
    /// a second response.create while one is active (conversation_already_has_active_response).
    /// Does nothing when no response is pending.
    /// </summary>
    /// <returns>True if a pending response was cancelled.</returns>
    private async Task<bool> CancelPendingResponseAsync(RealtimeSessionClient session, string reason, CancellationToken cancellationToken)
    {
        if (!_responseActive && !_waitingForResponse)
            return false;

        string responseId;
        lock (_responseIdLock)
        {
            responseId = _currentResponseId;
            if (responseId is not null)
                _cancelledResponseId = responseId;
            else
                _cancelNextCreatedResponseAtTicks = DateTime.UtcNow.Ticks; // response.created not handled yet
        }

        _logger.LogWarning($"[{reason} - cancelling pending response {responseId ?? "(not created yet)"}]");
        _waitingForResponse = false;
        _responseActive = false;

        try
        {
            await session.CancelResponseAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug($"[Cancel response failed: {ex.Message}]");
        }

        return true;
    }

    private bool IsCancelledResponse(string responseId)
    {
        if (responseId is null)
            return false;

        lock (_responseIdLock)
        {
            return responseId == _cancelledResponseId;
        }
    }

    private static string GetResponseId(RealtimeServerUpdate update) => update switch
    {
        RealtimeServerUpdateResponseOutputItemAdded u => u.ResponseId,
        RealtimeServerUpdateResponseOutputItemDone u => u.ResponseId,
        RealtimeServerUpdateResponseOutputAudioDelta u => u.ResponseId,
        RealtimeServerUpdateResponseOutputAudioTranscriptDelta u => u.ResponseId,
        RealtimeServerUpdateResponseOutputTextDelta u => u.ResponseId,
        RealtimeServerUpdateResponseFunctionCallArgumentsDelta u => u.ResponseId,
        _ => null
    };

    /// <summary>
    /// Safely write to speaker (may be null during audio device transitions).
    /// </summary>
    private void WriteSpeakerSafe(byte[] data)
    {
        lock (_speakerLock)
        {
            _currentSpeaker?.Write(data);
        }
    }

    /// <summary>
    /// Safely clear speaker buffer.
    /// </summary>
    private void ClearSpeakerSafe()
    {
        lock (_speakerLock)
        {
            _currentSpeaker?.Clear();
        }
    }

    /// <summary>
    /// Safely wait for speaker playback to finish.
    /// </summary>
    private async Task FlushSpeakerSafeAsync(CancellationToken cancellationToken)
    {
        Speaker speaker;
        lock (_speakerLock)
        {
            speaker = _currentSpeaker;
        }

        if (speaker != null)
            await speaker.FlushAsync(cancellationToken);
    }

    /// <summary>
    /// Audio capture loop - runs until cancellation or inactivity timeout.
    /// Neither cancellation nor timeout closes the session.
    /// </summary>
    private async Task<RealtimeAgentRunResult> AudioCaptureLoopAsync(
        RealtimeSessionClient session,
        PvRecorder recorder,
        Speaker speaker,
        SileroVadDetector vadDetector,
        CancellationToken cancellationToken)
    {
        var audioBuffer = new List<short>();
        var preBuffer = new Queue<short[]>();
        bool isRecording = false;
        int speechFrameCount = 0;
        int silenceFrameCount = 0;
        int recordedSpeechFrames = 0; // speech frames in the current recording
        bool cancelledAtRecordingStart = false; // the current recording cancelled a pending response
        bool wasModelSpeaking = false;
        var lastActivityUtc = DateTime.UtcNow;

        // Rolling history of the last VAD speech probabilities, purely for diagnostic logging
        // when barge-in fires. Lets us tell apart a marginal trigger (e.g. 0.04, 0.06, 0.51,
        // 0.52) from a strong one (e.g. 0.92, 0.95, 0.96) without enabling per-frame trace.
        const int VadProbHistorySize = 10;
        var recentSpeechProbs = new Queue<float>(VadProbHistorySize);

        recorder.Start();
        speaker.Start();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var frame = recorder.Read();

                // Downsample from recorder rate to VAD rate if needed
                var vadFrame = AudioResampler.DownsampleForVad(frame, recorder.SampleRate, VadSampleRate, FrameLength);

                // Convert to float for VAD
                var floatFrame = new float[vadFrame.Length];
                for (int i = 0; i < vadFrame.Length; i++)
                {
                    floatFrame[i] = vadFrame[i] / 32768.0f;
                }

                // Run VAD
                float speechProb = vadDetector.Process(floatFrame);
                bool isSpeech = speechProb >= VadThreshold;
                if (isSpeech)
                    lastActivityUtc = DateTime.UtcNow;

                // Record into rolling history (for diagnostic logging at barge-in trigger).
                if (recentSpeechProbs.Count == VadProbHistorySize)
                    recentSpeechProbs.Dequeue();
                recentSpeechProbs.Enqueue(speechProb);

                // Reset inactivity timer when model finishes speaking
                if (wasModelSpeaking && !_modelIsSpeaking)
                    lastActivityUtc = DateTime.UtcNow;
                wasModelSpeaking = _modelIsSpeaking;

                // If model is speaking and we detect speech, trigger barge-in
                if (_modelIsSpeaking && isSpeech)
                {
                    speechFrameCount++;
                    if (speechFrameCount >= MinSpeechFramesForBargeIn && speechProb >= BargeInVadThreshold)
                    {
                        // Playback position of the current item, taken before clearing: the audio
                        // written to the speaker minus what is still queued (the model streams faster
                        // than real time, so most of an answer is usually still queued).
                        // 24 kHz mono 16-bit = 48 bytes/ms written; the queue holds 24 samples/ms.
                        string truncateItemId;
                        int sentMs;
                        int queuedPlaybackMs;

                        lock (_outputAudioLock)
                        {
                            _bargeInTriggered = true;
                            truncateItemId = _currentStreamingItemId;
                            sentMs = _audioBytesSentToSpeaker / 48;
                            queuedPlaybackMs = speaker.GetQueuedSampleCount() / 24;
                        }

                        int audioEndMs = Math.Max(0, sentMs - queuedPlaybackMs);

                        // The server measures an item's audio before the SpeechSpeed change (seen as
                        // "audio content of 19750ms is already shorter than 20757ms" at speed 0.9),
                        // while audioEndMs is in played, slowed-down time
                        var speechSpeed = _options.SpeechSpeed > 0 ? _options.SpeechSpeed : 1f;
                        int truncateAtMs = (int)(audioEndMs * speechSpeed);

                        var speechProbStr = speechProb.ToString("0.00");
                        var probHistory = string.Join(", ", recentSpeechProbs.Select(p => p.ToString("0.00")));
                        // queuedPlaybackMs ~0 means the speaker had already gone quiet (echo is unlikely)
                        _logger.LogWarning($"[Barge-in detected - interrupting model at {audioEndMs}ms of {sentMs}ms received, ItemId={truncateItemId}, queuedPlaybackMs={queuedPlaybackMs}, speechProb={speechProbStr}, recentProbs=[{probHistory}]]");

                        ClearSpeakerSafe(); // Clear buffered audio immediately

                        // Cancel only while the server is still generating; once response.done has
                        // arrived the rest of the answer may still be playing, so truncate either way
                        // to keep the model from assuming the user heard all of it.
                        bool cancelSent = _responseActive;
                        if (cancelSent)
                        {
                            try
                            {
                                await session.CancelResponseAsync(cancellationToken);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogDebug($"[Cancel response failed: {ex.Message}]");
                            }
                        }

                        // No audio written means a function call item: nothing was heard to truncate
                        bool truncateSent = truncateItemId is not null && sentMs > 0;
                        if (truncateSent)
                        {
                            try
                            {
                                await session.TruncateItemAsync(truncateItemId, 0, TimeSpan.FromMilliseconds(truncateAtMs), cancellationToken);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning($"[Truncate failed: {ex.Message}]");
                            }
                        }

                        _logger.LogDebug($"[Barge-in: response cancel {(cancelSent ? "sent" : "skipped (response already done)")}, truncate {(truncateSent ? $"sent at {truncateAtMs}ms" : "skipped (no audio item)")}]");

                        _modelIsSpeaking = false;
                        _stateUpdateAction?.Invoke(StateUpdate.SpeakingStopped);
                        isRecording = true;
                        audioBuffer.Clear();
                        preBuffer.Clear();
                        vadDetector.Reset();
                        // The triggering frame is counted again by the recording branch below
                        recordedSpeechFrames = speechFrameCount - 1;
                        // If this turns out to be a false barge-in (echo), the discarded segment
                        // asks for the cut-off answer again instead of leaving the user with nothing
                        cancelledAtRecordingStart = cancelSent || truncateSent;
                        speechFrameCount = 0;
                        silenceFrameCount = 0;
                    }
                }
                else if (_modelIsSpeaking)
                    speechFrameCount = 0;

                // Maintain pre-buffer when not recording
                if (!isRecording)
                {
                    var upsampledFrame = AudioResampler.UpsampleTo24kHz(frame, recorder.SampleRate);
                    preBuffer.Enqueue(upsampledFrame);
                    while (preBuffer.Count > PreBufferFrames)
                        preBuffer.Dequeue();
                }

                // State machine for recording
                if (!isRecording && !_modelIsSpeaking)
                {
                    if (isSpeech)
                    {
                        speechFrameCount++;
                        if (speechFrameCount >= MinSpeechFrames)
                        {
                            _logger.LogDebug("[Voice detected - recording...]");

                            // Speaking again before the answer to the last segment started: that
                            // segment was most likely a pause mid-sentence, answer both together
                            cancelledAtRecordingStart = await CancelPendingResponseAsync(session, "User still speaking", cancellationToken);

                            isRecording = true;
                            recordedSpeechFrames = speechFrameCount;
                            audioBuffer.Clear();

                            while (preBuffer.Count > 0)
                                audioBuffer.AddRange(preBuffer.Dequeue());

                            silenceFrameCount = 0;
                        }
                    }
                    else
                        speechFrameCount = 0;
                }
                else if (isRecording)
                {
                    var upsampledFrame = AudioResampler.UpsampleTo24kHz(frame, recorder.SampleRate);
                    audioBuffer.AddRange(upsampledFrame);

                    if (isSpeech)
                    {
                        silenceFrameCount = 0;
                        recordedSpeechFrames++;
                    }
                    else
                    {
                        silenceFrameCount++;
                        if (silenceFrameCount >= SilenceFramesToStop)
                        {
                            // 24 kHz mono samples, including the trailing silence
                            var segmentSeconds = audioBuffer.Count / 24000.0;
                            var speechSeconds = recordedSpeechFrames * FrameLength / (double)recorder.SampleRate;

                            if (recordedSpeechFrames < MinSpeechFramesToSend)
                            {
                                // Too little speech to be a turn; the model would answer a near-silent
                                // input with something made up. Nothing was sent, so nothing to undo.
                                _logger.LogDebug($"[Silence detected - discarding {segmentSeconds.ToString("F1")}s segment: only {speechSeconds.ToString("F2")}s of speech]");

                                // Starting this recording cancelled the answer to the previous turn
                                if (cancelledAtRecordingStart)
                                    await StartResponseTrackedAsync(session, "previous turn, after a discarded segment", cancellationToken);
                            }
                            else
                            {
                                _logger.LogDebug($"[Silence detected - sending {segmentSeconds.ToString("F1")}s ({speechSeconds.ToString("F1")}s of speech) to model...]");

                                var audioBytes = AudioResampler.ShortsToBytes(audioBuffer.ToArray());
                                await session.SendInputAudioAsync(new MemoryStream(audioBytes), cancellationToken);
                                await session.CommitPendingAudioAsync(cancellationToken);

                                // Only one response may be active at a time; normally already cancelled
                                // when the speech started (a barge-in recording skips that check)
                                await CancelPendingResponseAsync(session, "New turn while a response is pending", cancellationToken);
                                await StartResponseTrackedAsync(session, "user turn", cancellationToken);
                            }

                            isRecording = false;
                            audioBuffer.Clear();
                            silenceFrameCount = 0;
                            speechFrameCount = 0;
                            vadDetector.Reset();
                        }
                    }
                }

                // Safety: if we've been waiting for a model response for too long, give up
                if (_waitingForResponse && (DateTime.UtcNow.Ticks - Interlocked.Read(ref _responseRequestedAtUtcTicks)) > TimeSpan.TicksPerSecond * 30)
                {
                    _logger.LogWarning("[Response wait timeout - model did not respond within 30s]");
                    _bus.Publish<LedBlinkEvent>(this);
                    _waitingForResponse = false;
                }

                // Check for inactivity timeout (since robot finished talking and user hasn't responded)
                // Don't timeout while waiting for the model to respond to our request
                if (!isRecording && !_modelIsSpeaking && !_waitingForResponse)
                {
                    var inactivityTimeout = TimeSpan.FromSeconds(_options.ConversationInactivityTimeoutSeconds ?? 10);

                    if (DateTime.UtcNow - lastActivityUtc >= inactivityTimeout)
                    {
                        _logger.LogDebug("[Inactivity timeout - pausing audio capture...]");
                        return RealtimeAgentRunResult.InactivityTimeout;
                    }
                }

                // Small delay to prevent CPU spinning
                await Task.Delay(1, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when cancellation is requested - session stays alive
        }
        finally
        {
            recorder.Stop();
            speaker.Stop();
        }

        return RealtimeAgentRunResult.Cancelled;
    }

    private static string GetItemId(RealtimeItem item) => item switch
    {
        RealtimeFunctionCallItem fc => fc.Id,
        RealtimeFunctionCallOutputItem fco => fco.Id,
        RealtimeMessageItem msg => msg.Id,
        _ => null
    };

    private RealtimeClient GetRealtimeConversationClient()
    {
        var apiKey = _options.OpenAiApiKey;
        var endpoint = _options.OpenAiEndpoint;

        if (!string.IsNullOrWhiteSpace(apiKey) && string.IsNullOrWhiteSpace(endpoint))
            return new RealtimeClient(new ApiKeyCredential(apiKey));

        if (!string.IsNullOrWhiteSpace(apiKey) && !string.IsNullOrWhiteSpace(endpoint))
        {
            var client = new AzureOpenAIClient(
                endpoint: new Uri(endpoint),
                credential: new ApiKeyCredential(apiKey));
            return client.GetRealtimeClient();
        }

        throw new InvalidOperationException(
            "OpenAI/Azure OpenAI configuration was not found. " +
            "Please set OpenAiApiKey and optionally OpenAiEndpoint.");
    }

    /// <summary>
    /// Configures a conversation session with standard options (voice, audio format, instructions, tools).
    /// </summary>
    private async Task ConfigureSessionAsync(RealtimeSessionClient session, CancellationToken cancellationToken)
    {
        var sessionOptions = new RealtimeConversationSessionOptions()
        {
            Instructions = _options.Instructions,
            AudioOptions = new RealtimeConversationSessionAudioOptions
            {
                InputAudioOptions = new RealtimeConversationSessionInputAudioOptions
                {
                    AudioFormat = new RealtimePcmAudioFormat(),
                },
                OutputAudioOptions = new RealtimeConversationSessionOutputAudioOptions
                {
                    AudioFormat = new RealtimePcmAudioFormat(),
                    Voice = _options.Voice is not null ? new RealtimeVoice(_options.Voice) : null,
                    Speed = _options.SpeechSpeed
                }
            }
        };

        // Disable server-side VAD so only our local Silero VAD controls turn detection.
        // Setting TurnDetection = null does NOT work - the serializer omits the field entirely,
        // causing the server to use its default (VAD enabled). DisableTurnDetection() uses the
        // SDK's JsonPatch to explicitly send "turn_detection": null in the JSON payload.
        sessionOptions.AudioOptions.InputAudioOptions.DisableTurnDetection();

        if (_tools != null && _tools.Count > 0)
        {
            foreach (var tool in ToolInvoker.ConvertToRealtimeTools(_tools))
            {
                _logger.LogDebug($"[Adding tool: {tool.FunctionName}: {tool.FunctionDescription}]");
                sessionOptions.Tools.Add(tool);
            }

            if (sessionOptions.Tools.Count > 0)
                sessionOptions.ToolChoice = RealtimeDefaultToolChoice.Auto;
        }

        await session.ConfigureConversationSessionAsync(sessionOptions, cancellationToken);
    }
}


