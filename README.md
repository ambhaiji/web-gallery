# Web Gallery v2

Remote media gallery for Windows: an ASP.NET Core server runs on the machine that owns the media; any browser on localhost or your Tailscale network types a server path and browses that machine's images, video, and audio.

See [DESIGN.md](DESIGN.md) for the architecture and [analysis-report.md](analysis-report.md) for how the project got here.

## Highlights

- **Remote browsing** — type a server-side path (e.g. `D:\Photos`), or click drives/roots and breadcrumbs.
- **Hybrid transport** — WebSocket control plane for listings; HTTP with Range requests for media, so video seeking and browser caching just work.
- **Explorer's thumbnails** — served via the Windows Shell thumbnail API (`IShellItemImageFactory`), including video frames. No separate thumbnail store.
- **No pagination, no crashes** — the client virtualizes the grid: only viewport-adjacent cells exist in the DOM, and nothing uses `URL.createObjectURL`, so memory stays flat on huge folders.
- Search, sort, lightbox with keyboard nav, dark/light theme.

## Running

Requires the .NET 10 SDK, Windows.

```powershell
cd server

# Dev / personal use: everything browsable (localhost or behind Tailscale only!)
$env:WEBGALLERY_FULL_ACCESS = "1"
dotnet run

# Or restricted mode: allowlist specific directories
$env:WEBGALLERY_ROOTS = "D:\Photos;E:\Media"
dotnet run
```

Open http://localhost:5210. To reach it over Tailscale, also set:

```powershell
$env:ASPNETCORE_URLS = "http://0.0.0.0:5210"
```

Instead of setting variables each time, copy [server/.env.example](server/.env.example)
to `server/.env` and uncomment what you need — it documents every flag. `.env` is
gitignored; real environment variables always take precedence over it.

## Security model

- If neither `WEBGALLERY_FULL_ACCESS` nor `WEBGALLERY_ROOTS` is set, the server fails closed — every request returns a setup hint.
- In restricted mode, paths are canonicalized and prefix-checked against the roots (`..` tricks and `D:\PhotosEvil`-style bypasses are blocked).
- Media and thumbnail endpoints only serve whitelisted media extensions; there are no write/delete endpoints.
- The app has no authentication — the network boundary (localhost / Tailscale ACLs) is the access control. Do not expose it to the open internet.

## License

MIT
