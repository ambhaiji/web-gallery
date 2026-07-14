namespace WebGallery.Services;

/// <summary>
/// Minimal .env loader. Looks for a .env file in the working directory, then next to the
/// executable; the first one found wins. Lines are KEY=VALUE; blank lines and #-comments
/// are ignored. Real environment variables always take precedence over .env values.
/// </summary>
public static class DotEnv
{
    public static string? Load()
    {
        var candidates = new[]
        {
            Path.Combine(Directory.GetCurrentDirectory(), ".env"),
            Path.Combine(AppContext.BaseDirectory, ".env"),
        };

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
