using System.Security;
using System.Text.Json.Serialization;

namespace WebGallery.Services;

public sealed record FsEntry(
    string Name,
    string Path,
    bool Dir,
    long Size,
    string Mtime,
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RelDir = null);

public sealed class FileSystemService
{
    public const int DefaultMaxFlatEntries = 100_000;

    private readonly PathGuard guard;

    /// <summary>Maximum media entries returned by recursive flatten; 0 means unlimited.</summary>
    public int MaxFlatEntries { get; }

    public FileSystemService(PathGuard guard, IConfiguration config)
    {
        this.guard = guard;
        var raw = config["WEBGALLERY_MAX_FLAT_ENTRIES"];
        if (string.IsNullOrWhiteSpace(raw))
        {
            MaxFlatEntries = DefaultMaxFlatEntries;
        }
        else if (int.TryParse(raw.Trim(), out var parsed))
        {
            MaxFlatEntries = parsed <= 0 ? 0 : parsed;
        }
        else
        {
            MaxFlatEntries = DefaultMaxFlatEntries;
        }
    }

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

    /// <summary>Lists immediate directories plus whitelisted media files.</summary>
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
            catch (SecurityException) { }
        }

        return (ResolveAllowedParent(dir), entries);
    }

    /// <summary>
    /// Recursively flattens a folder tree (iterative BFS, no stack overflow), returning all whitelisted
    /// media files from all accessible subfolders. Skips hidden/system/reparse-point child directories
    /// to prevent NTFS junction cycles and symlink root escapes. Cancellable and capped safely.
    /// </summary>
    public (string Parent, List<FsEntry> Entries, bool Truncated, int ScannedDirs) ListFlat(
        string fullPath,
        CancellationToken ct,
        int? maxEntriesOverride = null)
    {
        var limit = maxEntriesOverride ?? MaxFlatEntries; // 0 = no limit
        var rootDir = new DirectoryInfo(fullPath);
        if (!rootDir.Exists) throw new DirectoryNotFoundException($"Directory not found: {fullPath}");

        var rootFull = Path.TrimEndingDirectorySeparator(rootDir.FullName);
        var entries = new List<FsEntry>();
        var queue = new Queue<DirectoryInfo>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        visited.Add(rootFull);
        queue.Enqueue(rootDir);

        var truncated = false;
        var scannedDirs = 0;

        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = queue.Dequeue();
            scannedDirs++;

            var rel = Path.GetRelativePath(rootDir.FullName, current.FullName);
            string? relDir = rel == "." ? null : rel;

            IEnumerable<FileSystemInfo> children;
            try
            {
                children = current.EnumerateFileSystemInfos();
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            catch (SecurityException) { continue; }

            using var enumerator = children.GetEnumerator();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                FileSystemInfo info;
                try
                {
                    if (!enumerator.MoveNext()) break;
                    info = enumerator.Current;
                }
                catch (IOException) { break; }
                catch (UnauthorizedAccessException) { break; }
                catch (SecurityException) { break; }

                try
                {
                    var attrs = info.Attributes;
                    if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;

                    if (info is DirectoryInfo subDir)
                    {
                        // Never traverse junctions/symlinks during recursive flatten (prevents cycles & root escapes)
                        if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                        var subKey = Path.TrimEndingDirectorySeparator(subDir.FullName);
                        if (visited.Add(subKey)) queue.Enqueue(subDir);
                    }
                    else if (info is FileInfo f && MediaTypes.TryGet(f.Name, out var kind, out _))
                    {
                        entries.Add(new FsEntry(
                            f.Name,
                            f.FullName,
                            Dir: false,
                            f.Length,
                            f.LastWriteTimeUtc.ToString("o"),
                            kind,
                            relDir));

                        if (limit > 0 && entries.Count >= limit)
                        {
                            truncated = true;
                            return (ResolveAllowedParent(rootDir), entries, truncated, scannedDirs);
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
            }
        }

        return (ResolveAllowedParent(rootDir), entries, truncated, scannedDirs);
    }

    private string ResolveAllowedParent(DirectoryInfo dir)
    {
        var parentInfo = dir.Parent;
        if (parentInfo is null) return "";
        return guard.Resolve(parentInfo.FullName, out _) is not null ? parentInfo.FullName : "";
    }
}
