namespace WebGallery.Services;

public sealed record FsEntry(string Name, string Path, bool Dir, long Size, string Mtime, string Kind);

public sealed class FileSystemService(PathGuard guard)
{
    /// <summary>Top-level locations: real drives in full-access mode, configured roots otherwise.</summary>
    public List<FsEntry> GetOrigins()
    {
        if (guard.FullAccess)
        {
            return DriveInfo.GetDrives()
                .Where(d => d.IsReady)
                .Select(d => new FsEntry(
                    d.Name.TrimEnd('\\'),
                    d.Name,
                    Dir: true,
                    Size: 0,
                    Mtime: DateTime.UtcNow.ToString("o"),
                    Kind: "dir"))
                .ToList();
        }

        return guard.Roots
            .Select(r => new FsEntry(Path.GetFileName(r) is { Length: > 0 } n ? n : r, r, true, 0,
                DateTime.UtcNow.ToString("o"), "dir"))
            .ToList();
    }

    /// <summary>Lists directories plus whitelisted media files. Throws for I/O errors; caller maps to a WS error.</summary>
    public (string Parent, List<FsEntry> Entries) List(string fullPath)
    {
        var dir = new DirectoryInfo(fullPath);
        if (!dir.Exists) throw new DirectoryNotFoundException($"Directory not found: {fullPath}");

        var entries = new List<FsEntry>();
        foreach (var info in dir.EnumerateFileSystemInfos())
        {
            try
            {
                if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;

                if (info is DirectoryInfo d)
                {
                    entries.Add(new FsEntry(d.Name, d.FullName, true, 0, d.LastWriteTimeUtc.ToString("o"), "dir"));
                }
                else if (info is FileInfo f && MediaTypes.TryGet(f.Name, out var kind, out _))
                {
                    entries.Add(new FsEntry(f.Name, f.FullName, false, f.Length, f.LastWriteTimeUtc.ToString("o"), kind));
                }
            }
            catch (IOException) { /* skip unreadable entries (locks, reparse points) */ }
            catch (UnauthorizedAccessException) { }
        }

        var parentInfo = dir.Parent;
        string parent = "";
        if (parentInfo is not null)
        {
            // Only advertise a parent the guard would actually allow.
            parent = guard.Resolve(parentInfo.FullName, out _) is not null ? parentInfo.FullName : "";
        }

        return (parent, entries);
    }
}
