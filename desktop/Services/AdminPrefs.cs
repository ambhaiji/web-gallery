using System.Text.Json;
using Microsoft.Win32;

namespace WebGallery.Admin.Services;

public sealed class AdminPrefs
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "WebGalleryAdmin";

    public bool AutoStartServer { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = true;

    public static AdminPrefs Load()
    {
        try
        {
            if (File.Exists(AppPaths.AppPrefsPath))
            {
                var p = JsonSerializer.Deserialize<AdminPrefs>(File.ReadAllText(AppPaths.AppPrefsPath));
                if (p is not null) return p;
            }
        }
        catch { /* fallback to defaults */ }
        return new AdminPrefs();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(AppPaths.AppPrefsPath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* ignore */ }
    }

    public static bool IsStartWithWindowsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(RunValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    public static void SetStartWithWindows(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
        if (enabled)
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
                key.SetValue(RunValueName, $"\"{exe}\" --minimized", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
    }
}
