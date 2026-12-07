using System.Net.WebSockets;
using Microsoft.AspNetCore.StaticFiles;
using WebGallery.Services;

var dotEnvFile = DotEnv.Load(); // before the builder so env-based config sees .env values

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "http://localhost:5210");

builder.Services.AddSingleton<PathGuard>();
builder.Services.AddSingleton<FileSystemService>();
builder.Services.AddSingleton<ThumbnailService>();
builder.Services.AddSingleton<MediaMetaService>();
builder.Services.AddSingleton<WsHandler>();

var app = builder.Build();

if (dotEnvFile is not null) app.Logger.LogInformation("Loaded environment from {File}", dotEnvFile);

var guard = app.Services.GetRequiredService<PathGuard>();
app.Logger.LogInformation(
    guard.FullAccess
        ? "Access mode: FULL ACCESS (dev flag set) — every local drive is browsable."
        : guard.Roots.Count > 0
            ? "Access mode: restricted to roots: {Roots}"
            : "Access mode: NOT CONFIGURED — all requests will fail. " + PathGuard.SetupHint,
    string.Join("; ", guard.Roots));

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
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

// Media plane: streamed, Range-enabled (video seeking, browser caching)
app.MapGet("/api/media", (string? path, PathGuard pathGuard) =>
{
    var full = pathGuard.Resolve(path, out var reason);
    if (full is null) return Results.Problem(reason, statusCode: StatusCodes.Status403Forbidden);
    if (!MediaTypes.TryGet(full, out _, out var mime))
        return Results.Problem("File type not allowed.", statusCode: StatusCodes.Status403Forbidden);
    if (!File.Exists(full)) return Results.NotFound();

    return Results.File(full, mime, enableRangeProcessing: true);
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

    var jpeg = await thumbs.GetJpegAsync(full, Math.Clamp(size ?? 256, 32, 1024), ctx.RequestAborted);
    if (jpeg is null) return Results.NotFound();

    ctx.Response.Headers.CacheControl = "private, max-age=3600";
    return Results.File(jpeg, "image/jpeg");
});

// Media metadata (duration) from the Shell property system; video/audio only
app.MapGet("/api/meta", (string? path, PathGuard pathGuard, MediaMetaService meta, HttpContext ctx) =>
{
    var full = pathGuard.Resolve(path, out var reason);
    if (full is null) return Results.Problem(reason, statusCode: StatusCodes.Status403Forbidden);
    if (!MediaTypes.TryGet(full, out var kind, out _) || kind == "image")
        return Results.Json(new { duration = (double?)null });
    if (!File.Exists(full)) return Results.NotFound();

    ctx.Response.Headers.CacheControl = "private, max-age=3600";
    return Results.Json(new { duration = meta.GetDurationSeconds(full) });
});

app.Run();
