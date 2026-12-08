using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WebGallery.Services;

/// <summary>
/// Extracts thumbnails via the Windows Shell (IShellItemImageFactory with THUMBNAILONLY on an STA thread)
/// so Explorer's cache is reused for videos and images without falling back to ugly file-type icons.
/// For standard raster images where the Shell cache misses (e.g. cold files or virtual/subst drives),
/// falls back to fast EXIF-orientation-aware System.Drawing bicubic resizing.
/// </summary>
public sealed class ThumbnailService(MediaWorkScheduler scheduler)
{
    private const long MaxCacheBytes = 64L * 1024 * 1024; // 64 MB bounded in-memory JPEG LRU cache
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _cacheMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<CacheEntry> _lru = new();
    private long _cacheBytes;

    private sealed record CacheEntry(string Key, byte[] Data);

    private static readonly HashSet<string> GdiImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp",
    };

    public async Task<byte[]?> GetJpegAsync(string path, int size, CancellationToken ct)
    {
        long mtimeTicks = 0;
        try { mtimeTicks = File.GetLastWriteTimeUtc(path).Ticks; } catch { }
        var key = $"{path}|{size}|{mtimeTicks}";

        if (TryGetCached(key, out var cached))
            return cached;

        var bytes = await scheduler.RunThumbAsync(() => Extract(path, size), ct);
        if (bytes is not null)
            PutCached(key, bytes);
        return bytes;
    }

    private bool TryGetCached(string key, out byte[]? data)
    {
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                data = node.Value.Data;
                return true;
            }
        }
        data = null;
        return false;
    }

    private void PutCached(string key, byte[] data)
    {
        if (data.Length > MaxCacheBytes / 4) return;
        lock (_cacheLock)
        {
            if (_cacheMap.TryGetValue(key, out var existing))
            {
                _cacheBytes -= existing.Value.Data.Length;
                _lru.Remove(existing);
                _cacheMap.Remove(key);
            }

            var node = new LinkedListNode<CacheEntry>(new CacheEntry(key, data));
            _lru.AddFirst(node);
            _cacheMap[key] = node;
            _cacheBytes += data.Length;

            while (_cacheBytes > MaxCacheBytes && _lru.Last is { } tail)
            {
                _cacheBytes -= tail.Value.Data.Length;
                _cacheMap.Remove(tail.Value.Key);
                _lru.RemoveLast();
            }
        }
    }

    private static byte[]? Extract(string path, int size)
    {
        // 1. Try Windows Shell thumbnail pipeline (strictly THUMBNAILONLY — never file-type icons)
        var shellBytes = ExtractFromShell(path, size);
        if (shellBytes is not null) return shellBytes;

        // 2. Fallback for standard raster images (handles cold files, subst drives, etc.)
        if (GdiImageExts.Contains(Path.GetExtension(path)))
            return ExtractWithGdi(path, size);

        return null;
    }

    private static byte[]? ExtractFromShell(string path, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        IShellItemImageFactory? factory = null;
        var hBitmap = IntPtr.Zero;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);

            var hr = factory.GetImage(
                new SIZE(size, size),
                SIIGBF.BIGGERSIZEOK | SIIGBF.THUMBNAILONLY,
                out hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero) return null;

            using var bitmap = Image.FromHbitmap(hBitmap);
            return EncodeJpeg(bitmap, 84L);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    private static byte[]? ExtractWithGdi(string path, int size)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var src = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: false);

            ApplyExifOrientation(src);

            var scale = Math.Min(1.0, (double)size / Math.Max(src.Width, src.Height));
            var tw = Math.Max(1, (int)Math.Round(src.Width * scale));
            var th = Math.Max(1, (int)Math.Round(src.Height * scale));

            using var dest = new Bitmap(tw, th, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(dest))
            {
                g.Clear(Color.Black);
                g.CompositingQuality = CompositingQuality.HighSpeed;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighSpeed;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, 0, 0, tw, th);
            }
            return EncodeJpeg(dest, 82L);
        }
        catch
        {
            return null;
        }
    }

    private static void ApplyExifOrientation(Image img)
    {
        const int OrientationId = 0x0112;
        if (!img.PropertyIdList.Contains(OrientationId)) return;
        try
        {
            var prop = img.GetPropertyItem(OrientationId);
            if (prop?.Value is null || prop.Value.Length < 2) return;
            var orient = BitConverter.ToUInt16(prop.Value, 0);
            var flip = orient switch
            {
                2 => RotateFlipType.RotateNoneFlipX,
                3 => RotateFlipType.Rotate180FlipNone,
                4 => RotateFlipType.Rotate180FlipX,
                5 => RotateFlipType.Rotate90FlipX,
                6 => RotateFlipType.Rotate90FlipNone,
                7 => RotateFlipType.Rotate270FlipX,
                8 => RotateFlipType.Rotate270FlipNone,
                _ => RotateFlipType.RotateNoneFlipNone,
            };
            if (flip != RotateFlipType.RotateNoneFlipNone) img.RotateFlip(flip);
        }
        catch { /* ignore malformed EXIF */ }
    }

    private static byte[] EncodeJpeg(Image bitmap, long quality)
    {
        using var ms = new MemoryStream();
        var encoder = ImageCodecInfo.GetImageEncoders().FirstOrDefault(e => e.FormatID == ImageFormat.Jpeg.Guid);
        if (encoder is not null)
        {
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(Encoder.Quality, quality);
            bitmap.Save(ms, encoder, ep);
        }
        else
        {
            bitmap.Save(ms, ImageFormat.Jpeg);
        }
        return ms.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct SIZE(int cx, int cy)
    {
        public readonly int Cx = cx;
        public readonly int Cy = cy;
    }

    [Flags]
    private enum SIIGBF : uint
    {
        RESIZETOFIT = 0x00,
        BIGGERSIZEOK = 0x01,
        MEMORYONLY = 0x02,
        ICONONLY = 0x04,
        THUMBNAILONLY = 0x08,
        INCACHEONLY = 0x10,
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
