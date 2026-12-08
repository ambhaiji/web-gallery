# Web Gallery v2

Remote media gallery PWA for Windows: an ASP.NET Core server runs on the machine that owns your media; any browser on localhost or your LAN/Tailscale network browses directories, flattens nested folders, views thumbnails in a virtualized grid or index list, and streams images, video, and audio over HTTPS.

See [DESIGN.md](DESIGN.md) for architecture, [SECURITY-ARCHITECTURE.md](SECURITY-ARCHITECTURE.md) for HTTPS & future Passkey plans, and [analysis-report.md](analysis-report.md) for project history.

## Highlights

- **HTTPS-only Private Local Root CA + mDNS (`webgallery.local`)** — built-in native .NET 10 local Root CA (`server/certs/webgallery-ca.crt`) with 365-day SAN leaf certificates and zero-dependency RFC 6762/6763 mDNS responder so `https://webgallery.local:5211` resolves automatically across Windows, macOS, iOS, and Android. Zero media or directory data travels over plain HTTP.
- **Installable PWA** — app-shell Service Worker (bypasses `/api/*` and `/ws` so HTTP Range seeking stays native), WCAG 2.2 AA accessibility, dark-first / system-theme Swiss Archival UI, 2-row desktop / 4-row mobile layout.
- **Recursive Flatten** — toggle **Flatten** (`F`) to display all media across all nested subfolders in one virtualized view, with subfolder-aware filtering and Lightbox **Open containing folder** jump.
- **Touch & Desktop Lightbox** — swipe navigation, swipe-down dismiss, pinch/double-tap zoom on mobile, cursor-anchored scroll-to-zoom + touch-like drag panning on desktop, strict media buffer teardown.
- **Explorer thumbnails + EXIF fallback + Priority Threading** — Windows Shell (`IShellItemImageFactory` STA `THUMBNAILONLY`) + EXIF-orientation-aware bicubic fallback running on a configurable `BelowNormal` LIFO STA pool (`WEBGALLERY_THUMB_THREADS` / `WEBGALLERY_META_THREADS`: `auto` or numeric), preempted immediately whenever you open a photo or video in the Lightbox.

## Running (HTTPS-Only Default)

Requires the .NET 10 SDK on Windows.

```powershell
cd server

# Allowlist specific directories and listen on your LAN
$env:WEBGALLERY_ROOTS = "D:\Photos;E:\Media"
$env:WEBGALLERY_BIND = "0.0.0.0"
dotnet run
```

1. **First-time device trust (once per device — eliminates "Accept the Risk"):**
   - **Windows PC:** run `.\scripts\trust-local-ca.ps1` (imports `server\certs\webgallery-ca.crt` into `CurrentUser\Root`, no admin required).
   - **Phone (iOS / Android):** open `http://webgallery.local:5210/setup-https` (or `http://<your-pc-ip>:5210/setup-https`), tap **Download Root CA**, and trust it in Settings (step-by-step guide is right on the page).
2. **Open the HTTPS gallery:** `https://webgallery.local:5211` (or `https://localhost:5211` / `https://<your-pc-ip>:5211`).
3. *(Optional)* Once your devices trust the Root CA, set `WEBGALLERY_HTTP_PORT=0` to disable the plain HTTP onboarding port completely.

Copy [server/.env.example](server/.env.example) to `server/.env` to persist your settings (gitignored).

## Security Model

- **Fail-closed paths:** If neither `WEBGALLERY_FULL_ACCESS` nor `WEBGALLERY_ROOTS` is set, every request fails with a setup hint. Restricted mode canonicalizes paths with separator guards.
- **HTTPS-only transfer + optional Mutual TLS (mTLS):** Plain HTTP refuses `/api/*` and `/ws` with `426 Upgrade Required`, redirects browser navigation with `308` to HTTPS, and HTTPS responses enforce HSTS (`max-age=31536000`). Enable `WEBGALLERY_REQUIRE_CLIENT_CERT=1` after issuing per-device `.p12` certificates (`server\scripts\manage-client-cert.ps1 -Issue "My-Phone"`) to cryptographically reject any unauthenticated device at the TLS handshake layer; revoke lost devices live via `-Revoke`. Private CA keys and client `.p12` files (`server/certs/`) are gitignored and never served over HTTP.
- **Read-only media whitelist:** Only whitelisted image/video/audio extensions are listed or streamed; no write/delete endpoints exist.

## License

MIT
