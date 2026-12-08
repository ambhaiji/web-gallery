using System.Runtime.InteropServices;

namespace WebGallery.Services;

/// <summary>
/// Reads media properties from the Windows Shell property system —
/// the same metadata Explorer shows in its Length column.
/// </summary>
public sealed class MediaMetaService(MediaWorkScheduler scheduler)
{
    // PKEY_Media_Duration: 100ns units, VT_UI8
    private static readonly Guid MediaFmtId = new("64440490-4C8B-11D1-8B70-080036B11A03");
    private const uint DurationPid = 3;
    private const ushort VT_UI8 = 21;

    public Task<double?> GetDurationSecondsAsync(string path, CancellationToken ct) =>
        scheduler.RunMetaAsync(() => GetDurationSeconds(path), ct);

    public double? GetDurationSeconds(string path)
    {
        var iid = typeof(IPropertyStore).GUID;
        IPropertyStore? store = null;
        try
        {
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out store) != 0 || store is null)
                return null;

            var key = new PROPERTYKEY { fmtid = MediaFmtId, pid = DurationPid };
            if (store.GetValue(ref key, out var value) != 0) return null;
            try
            {
                return value.vt == VT_UI8 ? value.uhVal / 10_000_000.0 : null;
            }
            finally
            {
                PropVariantClear(ref value);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (store is not null) Marshal.ReleaseComObject(store);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    // Real x64 PROPVARIANT is 24 bytes (8-byte header + 16-byte union);
    // undersizing it lets GetValue corrupt the stack.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public ulong uhVal;
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(
        string pszPath, IntPtr pbc, uint flags, ref Guid riid, out IPropertyStore ppv);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);
}
