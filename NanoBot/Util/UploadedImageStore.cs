using NanoBot.Services;

namespace NanoBot.Util;

/// <summary>An uploaded image and the short label the model uses to refer to it (e.g. "img-2").</summary>
public sealed record StoredImage(string Label, byte[] Data, string MimeType)
{
    /// <summary>
    /// The image's text transcript, started when the image is stored; completes with null when it
    /// could not be made (or the image was dropped first). Never faults.
    /// </summary>
    public Task<string> Transcript { get; init; } = Task.FromResult<string>(null);
}

/// <summary>
/// Holds the images a user has uploaded during the current realtime session so tools (PowerAI,
/// DocumentsPlugin) can fetch them, or their transcripts, by label. The realtime model is told each
/// image's label when the image is sent.
/// </summary>
public interface IUploadedImageStore
{
    /// <summary>
    /// Stores an image, assigns it a new label and starts its transcription. When full, the oldest
    /// image is dropped.
    /// </summary>
    StoredImage Add(byte[] data, string mimeType);

    bool TryGet(string label, out StoredImage image);

    /// <summary>Labels currently available, oldest first.</summary>
    IReadOnlyList<string> Labels();

    /// <summary>Images currently available, oldest first.</summary>
    IReadOnlyList<StoredImage> Images();

    /// <summary>Drops every image except those in <paramref name="keep"/> (images not yet delivered to a session).</summary>
    void Clear(IEnumerable<StoredImage> keep = null);
}

public sealed class UploadedImageStore : IUploadedImageStore
{
    // Room for a few multi-page documents in one session.
    private const int MaxImages = 10;

    private readonly IImageTranscriber _transcriber;
    private readonly object _lock = new();
    private readonly List<Entry> _entries = new();

    // Never reset, so a label is not reused after a session ends and a stale reference can't alias a newer image.
    private int _nextNumber = 1;

    // Cancelling the token stops a transcription nobody can read any more (image dropped).
    private sealed record Entry(StoredImage Image, CancellationTokenSource Cts);

    public UploadedImageStore(IImageTranscriber transcriber)
    {
        _transcriber = transcriber;
    }

    public StoredImage Add(byte[] data, string mimeType)
    {
        lock (_lock)
        {
            var label = $"img-{_nextNumber++}";
            var cts = new CancellationTokenSource();
            var image = new StoredImage(label, data, mimeType)
            {
                Transcript = Task.Run(() => _transcriber.TranscribeAsync(label, data, mimeType, cts.Token))
            };
            _entries.Add(new Entry(image, cts));
            while (_entries.Count > MaxImages)
            {
                _entries[0].Cts.Cancel();
                _entries.RemoveAt(0);
            }
            return image;
        }
    }

    public bool TryGet(string label, out StoredImage image)
    {
        label = label?.Trim();
        lock (_lock)
        {
            image = _entries.FirstOrDefault(e => string.Equals(e.Image.Label, label, StringComparison.OrdinalIgnoreCase))?.Image;
            return image != null;
        }
    }

    public IReadOnlyList<string> Labels()
    {
        lock (_lock)
            return _entries.Select(e => e.Image.Label).ToList();
    }

    public IReadOnlyList<StoredImage> Images()
    {
        lock (_lock)
            return _entries.Select(e => e.Image).ToList();
    }

    public void Clear(IEnumerable<StoredImage> keep = null)
    {
        var keepSet = keep?.ToHashSet() ?? new HashSet<StoredImage>();
        lock (_lock)
        {
            foreach (var entry in _entries.Where(e => !keepSet.Contains(e.Image)))
                entry.Cts.Cancel();
            _entries.RemoveAll(e => !keepSet.Contains(e.Image));
        }
    }
}
