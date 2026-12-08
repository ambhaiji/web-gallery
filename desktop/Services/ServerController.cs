using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace WebGallery.Admin.Services;

public enum ServerState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Error,
}

public sealed record ClientCertView(
    string Name,
    string Serial,
    string Thumbprint,
    string P12File,
    DateTimeOffset IssuedUtc,
    DateTimeOffset ExpiresUtc,
    string Status);

public sealed class ServerController : IDisposable
{
    private readonly object _gate = new();
    private Process? _process;
    private string? _shutdownEventName;
    private readonly Queue<string> _logLines = new();
    private const int MaxLogLines = 300;
    private bool _intentionalStop;

    public ServerState State { get; private set; } = ServerState.Stopped;
    public string StatusDetail { get; private set; } = "Server is stopped";
    public int? ProcessId => _process is { HasExited: false } p ? p.Id : null;

    public event Action<ServerState, string>? StateChanged;
    public event Action<string>? LogAppended;

    public string GetAllLogs()
    {
        lock (_gate) return string.Join(Environment.NewLine, _logLines);
    }

    public void ClearLogs()
    {
        lock (_gate) _logLines.Clear();
    }

    private void AppendLog(string line)
    {
        var stamped = $"[{DateTime.Now:HH:mm:ss}] {line}";
        lock (_gate)
        {
            _logLines.Enqueue(stamped);
            while (_logLines.Count > MaxLogLines) _logLines.Dequeue();
        }
        LogAppended?.Invoke(stamped);
    }

    private void SetState(ServerState state, string detail)
    {
        State = state;
        StatusDetail = detail;
        StateChanged?.Invoke(state, detail);
    }

    public async Task<bool> StartAsync(EnvConfig config)
    {
        if (State is ServerState.Running or ServerState.Starting)
            return true;

        var (exePath, workingDir) = AppPaths.FindServerBinary();
        if (exePath is null || workingDir is null)
        {
            const string msg = "WebGallery.exe server binary not found. Run scripts\\install-app.ps1 or build server\\WebGallery.csproj.";
            AppendLog("ERROR: " + msg);
            SetState(ServerState.Error, msg);
            return false;
        }

        if (!config.FullAccess && config.ScopedRoots.Count == 0)
        {
            const string msg = "Access is set to Scoped Folders, but no folders are configured. Add at least one folder or switch to All Drives.";
            AppendLog("ERROR: " + msg);
            SetState(ServerState.Error, msg);
            return false;
        }

        config.Save(AppPaths.EnvFilePath);
        SetState(ServerState.Starting, "Starting Web Gallery server…");

        var evName = $"WebGallery_Stop_{Guid.NewGuid():N}";
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.Environment["WEBGALLERY_DATA_DIR"] = AppPaths.DataDir;
        psi.Environment["WEBGALLERY_SHUTDOWN_EVENT"] = evName;

        // Ensure .env in AppData drives all values (clear any inherited WEBGALLERY_* from parent shell)
        foreach (var key in psi.Environment.Keys.Where(k =>
                     k.StartsWith("WEBGALLERY_", StringComparison.OrdinalIgnoreCase) &&
                     !k.Equals("WEBGALLERY_DATA_DIR", StringComparison.OrdinalIgnoreCase) &&
                     !k.Equals("WEBGALLERY_SHUTDOWN_EVENT", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            psi.Environment.Remove(key);
        }

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) AppendLog(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) AppendLog("[stderr] " + e.Data); };
        proc.Exited += (_, _) =>
        {
            var expected = _intentionalStop;
            var code = 0;
            try { code = proc.ExitCode; } catch { }
            lock (_gate)
            {
                if (ReferenceEquals(_process, proc))
                {
                    _process = null;
                    _shutdownEventName = null;
                }
            }
            if (expected)
            {
                SetState(ServerState.Stopped, "Server is stopped");
            }
            else
            {
                AppendLog($"Server exited unexpectedly (exit code {code}).");
                SetState(ServerState.Error, $"Exited unexpectedly (code {code})");
            }
        };

        try
        {
            _intentionalStop = false;
            if (!proc.Start())
            {
                SetState(ServerState.Error, "Failed to launch WebGallery.exe.");
                return false;
            }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            lock (_gate)
            {
                _process = proc;
                _shutdownEventName = evName;
            }

            // Brief startup check so immediate config/port failures surface right away
            await Task.Delay(700);
            if (proc.HasExited)
                return false;

            var summary = config.HttpsEnabled
                ? $"Running on HTTPS :{config.HttpsPort}" + (config.MdnsEnabled ? $" ({EnvConfig.NormalizeMdnsHost(config.MdnsHost)})" : "")
                : $"Running on HTTP :{config.HttpPort}";
            SetState(ServerState.Running, summary);
            return true;
        }
        catch (Exception ex)
        {
            AppendLog("ERROR: " + ex.Message);
            SetState(ServerState.Error, ex.Message);
            return false;
        }
    }

    public async Task StopAsync()
    {
        Process? proc;
        string? evName;
        lock (_gate)
        {
            proc = _process;
            evName = _shutdownEventName;
        }

        if (proc is null || proc.HasExited)
        {
            SetState(ServerState.Stopped, "Server is stopped");
            return;
        }

        _intentionalStop = true;
        SetState(ServerState.Stopping, "Stopping server gracefully…");

        try
        {
            if (!string.IsNullOrEmpty(evName))
            {
                try
                {
                    using var ev = EventWaitHandle.OpenExisting(evName);
                    ev.Set();
                }
                catch { /* event not yet created */ }
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        }
        finally
        {
            lock (_gate)
            {
                _process = null;
                _shutdownEventName = null;
            }
            SetState(ServerState.Stopped, "Server is stopped");
        }
    }

    public async Task<bool> RestartAsync(EnvConfig config)
    {
        await StopAsync();
        await Task.Delay(250);
        return await StartAsync(config);
    }

    public static string? GetRootCaFingerprint()
    {
        if (!File.Exists(AppPaths.RootCaPath)) return null;
        try
        {
            using var cert = X509CertificateLoader.LoadCertificateFromFile(AppPaths.RootCaPath);
            var hash = cert.GetCertHash(HashAlgorithmName.SHA256);
            return string.Join(":", hash.Select(b => b.ToString("X2")));
        }
        catch
        {
            return null;
        }
    }

    public static (bool Ok, string Message) InstallRootCaForCurrentUser()
    {
        if (!File.Exists(AppPaths.RootCaPath))
            return (false, "Root CA has not been generated yet. Start the server once with HTTPS enabled.");
        try
        {
            using var cert = X509CertificateLoader.LoadCertificateFromFile(AppPaths.RootCaPath);
            using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            store.Add(cert);
            return (true, "Installed Web Gallery Local Root CA into Windows CurrentUser\\Root.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static List<ClientCertView> LoadIssuedClients()
    {
        var result = new List<ClientCertView>();
        if (!File.Exists(AppPaths.IssuedClientsPath)) return result;

        var revoked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(AppPaths.RevokedSerialsPath))
        {
            foreach (var raw in File.ReadAllLines(AppPaths.RevokedSerialsPath))
            {
                var line = raw.Split('#')[0].Trim();
                if (line.Length > 0) revoked.Add(line.Replace(":", "").Replace(" ", "").ToUpperInvariant());
            }
        }

        try
        {
            var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var records = JsonSerializer.Deserialize<List<RawClientRecord>>(File.ReadAllText(AppPaths.IssuedClientsPath), opts) ?? [];
            foreach (var r in records)
            {
                var status = revoked.Contains(r.Serial) ? "REVOKED"
                    : (r.ExpiresUtc < DateTimeOffset.UtcNow ? "EXPIRED" : "ACTIVE");
                result.Add(new ClientCertView(r.Name, r.Serial, r.Thumbprint, r.P12File, r.IssuedUtc, r.ExpiresUtc, status));
            }
        }
        catch { }

        return result;
    }

    public async Task<(bool Ok, string Output, string? P12Path)> IssueClientCertAsync(
        string deviceName, string password, int days, bool installOnThisPc)
    {
        var args = new List<string> { "--issue-client", deviceName.Trim(), "--days", days.ToString() };
        if (!string.IsNullOrEmpty(password))
        {
            args.Add("--password");
            args.Add(password);
        }

        var (ok, output) = await RunServerCliAsync(args);
        if (!ok) return (false, output, null);

        string? p12Path = null;
        foreach (var line in output.Split('\n'))
        {
            var idx = line.IndexOf("PKCS#12 file :", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                p12Path = line[(idx + "PKCS#12 file :".Length)..].Trim();
                break;
            }
        }

        if (installOnThisPc && p12Path is not null && File.Exists(p12Path))
        {
            try
            {
                using var cert = X509CertificateLoader.LoadPkcs12FromFile(
                    p12Path, password,
                    X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
                using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
                store.Open(OpenFlags.ReadWrite);
                store.Add(cert);
                output += Environment.NewLine + "Installed into Windows CurrentUser\\My certificate store.";
            }
            catch (Exception ex)
            {
                output += Environment.NewLine + "Warning: Issued .p12, but local store import failed: " + ex.Message;
            }
        }

        return (true, output, p12Path);
    }

    public Task<(bool Ok, string Output)> RevokeClientCertAsync(string nameOrSerial) =>
        RunServerCliAsync(["--revoke-client", nameOrSerial.Trim()]);

    private static async Task<(bool Ok, string Output)> RunServerCliAsync(IReadOnlyList<string> args)
    {
        var (exePath, workingDir) = AppPaths.FindServerBinary();
        if (exePath is null || workingDir is null)
            return (false, "WebGallery.exe server binary not found.");

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["WEBGALLERY_DATA_DIR"] = AppPaths.DataDir;

        var sb = new StringBuilder();
        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();

        if (!string.IsNullOrWhiteSpace(stdout)) sb.AppendLine(stdout.Trim());
        if (!string.IsNullOrWhiteSpace(stderr)) sb.AppendLine(stderr.Trim());
        return (proc.ExitCode == 0, sb.ToString().Trim());
    }

    public void Dispose()
    {
        Process? proc;
        string? evName;
        lock (_gate)
        {
            proc = _process;
            evName = _shutdownEventName;
        }

        if (proc is not null && !proc.HasExited)
        {
            _intentionalStop = true;
            try
            {
                if (!string.IsNullOrEmpty(evName))
                {
                    using var ev = EventWaitHandle.OpenExisting(evName);
                    ev.Set();
                }
                if (!proc.WaitForExit(2500))
                    proc.Kill(entireProcessTree: true);
            }
            catch
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            }
        }
    }

    private sealed record RawClientRecord(
        string Name,
        string Serial,
        string Thumbprint,
        string P12File,
        DateTimeOffset IssuedUtc,
        DateTimeOffset ExpiresUtc);
}
