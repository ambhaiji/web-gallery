using System.Net;
using System.Net.WebSockets;
using System.Security.Authentication;
using Microsoft.AspNetCore.StaticFiles;
using WebGallery.Services;

var dotEnvFile = DotEnv.Load(); // before the builder so env-based config sees .env values

var builder = WebApplication.CreateBuilder(args);

var httpsFlag = Environment.GetEnvironmentVariable("WEBGALLERY_HTTPS");
var httpsEnabled = httpsFlag is null ||
                   (!httpsFlag.Equals("0") && !httpsFlag.Equals("false", StringComparison.OrdinalIgnoreCase));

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

if (httpsEnabled)
{
    tls = LocalTlsService.LoadOrCreate(builder.Configuration, builder.Environment.ContentRootPath);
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

    app.Logger.LogInformation("HTTPS-only transport enabled (TLS 1.2/1.3) on port {HttpsPort}", httpsPort);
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
    // Tiny first-party files: always revalidate (ETag/304) so UI updates land immediately.
    OnPrepareResponse = ctx =>
    {
        ctx.Context.Response.Headers.CacheControl = "no-cache";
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

app.Run();
