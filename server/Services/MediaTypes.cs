namespace WebGallery.Services;

public static class MediaTypes
{
    private static readonly Dictionary<string, (string Kind, string Mime)> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = ("image", "image/jpeg"),
        [".jpeg"] = ("image", "image/jpeg"),
        [".png"] = ("image", "image/png"),
        [".gif"] = ("image", "image/gif"),
        [".bmp"] = ("image", "image/bmp"),
        [".webp"] = ("image", "image/webp"),
        [".avif"] = ("image", "image/avif"),
        [".mp4"] = ("video", "video/mp4"),
        [".webm"] = ("video", "video/webm"),
        [".mov"] = ("video", "video/quicktime"),
        [".mkv"] = ("video", "video/x-matroska"),
        [".mp3"] = ("audio", "audio/mpeg"),
        [".wav"] = ("audio", "audio/wav"),
        [".flac"] = ("audio", "audio/flac"),
        [".m4a"] = ("audio", "audio/mp4"),
        [".ogg"] = ("audio", "audio/ogg"),
    };

    public static bool TryGet(string path, out string kind, out string mime)
    {
        if (Map.TryGetValue(Path.GetExtension(path), out var entry))
        {
            (kind, mime) = entry;
            return true;
        }
        kind = mime = "";
        return false;
    }

    /// <summary>Thumbnails make sense for images and videos; audio gets a client-side icon.</summary>
    public static bool SupportsThumbnail(string path) =>
        TryGet(path, out var kind, out _) && kind is "image" or "video";
}
