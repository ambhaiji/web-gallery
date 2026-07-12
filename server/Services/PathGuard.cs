namespace WebGallery.Services;

/// <summary>
/// Central access-control decision point. Two modes:
///  - Full access (WEBGALLERY_FULL_ACCESS=1|true): any local path is browsable.
///  - Restricted (default): only paths under WEBGALLERY_ROOTS (semicolon-separated).
/// If neither is configured the guard fails closed with a setup hint.
/// </summary>
public sealed class PathGuard
{
    public bool FullAccess { get; }
    public IReadOnlyList<string> Roots { get; }
    public bool Configured => FullAccess || Roots.Count > 0;

    public const string SetupHint =
        "Access is not configured. Set WEBGALLERY_FULL_ACCESS=1 for unrestricted local/dev use, " +
        "or WEBGALLERY_ROOTS=C:\\Path1;D:\\Path2 to allow specific directories.";

    public PathGuard(IConfiguration config)
    {
        var flag = config["WEBGALLERY_FULL_ACCESS"] ?? config["Gallery:FullAccess"];
        FullAccess = flag is not null &&
                     (flag.Equals("1") || flag.Equals("true", StringComparison.OrdinalIgnoreCase));

        var roots = config["WEBGALLERY_ROOTS"] ?? config["Gallery:Roots"] ?? "";
        Roots = roots
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r)))
            .Where(Directory.Exists)
            .ToArray();
    }

    /// <summary>Canonicalizes the path and checks it is browsable. Returns null with a reason on failure.</summary>
    public string? Resolve(string? requested, out string error)
    {
        error = "";
        if (!Configured) { error = SetupHint; return null; }
        if (string.IsNullOrWhiteSpace(requested)) { error = "Empty path."; return null; }

        string full;
        try { full = Path.GetFullPath(requested.Trim()); }
        catch { error = "Invalid path."; return null; }

        if (FullAccess) return full;

        var normalized = Path.TrimEndingDirectorySeparator(full);
        foreach (var root in Roots)
        {
            if (normalized.Equals(root, StringComparison.OrdinalIgnoreCase)) return full;
            // Separator guard: "D:\Photos" must not admit "D:\PhotosEvil".
            if (normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return full;
        }

        error = "Path is outside the configured roots.";
        return null;
    }
}
