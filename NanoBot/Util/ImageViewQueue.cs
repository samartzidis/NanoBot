namespace NanoBot.Util;

/// <summary>
/// Images a tool asked to show the realtime model again (DocumentsPlugin.View). A tool result can only
/// be text, so the tool queues the image here and RealtimeAgent adds it to the conversation as a user
/// message right after the tool's output, before the follow-up response. One queue per agent.
/// </summary>
public sealed class ImageViewQueue
{
    private readonly object _lock = new();
    private readonly List<StoredImage> _images = new();

    public void Enqueue(StoredImage image)
    {
        lock (_lock)
            _images.Add(image);
    }

    /// <summary>Returns the queued images, oldest first, and empties the queue.</summary>
    public IReadOnlyList<StoredImage> TakeAll()
    {
        lock (_lock)
        {
            var images = _images.ToList();
            _images.Clear();
            return images;
        }
    }
}
