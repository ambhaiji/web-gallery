# web-gallery v2 — Design

*Status: approved direction, 2026-07-12. Supersedes both the vanilla-JS app (`main`) and the Node/React app (`beta-server-media-gallery`).*

## Goal

A remote media gallery: an ASP.NET Core server runs on the machine that owns the media; any browser on localhost or the Tailscale network browses that machine's directory tree by typing a path, views thumbnails in a virtualized grid, and streams images/video/audio — without the tab ever accumulating unbounded memory.

## Decisions (from requirements review)

| # | Decision |
|---|----------|
| 1 | Remote browsing via server-side paths typed into a text input (plus clickable breadcrumbs/tiles). Replaces the File System Access API select-folder flow. |
| 2 | **Hybrid transport:** WebSocket for the control plane (listings, drives, errors); plain HTTP with Range requests for media bytes and thumbnails. |
| 3 | Thumbnails come from the **Windows Shell thumbnail API** (`IShellItemImageFactory::GetImage`) — Explorer's own cache, generated on miss. No parsing of `thumbcache_*.db`. |
| 4 | **No pagination.** Client keeps the full listing as lightweight metadata and virtualizes rendering: only viewport-adjacent cells exist in the DOM; scrolled-away cells are destroyed and re-fetched on scroll-back (re-streaming accepted). No `URL.createObjectURL` anywhere — the v1 leak class is eliminated by construction. |
| 5 | Server is **C# / ASP.NET Core** (minimal APIs), single process also serving the static client from `wwwroot` — same origin, so no CORS surface at all. |

## Architecture

```
┌────────────────────────── Browser ──────────────────────────┐
│  index.html + vanilla JS (no build step)                     │
│  ├─ ws.js        WebSocket client, req/resp by id, reconnect │
│  ├─ grid.js      windowed virtual grid (fixed cell size)     │
│  ├─ lightbox.js  fullscreen viewer, strict media cleanup     │
│  └─ app.js       path bar, breadcrumbs, search/sort, theme   │
└──────┬────────────────────────────────┬─────────────────────┘
       │ WS /ws  (JSON control plane)   │ HTTP GET (media plane)
       ▼                                ▼
┌─────────────────────── ASP.NET Core (Kestrel) ──────────────┐
│  Program.cs (minimal APIs)                                   │
│  ├─ /ws               WebSocket: drives | list               │
│  ├─ /api/media?path=  Results.File(..., rangeProcessing) ────┼─► streams, never buffers whole file
│  ├─ /api/thumb?path=&size=  ThumbnailService ────────────────┼─► Shell API → JPEG bytes
│  ├─ /  static files from wwwroot                             │
│  ├─ PathGuard   full-access flag OR roots allowlist          │
│  └─ FileSystemService   listing, drive enumeration           │
└──────────────────────────────────────────────────────────────┘
```

## Server

- **TFM:** `net10.0-windows` (Windows-only by design — the thumbnail source is the Windows Shell).
- **Endpoints**
  - `GET /ws` — WebSocket. Request/response JSON, correlated by client-chosen `id`:
    - `{id, op:"drives"}` → `{id, ok:true, entries:[…]}` — in restricted mode returns the configured roots instead of drives.
    - `{id, op:"list", path}` → `{id, ok:true, path, parent, entries:[{name, path, dir, size, mtime, kind}]}` where `kind ∈ dir|image|video|audio`. Listings are filtered to directories + whitelisted media extensions.
    - Any failure → `{id, ok:false, error}`.
  - `GET /api/media?path=` — validates via PathGuard + extension whitelist, then `Results.File(path, mime, enableRangeProcessing: true)`. Range support is what makes `<video>` seeking and browser caching work; Kestrel streams from disk, so server memory stays flat regardless of file size.
  - `GET /api/thumb?path=&size=256` — validates, then `IShellItemImageFactory.GetImage` → HBITMAP → JPEG. `Cache-Control` set so the browser re-uses thumbs across scroll-backs. On extraction failure returns 404 and the client renders a type icon.
- **Thumbnails:** `SHCreateItemFromParsingName` + `IShellItemImageFactory` COM interop, flag `SIIGBF_BIGGERSIZEOK`. Explorer's cache is hit when warm and populated when cold — including video frames. HBITMAPs are released with `DeleteObject`; conversion via `System.Drawing.Common` (fine: TFM is Windows-only).
- **Memory:** no server-side caches of media bytes. Media is streamed; thumbnails are generated per request and handed to the response (the Shell/Explorer cache is the persistent cache layer).

## Security model

Two modes, chosen at startup:

| | Full access (dev) | Restricted (default) |
|---|---|---|
| Enable | `WEBGALLERY_FULL_ACCESS=1` | default when flag unset |
| Browsable paths | any local path; `drives` lists real drives | only under `WEBGALLERY_ROOTS` (`;`-separated); `drives` returns the roots |
| Path check | `Path.GetFullPath` only | canonicalize, then prefix-match against a root with separator guard (blocks `..` and `D:\PhotosEvil` bypasses) |

Always, in both modes: extension whitelist on `/api/media` and `/api/thumb`; listings never include non-media files; no write/delete endpoints exist. Binding defaults to `http://localhost:5210`; set `ASPNETCORE_URLS=http://0.0.0.0:5210` to expose on the Tailscale interface (Tailscale's own ACLs are the network boundary — this app does no authentication in v2).

If neither the flag nor roots are configured, the server starts but every request fails with a message explaining how to configure access — fail closed.

## Client

- **Virtual grid:** uniform fixed-size cells (uniform, not masonry — masonry defeats O(1) scroll math). Container gets `height = rows × rowHeight`; only rows intersecting `viewport ± buffer` are materialized as absolutely-positioned cells. On scroll (rAF-throttled) the window is recomputed; departing cells are removed from the DOM, which releases their decoded images. Thumbnails are plain `<img src="/api/thumb?…">` — the browser HTTP cache makes scroll-back cheap, the server makes cache-miss re-fetch correct. Handles 100k+ entries: metadata is ~100 bytes/entry.
- **Lightbox:** full-res via `/api/media`. On navigate/close: `video.pause()`, clear `src`, `video.load()` to force buffer release. Keyboard: ←/→/Esc.
- **Navigation:** path text input (the primary requirement), clickable breadcrumb segments, folder tiles, drive/root buttons. Search box filters the current listing client-side (debounced); sort by name/size/date.
- **WS resilience:** auto-reconnect with capped backoff; in-flight requests rejected on drop and the UI shows a reconnect banner.
- **Theme:** dark/light toggle persisted in `localStorage` (carried over from v1).

## Repo layout after this change

```
server/               ASP.NET Core app (WebGallery.csproj, Program.cs, Services/)
server/wwwroot/       the client (index.html, css/, js/)
DESIGN.md             this document
analysis-report.md    project analysis (docs/analysis-report branch, merged here)
```

The v1 root app (`index.html`, `js/`, `css/`) is removed on this branch — `main` still has it until v2 is merged.

## Out of scope for v2 (deliberate)

Authentication (Tailscale is the boundary), recursive search, upload/delete/rename, transcoding (files play at native codec; browsers that can't decode a codec show the native error), non-Windows servers.
