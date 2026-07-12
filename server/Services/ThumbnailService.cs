using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace WebGallery.Services;

/// <summary>
/// Extracts thumbnails via the Windows Shell (IShellItemImageFactory) — the same pipeline
/// Explorer uses, so warm entries come straight from the system thumbnail cache and cold
/// ones are generated (and cached) by the Shell, including video frames.
/// </summary>
public sealed class ThumbnailService
{
    // Cap concurrent Shell extractions; a scrolling grid can burst hundreds of requests.
    private readonly SemaphoreSlim _gate = new(4);

    public async Task<byte[]?> GetJpegAsync(string path, int size, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await Task.Run(() => Extract(path, size), ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static byte[]? Extract(string path, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        IShellItemImageFactory? factory = null;
        var hBitmap = IntPtr.Zero;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);

            var hr = factory.GetImage(new SIZE(size, size), SIIGBF.BIGGERSIZEOK, out hBitmap);
            if (hr != 0 || hBitmap == IntPtr.Zero) return null;

            using var bitmap = Image.FromHbitmap(hBitmap);
            using var ms = new MemoryStream();
            bitmap.Save(ms, ImageFormat.Jpeg);
            return ms.ToArray();
        }
        catch
        {
            return null; // client falls back to a type icon
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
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
