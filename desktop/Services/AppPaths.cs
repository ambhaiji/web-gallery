namespace WebGallery.Admin.Services;

/// <summary>
/// Resolves persistent AppData paths (%LOCALAPPDATA%\WebGallery) and locates the
/// companion headless WebGallery server binary in both installed and dev layouts.
/// </summary>
public static class AppPaths
{
    public static string DataDir
    {
        get
        {
            var overrideDir = Environment.GetEnvironmentVariable("WEBGALLERY_DATA_DIR");
            var dir = !string.IsNullOrWhiteSpace(overrideDir)
                ? overrideDir.Trim()
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebGallery");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string EnvFilePath => Path.Combine(DataDir, ".env");
    public static string AppPrefsPath => Path.Combine(DataDir, "admin-prefs.json");
    public static string CertsDir => Path.Combine(DataDir, "certs");
    public static string RootCaPath => Path.Combine(CertsDir, "webgallery-ca.crt");
    public static string IssuedClientsPath => Path.Combine(CertsDir, "clients", "issued.json");
    public static string RevokedSerialsPath => Path.Combine(CertsDir, "revoked.txt");
    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "webgallery.ico");

    /// <summary>
    /// Locates WebGallery.exe and its content root directory (containing wwwroot/).
    /// Search order:
    ///   1. Installed layout: <AppBase>\server\WebGallery.exe
    ///   2. Dev layout:       <repo>\server\bin\Release|Debug\net10.0-windows\WebGallery.exe (contentRoot = <repo>\server)
    /// </summary>
    public static (string? ExePath, string? WorkingDir) FindServerBinary()
    {
        // 1. Installed layout (%LOCALAPPDATA%\Programs\WebGallery\server\WebGallery.exe)
        var installedDir = Path.Combine(AppContext.BaseDirectory, "server");
        var installedExe = Path.Combine(installedDir, "WebGallery.exe");
        if (File.Exists(installedExe))
            return (installedExe, installedDir);

        // 2. Repo dev layout: walk upward to find server/WebGallery.csproj
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && cur is not null; i++, cur = cur.Parent)
        {
            var serverDir = Path.Combine(cur.FullName, "server");
            if (!File.Exists(Path.Combine(serverDir, "WebGallery.csproj"))) continue;

            var relExe = Path.Combine(serverDir, "bin", "Release", "net10.0-windows", "WebGallery.exe");
            if (File.Exists(relExe)) return (relExe, serverDir);

            var dbgExe = Path.Combine(serverDir, "bin", "Debug", "net10.0-windows", "WebGallery.exe");
            if (File.Exists(dbgExe)) return (dbgExe, serverDir);
        }

        return (null, null);
    }
}
