using System.Net;
using System.Net.WebSockets;
using System.Security.Authentication;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.AspNetCore.StaticFiles;
using WebGallery.Services;

var dotEnvFile = DotEnv.Load(); // before the builder so env-based config sees .env values

// Built-in mTLS client certificate CLI (--issue-client / --list-clients / --revoke-client)
if (args.Length > 0 && args[0] is "--issue-client" or "--list-clients" or "--revoke-client")
{
    var cliConfig = new ConfigurationBuilder().AddEnvironmentVariables().Build();
    var contentRoot = Directory.GetCurrentDirectory();
    var certDir = LocalTlsService.ResolveCertDir(cliConfig, contentRoot);

    switch (args[0])
    {
        case "--issue-client":
        {
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
            {
                Console.Error.WriteLine("Usage: WebGallery --issue-client <device-name> [--password <pin>] [--days <1095>]");
                return 1;
            }
            var deviceName = args[1];
            string password = "";
            int days = 1095;
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--password" && i + 1 < args.Length) password = args[++i];
                else if (args[i] == "--days" && i + 1 < args.Length && int.TryParse(args[++i], out var d)) days = d;
            }

            var (rec, p12Path) = LocalTlsService.IssueClientCertificate(cliConfig, contentRoot, deviceName, password, days);
            Console.WriteLine($"Issued mTLS client certificate for '{rec.Name}'");
            Console.WriteLine($"  PKCS#12 file : {p12Path}");
            Console.WriteLine($"  Serial       : {rec.Serial}");
            Console.WriteLine($"  Thumbprint   : {rec.Thumbprint}");
            Console.WriteLine($"  Valid until  : {rec.ExpiresUtc:yyyy-MM-dd}");
            Console.WriteLine("Transfer this .p12 file privately to the device and install it as a User/Client certificate.");
            return 0;
        }
        case "--list-clients":
        {
            var registry = LocalTlsService.LoadClientRegistry(certDir);
            var revoked = LocalTlsService.LoadRevokedSerials(certDir);
            if (registry.Count == 0)
            {
                Console.WriteLine($"No client certificates issued yet in {certDir}.");
                Console.WriteLine("Issue one with: WebGallery --issue-client \"My-Phone\" --password \"your-pin\"");
                return 0;
            }
            foreach (var r in registry)
            {
                var status = revoked.Contains(r.Serial) ? "REVOKED"
                    : (r.ExpiresUtc < DateTimeOffset.UtcNow ? "EXPIRED" : "ACTIVE");
                Console.WriteLine($"[{status,-7}] {r.Name}  |  Serial: {r.Serial}  |  Expires: {r.ExpiresUtc:yyyy-MM-dd}  |  File: {r.P12File}");
            }
            return 0;
        }
        case "--revoke-client":
        {
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
            {
                Console.Error.WriteLine("Usage: WebGallery --revoke-client <device-name-or-serial>");
                return 1;
            }
            var count = LocalTlsService.RevokeClientCertificate(certDir, args[1]);
            Console.WriteLine(count > 0
                ? $"Revoked {count} client certificate(s) matching '{args[1]}' (takes effect immediately)."
                : $"No matching active client certificate found for '{args[1]}'.");
            return count > 0 ? 0 : 1;
        }
    }
}

var builder = WebApplication.CreateBuilder(args);

// Logging: Release builds default to completely silent (zero stdout/file-path logging);
// Debug builds default to Information. Override anytime with WEBGALLERY_LOG_LEVEL=none|error|warning|info|debug.
var logLevelEnv = Environment.GetEnvironmentVariable("WEBGALLERY_LOG_LEVEL")?.Trim();
LogLevel minLogLevel;
if (string.IsNullOrEmpty(logLevelEnv))
{
#if DEBUG
    minLogLevel = LogLevel.Information;
#else
    minLogLevel = LogLevel.None;
#endif
}
else
{
    minLogLevel = logLevelEnv.ToLowerInvariant() switch
    {
        "none" or "off" or "0" => LogLevel.None,
        "critical" or "fatal" => LogLevel.Critical,
        "error" => LogLevel.Error,
        "warn" or "warning" => LogLevel.Warning,
        "info" or "information" => LogLevel.Information,
        "debug" => LogLevel.Debug,
        "trace" => LogLevel.Trace,
        _ => LogLevel.Warning,
    };
}

if (minLogLevel == LogLevel.None)
{
    builder.Logging.ClearProviders();
    builder.Logging.SetMinimumLevel(LogLevel.None);
    builder.Services.Configure<ConsoleLifetimeOptions>(o => o.SuppressStatusMessages = true);
}
else
{
    builder.Logging.SetMinimumLevel(minLogLevel);
}

builder.WebHost.ConfigureKestrel(k => k.AddServerHeader = false);

var httpsFlag = Environment.GetEnvironmentVariable("WEBGALLERY_HTTPS");
var httpsEnabled = httpsFlag is null ||
                   (!httpsFlag.Equals("0") && !httpsFlag.Equals("false", StringComparison.OrdinalIgnoreCase));

var mtlsFlag = Environment.GetEnvironmentVariable("WEBGALLERY_REQUIRE_CLIENT_CERT");
var requireClientCert = mtlsFlag is not null &&
                        (mtlsFlag.Equals("1") || mtlsFlag.Equals("true", StringComparison.OrdinalIgnoreCase));

if (requireClientCert && !httpsEnabled)
{
    Console.Error.WriteLine("ERROR: WEBGALLERY_REQUIRE_CLIENT_CERT=1 requires WEBGALLERY_HTTPS=1 (cannot enforce mTLS over plain HTTP).");
    return 1;
}

var bindHost = Environment.GetEnvironmentVariable("WEBGALLERY_BIND");
if (string.IsNullOrWhiteSpace(bindHost)) bindHost = "localhost";
var bindAll = bindHost is "0.0.0.0" or "*" or "+" or "::";

var httpsPort = int.TryParse(Environment.GetEnvironmentVariable("WEBGALLERY_HTTPS_PORT"), out var hp) ? hp : 5211;
var httpPort = int.TryParse(Environment.GetEnvironmentVariable("WEBGALLERY_HTTP_PORT"), out var p) ? p : 5210;

var mdnsFlag = Environment.GetEnvironmentVariable("WEBGALLERY_MDNS");
var mdnsEnabled = mdnsFlag is not null
    ? (mdnsFlag.Equals("1") || mdnsFlag.Equals("true", StringComparison.OrdinalIgnoreCase))
    : bindAll;
var mdnsHost = (Environment.GetEnvironmentVariable("WEBGALLERY_MDNS_HOST") ?? "webgallery.local")
    .Trim().TrimEnd('.').ToLowerInvariant();
if (string.IsNullOrWhiteSpace(mdnsHost)) mdnsHost = "webgallery.local";
if (!mdnsHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) mdnsHost += ".local";

LocalTlsService.TlsMaterial? tls = null;
ILogger? mtlsLogger = null;

if (httpsEnabled)
{
    tls = LocalTlsService.LoadOrCreate(builder.Configuration, builder.Environment.ContentRootPath);
    if (requireClientCert && tls.CaPublicCertificate is null)
    {
        Console.Error.WriteLine("ERROR: WEBGALLERY_REQUIRE_CLIENT_CERT=1 requires either the built-in local Root CA or WEBGALLERY_TLS_CA_CERT.");
        return 1;
    }

    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        void Listen(int port, bool useTls)
        {
            void Configure(Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions opt)
            {
                if (useTls)
                {
                    opt.UseHttps(https =>
                    {
                        https.ServerCertificate = tls.ServerCertificate;
                        https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
                        if (requireClientCert)
                        {
                            // AllowCertificate still sends TLS CertificateRequest (so browsers send/prompt for the client cert)
                            // and still rejects any invalid/revoked cert during the TLS handshake. Allowing no-cert handshakes
                            // strictly to reach our middleware below lets Firefox's LOAD_ANONYMOUS icon/manifest fetchers load
                            // the 5 public branding assets while every app, WS, and API route remains gated by a valid client cert.
                            https.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
                            https.CheckCertificateRevocation = false; // checked live via server/certs/revoked.txt
                            https.ClientCertificateValidation = (clientCert, _, _) =>
                                LocalTlsService.ValidateClientCertificate(
                                    clientCert, tls.CaPublicCertificate, tls.CertDir, mtlsLogger);
                        }
                    });
                }
            }

            if (bindAll)
                kestrel.ListenAnyIP(port, Configure);
            else if (IPAddress.TryParse(bindHost, out var ip))
                kestrel.Listen(ip, port, Configure);
            else
                kestrel.ListenLocalhost(port, Configure);
        }

        Listen(httpsPort, useTls: true);
        if (httpPort > 0 && httpPort != httpsPort)
            Listen(httpPort, useTls: false);
    });
}
else
{
    builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "http://localhost:5210");
}

builder.Services.AddSingleton<PathGuard>();
builder.Services.AddSingleton<MediaWorkScheduler>();
builder.Services.AddSingleton<FileSystemService>();
builder.Services.AddSingleton<ThumbnailService>();
builder.Services.AddSingleton<MediaMetaService>();
builder.Services.AddSingleton<WsHandler>();
if (mdnsEnabled)
    builder.Services.AddHostedService<MdnsService>();

var app = builder.Build();
mtlsLogger = app.Logger;

if (dotEnvFile is not null) app.Logger.LogInformation("Loaded environment from {File}", dotEnvFile);

var guard = app.Services.GetRequiredService<PathGuard>();
var scheduler = app.Services.GetRequiredService<MediaWorkScheduler>();
var fsSvc = app.Services.GetRequiredService<FileSystemService>();
app.Logger.LogInformation(
    guard.FullAccess
        ? "Access mode: FULL ACCESS (dev flag set) — every local drive is browsable."
        : guard.Roots.Count > 0
            ? "Access mode: restricted to roots: {Roots}"
            : "Access mode: NOT CONFIGURED — all requests will fail. " + PathGuard.SetupHint,
    string.Join("; ", guard.Roots));
app.Logger.LogInformation(
    "Workers: thumbs={ThumbThreads}, meta={MetaThreads} | Flatten cap: {MaxFlat}",
    scheduler.ThumbThreadsSpec,
    scheduler.MetaThreadsSpec,
    fsSvc.MaxFlatEntries == 0 ? "unlimited (0)" : $"{fsSvc.MaxFlatEntries:N0}");

if (tls is not null)
{
    var lanIps = tls.SanEntries
        .Where(s => s.StartsWith("IP:", StringComparison.Ordinal) && s is not "IP:127.0.0.1" and not "IP:::1")
        .Select(s => s[3..])
        .ToArray();

    app.Logger.LogInformation("HTTPS-only transport enabled (TLS 1.2/1.3) on port {HttpsPort} | mTLS client cert: {Mtls}",
        httpsPort, requireClientCert ? "REQUIRED" : "off");
    if (requireClientCert)
    {
        var activeClients = LocalTlsService.LoadClientRegistry(tls.CertDir)
            .Count(c => !LocalTlsService.LoadRevokedSerials(tls.CertDir).Contains(c.Serial));
        if (activeClients == 0)
        {
            app.Logger.LogWarning(
                "mTLS is ENABLED but 0 client certificates have been issued! Issue one with: " +
                "WebGallery --issue-client \"My-PC\" --password \"pin\" (or server\\scripts\\manage-client-cert.ps1)");
        }
        else
        {
            app.Logger.LogInformation("mTLS active client certificates: {Count} (revoked.txt checked live)", activeClients);
        }
    }
    app.Logger.LogInformation("Open gallery: https://localhost:{HttpsPort}{Mdns}{Lan}",
        httpsPort,
        mdnsEnabled ? $"  |  mDNS: https://{mdnsHost}:{httpsPort}" : "",
        bindAll && lanIps.Length > 0 ? $"  |  LAN: https://{lanIps[0]}:{httpsPort}" : "");
    if (httpPort > 0 && tls.PublicCaPemPath is not null)
    {
        app.Logger.LogInformation("Device CA setup page: http://localhost:{HttpPort}/setup-https{Mdns}{Lan}",
            httpPort,
            mdnsEnabled ? $"  |  mDNS: http://{mdnsHost}:{httpPort}/setup-https" : "",
            bindAll && lanIps.Length > 0 ? $"  |  LAN: http://{lanIps[0]}:{httpPort}/setup-https" : "");
        app.Logger.LogInformation("Local Root CA file: {CaPath} (SHA-256: {Fp})",
            tls.PublicCaPemPath, tls.CaFingerprintSha256 ?? "custom");
    }
}

// Security headers + strict HTTPS-only enforcement for all app & media endpoints
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";

    if (httpsEnabled && ctx.Request.IsHttps)
    {
        ctx.Response.Headers["Strict-Transport-Security"] = "max-age=31536000";
        if (requireClientCert)
        {
            var reqPath = ctx.Request.Path.Value ?? "/";
            var isPublicBrandingAsset =
                reqPath.Equals("/manifest.webmanifest", StringComparison.OrdinalIgnoreCase) ||
                reqPath.Equals("/icons/icon-192.png", StringComparison.OrdinalIgnoreCase) ||
                reqPath.Equals("/icons/icon-512.png", StringComparison.OrdinalIgnoreCase) ||
                reqPath.Equals("/icons/icon-maskable-512.png", StringComparison.OrdinalIgnoreCase) ||
                reqPath.Equals("/icons/apple-touch-icon.png", StringComparison.OrdinalIgnoreCase);

            if (!isPublicBrandingAsset)
            {
                var clientCert = ctx.Connection.ClientCertificate;
                // Kestrel's TLS handshake already verified chain/CA/EKU; here we do an O(1) cached
                // expiry + live-revocation check so thumbnail bursts never serialize on CryptoAPI.
                if (clientCert is null || !LocalTlsService.IsClientCertificateActiveFast(clientCert, tls!.CertDir))
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await ctx.Response.WriteAsync("A valid client certificate signed by the local Root CA is required.");
                    return;
                }
            }
        }
    }

    if (httpsEnabled && !ctx.Request.IsHttps)
    {
        var path = ctx.Request.Path.Value ?? "/";

        // Allow ONLY public CA certificate download & setup guide on the optional HTTP onboarding port
        if (path.Equals("/ca.crt", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/setup-https", StringComparison.OrdinalIgnoreCase))
        {
            await next();
            return;
        }

        // Hard-refuse all data-plane & control-plane calls over plain HTTP (zero unencrypted media transfer)
        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/ws", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
            ctx.Response.Headers["Upgrade"] = "TLS/1.2, HTTP/1.1";
            await ctx.Response.WriteAsync("HTTPS is required for all media and directory transfers.");
            return;
        }

        // Redirect browser navigation to HTTPS
        var host = ctx.Request.Host.Host;
        var target = $"https://{host}:{httpsPort}{ctx.Request.Path}{ctx.Request.QueryString}";
        ctx.Response.StatusCode = StatusCodes.Status308PermanentRedirect;
        ctx.Response.Headers.Location = target;
        return;
    }

    await next();
});

// Public Local Root CA download (public cert only — private key is never exposed)
app.MapGet("/ca.crt", (HttpContext ctx) =>
{
    if (tls?.PublicCaPemPath is null || !File.Exists(tls.PublicCaPemPath))
        return Results.NotFound("No local Root CA certificate is configured.");

    ctx.Response.Headers.CacheControl = "no-cache";
    return Results.File(
        tls.PublicCaPemPath,
        contentType: "application/x-x509-ca-cert",
        fileDownloadName: "webgallery-ca.crt");
});

// Lightweight one-time device onboarding page for trusting the local Root CA
app.MapGet("/setup-https", (HttpContext ctx) =>
{
    if (tls is null)
        return Results.NotFound("HTTPS mode is disabled.");

    var host = mdnsEnabled ? mdnsHost : ctx.Request.Host.Host;
    var httpsUrl = $"https://{host}:{httpsPort}/";
    var fp = tls.CaFingerprintSha256 ?? "Custom certificate";
    var sans = string.Join(", ", tls.SanEntries.Select(s => s.Replace("DNS:", "").Replace("IP:", "")));

    var html = $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<title>Web Gallery — Trust Local HTTPS CA</title>
<style>
  :root { color-scheme: dark; }
  * { box-sizing: border-box; }
  body { margin: 0; font-family: system-ui, -apple-system, 'Segoe UI', sans-serif; background: #0e0e10; color: #f4f4f5; padding: 20px; line-height: 1.55; }
  .card { max-width: 640px; margin: 0 auto; background: #161619; border: 1px solid #2e2e34; padding: 24px; border-radius: 2px; }
  h1 { margin: 0 0 8px; font-size: 20px; display: flex; align-items: center; gap: 10px; }
  .sq { width: 12px; height: 12px; background: #f25c4e; display: inline-block; }
  p { color: #a1a1aa; margin: 0 0 16px; font-size: 14px; }
  .actions { display: flex; flex-wrap: wrap; gap: 10px; margin: 18px 0; }
  a.btn { display: inline-flex; align-items: center; justify-content: center; min-height: 44px; padding: 0 18px; border-radius: 2px; font-weight: 600; font-size: 14px; text-decoration: none; }
  a.primary { background: #f25c4e; color: #0e0e10; }
  a.secondary { background: #1e1e23; color: #f4f4f5; border: 1px solid #3a3a42; }
  .meta { background: #0e0e10; border: 1px solid #2e2e34; padding: 12px; font-family: ui-monospace, Consolas, monospace; font-size: 12px; overflow-wrap: anywhere; margin: 14px 0; }
  .meta b { color: #a1a1aa; display: block; margin-bottom: 2px; font-weight: 500; }
  h2 { font-size: 14px; margin: 18px 0 6px; color: #f4f4f5; }
  ol { margin: 0; padding-left: 20px; color: #d4d4d8; font-size: 13.5px; }
  li { margin-bottom: 5px; }
  code { font-family: ui-monospace, Consolas, monospace; background: #1e1e23; padding: 1px 5px; border-radius: 2px; font-size: 12px; }
</style>
</head>
<body>
  <main class="card">
    <h1><span class="sq"></span>Web Gallery — Local HTTPS Setup</h1>
    <p>Install this server's private local Root CA once on each device to unlock zero-warning HTTPS, encrypted media streaming, and PWA installation on your LAN.</p>
    <div class="actions">
      <a class="btn primary" href="/ca.crt">1. Download Root CA (webgallery-ca.crt)</a>
      <a class="btn secondary" href="{{System.Net.WebUtility.HtmlEncode(httpsUrl)}}">2. Open HTTPS Gallery</a>
    </div>
    <div class="meta">
      <b>Root CA SHA-256 Fingerprint</b>
      {{System.Net.WebUtility.HtmlEncode(fp)}}
      <br><br>
      <b>Covered Hosts &amp; IPs</b>
      {{System.Net.WebUtility.HtmlEncode(sans)}}
    </div>
    <h2>iPhone / iPad (Safari)</h2>
    <ol>
      <li>Tap <strong>Download Root CA</strong> in Safari and tap <strong>Allow</strong>.</li>
      <li>Open <strong>Settings → Profile Downloaded → Install</strong>.</li>
      <li>Go to <strong>Settings → General → About → Certificate Trust Settings</strong> and enable full trust for <em>Web Gallery Local Root CA</em>.</li>
    </ol>
    <h2>Android (Chrome / Firefox)</h2>
    <ol>
      <li>Tap <strong>Download Root CA</strong>.</li>
      <li>Open <strong>Settings → Security → Encryption &amp; credentials → Install a certificate → CA certificate</strong> and select <code>webgallery-ca.crt</code>.</li>
      <li>For Firefox Android: open <strong>Settings → About Firefox</strong> (tap logo 5× for Secret Settings) and enable <strong>Use third party CA certificates</strong>.</li>
    </ol>
    <h2>Windows PC</h2>
    <ol>
      <li>Run <code>server\scripts\trust-local-ca.ps1</code> (adds the CA to your CurrentUser Trusted Root store — no admin required).</li>
    </ol>
    <h2>Mutual TLS (Client Certificates)</h2>
    <ol>
      <li>Status: <strong>{{(requireClientCert ? "REQUIRED — devices must also install an issued client .p12 certificate" : "Optional (off) — set WEBGALLERY_REQUIRE_CLIENT_CERT=1 after issuing .p12 certs")}}</strong>.</li>
      <li>On the server PC, issue a per-device <code>.p12</code> with <code>server\scripts\manage-client-cert.ps1 -Issue "My-Phone"</code> and import it privately on your device as a User/Client certificate (never served over HTTP).</li>
    </ol>
  </main>
</body>
</html>
""";
    return Results.Content(html, "text/html; charset=utf-8");
});

var contentTypes = new FileExtensionContentTypeProvider();
contentTypes.Mappings[".webmanifest"] = "application/manifest+json";

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = contentTypes,
    // Icons are cacheable (avoids Firefox Android 304 reinstall icon drops); code assets always revalidate.
    OnPrepareResponse = ctx =>
    {
        var reqPath = ctx.Context.Request.Path.Value ?? "";
        if (reqPath.StartsWith("/icons/", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers.CacheControl = "public, max-age=86400";
        }
        else
        {
            ctx.Context.Response.Headers.CacheControl = "no-cache";
        }
        if (ctx.File.Name.Equals("sw.js", StringComparison.OrdinalIgnoreCase))
            ctx.Context.Response.Headers["Service-Worker-Allowed"] = "/";
    },
});
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

// Control plane
app.Map("/ws", async (HttpContext ctx, WsHandler handler) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    using WebSocket socket = await ctx.WebSockets.AcceptWebSocketAsync();
    await handler.RunAsync(socket, ctx.RequestAborted);
});

// Media plane: high-priority streamed, Range-enabled (preempts background thumbnail/meta workers)
app.MapGet("/api/media", async (string? path, PathGuard pathGuard, MediaWorkScheduler work, HttpContext ctx) =>
{
    var full = pathGuard.Resolve(path, out var reason);
    if (full is null) { await Results.Problem(reason, statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(ctx); return; }
    if (!MediaTypes.TryGet(full, out _, out var mime))
    {
        await Results.Problem("File type not allowed.", statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(ctx);
        return;
    }
    if (!File.Exists(full)) { await Results.NotFound().ExecuteAsync(ctx); return; }

    using var lease = work.EnterHighPriorityMedia();
    await Results.File(full, mime, enableRangeProcessing: true).ExecuteAsync(ctx);
});

// Thumbnails via the Windows Shell (Explorer's own thumbnail pipeline)
app.MapGet("/api/thumb", async (string? path, int? size, PathGuard pathGuard, ThumbnailService thumbs,
    HttpContext ctx) =>
{
    var full = pathGuard.Resolve(path, out var reason);
    if (full is null) return Results.Problem(reason, statusCode: StatusCodes.Status403Forbidden);
    if (!MediaTypes.SupportsThumbnail(full))
        return Results.Problem("No thumbnail for this file type.", statusCode: StatusCodes.Status403Forbidden);
    if (!File.Exists(full)) return Results.NotFound();

    try
    {
        var jpeg = await thumbs.GetJpegAsync(full, Math.Clamp(size ?? 256, 32, 1024), ctx.RequestAborted);
        if (jpeg is null) return Results.NotFound();

        ctx.Response.Headers.CacheControl = "private, max-age=3600";
        return Results.File(jpeg, "image/jpeg");
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
    }
});

// Media metadata (duration) from the Shell property system; video/audio only, offloaded to MetaWorker pool
app.MapGet("/api/meta", async (string? path, PathGuard pathGuard, MediaMetaService meta, HttpContext ctx) =>
{
    var full = pathGuard.Resolve(path, out var reason);
    if (full is null) return Results.Problem(reason, statusCode: StatusCodes.Status403Forbidden);
    if (!MediaTypes.TryGet(full, out var kind, out _) || kind == "image")
        return Results.Json(new { duration = (double?)null });
    if (!File.Exists(full)) return Results.NotFound();

    try
    {
        var duration = await meta.GetDurationSecondsAsync(full, ctx.RequestAborted);
        ctx.Response.Headers.CacheControl = "private, max-age=3600";
        return Results.Json(new { duration });
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
    }
});

// Optional named shutdown event for graceful headless stop from the WinUI 3 tray app
var shutdownEventName = Environment.GetEnvironmentVariable("WEBGALLERY_SHUTDOWN_EVENT");
if (!string.IsNullOrWhiteSpace(shutdownEventName))
{
    var waitThread = new Thread(() =>
    {
        try
        {
            using var ev = new EventWaitHandle(false, EventResetMode.ManualReset, shutdownEventName);
            ev.WaitOne();
            app.Lifetime.StopApplication();
        }
        catch { /* ignore on shutdown */ }
    })
    {
        IsBackground = true,
        Name = "WebGallery.ShutdownListener",
    };
    waitThread.Start();
}

app.Run();
return 0;
