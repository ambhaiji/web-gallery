namespace WebGallery.Services;

/// <summary>
/// Minimal .env loader. Looks for a .env file in the working directory, then next to the
/// executable; the first one found wins. Lines are KEY=VALUE; blank lines and #-comments
/// are ignored. Real environment variables always take precedence over .env values.
///
/// WEBGALLERY_DOTENV overrides which file is loaded: set it to another file name/path
/// (e.g. ".env.test") to load that instead, or to "skip" to load no file at all —
/// useful for test/automation runs that must not pick up the owner's .env.
/// </summary>
public static class DotEnv
{
    public static string? Load()
    {
        var selector = Environment.GetEnvironmentVariable("WEBGALLERY_DOTENV");
        if (selector is not null &&
            (selector.Equals("skip", StringComparison.OrdinalIgnoreCase) ||
             selector.Equals("none", StringComparison.OrdinalIgnoreCase)))
            return null;

        var fileName = string.IsNullOrWhiteSpace(selector) ? ".env" : selector.Trim();
        var dataDir = Environment.GetEnvironmentVariable("WEBGALLERY_DATA_DIR");
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(dataDir))
            candidates.Add(Path.Combine(dataDir.Trim(), fileName));
        candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), fileName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, fileName));

        var file = candidates.FirstOrDefault(File.Exists);
        if (file is null) return null;

        foreach (var raw in File.ReadAllLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var eq = line.IndexOf('=');
            if (eq <= 0) continue;

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim().Trim('"');
            if (Environment.GetEnvironmentVariable(key) is null)
                Environment.SetEnvironmentVariable(key, value);
        }

        return file;
    }
}
