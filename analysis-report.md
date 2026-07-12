# web-gallery — Project Analysis Report

*Date: 2026-07-12 · Analyzed at commit `c8b1a9a` (main)*

## TL;DR

This repo contains **two completely different applications** that share nothing but a name:

- **Old lineage (May–Jun 2025):** a React + Express + TypeScript client/server gallery, most mature on `beta-server-media-gallery`, untouched for ~13 months.
- **New lineage (Nov 2025):** a from-scratch vanilla-JS rewrite on `main`, with a `performance-branch` on top whose optimization is largely broken.

The two histories are disconnected — the November "Initial commit" did not branch from the old work.

## Branch map

```
Old lineage (TypeScript app, May 27 – Jun 12, 2025)
4448deb → 29a516d → 0a113e0 ─┬─ legacy-default, feat/media-gallery-app  (same commit)
                             └→ 05fdba0  server-media-gallery
                                 └→ 4 commits → a26dd8c  beta-server-media-gallery (tip)

New lineage (vanilla JS rewrite, Nov 20, 2025)
3b375bf → c8b1a9a ─┬─ main
                   └→ 901be37  performance-branch
```

## Branch-by-branch

### `main` (current default)

"Local Media Browser": ~870 lines of vanilla HTML/CSS/JS. No build step, no dependencies, no tests. Uses the browser's **File System Access API** (Chrome/Edge only), so it needs no backend — served with any static file server.

- **Features:** masonry grid, dark mode, search, sort, lightbox with keyboard nav, drag-and-drop folder open.
- **Code quality:** clean and modular (`js/app.js`, `js/ui.js`, `js/utils.js`).
- **Known defect:** `ui.js` calls `URL.createObjectURL()` in four places and never revokes a single URL — the memory leak flagged in `TODO.md` is real and is why the page crashes on large directories.
- `TODO.md` is large and aspirational; essentially nothing is checked off.

### `performance-branch` (main + 1 commit)

Commit message claims "indexing to reduce memory usage" — **the commit does not deliver what it claims:**

- A comment says files are "now stored as lightweight metadata," but the code still stores full `File` objects (a second comment in the same diff admits this).
- Pagination uses `result.slice(0, this.pageSize)`, but `pageSize` is never defined, so `slice(0, undefined)` returns the whole array — pagination silently does nothing.
- The only effective change is lowering `MAX_FILES` from 1000 → 200: a feature regression, not an optimization.
- Mixed indentation (tabs in the new code, spaces elsewhere).

**Verdict: do not merge as-is.**

### `beta-server-media-gallery` (tip of the old lineage)

The most feature-complete thing in the repo: React 18 + Express + TypeScript, webpack, ~40 files, real Jest test coverage for most components and the server.

- **Features:** server-side filesystem browsing with Windows drive support, sharp-generated cached thumbnails, audio support, grid/list toggle, Fuse.js search, single-playback enforcement, theme toggle.
- **Security issue:** the Express API (`/api/list`, `/api/file`, `/api/thumbnail`) accepts arbitrary absolute paths with **no root-directory restriction** and CORS open to all origins — anyone on the LAN can read any media file on any drive. `/api/thumbnail` doesn't even enforce the extension whitelist.
- **Bug:** thumbnail cache keys use only the file's basename, so same-named files in different folders collide and show the wrong thumbnail.

### `server-media-gallery`, `legacy-default`, `feat/media-gallery-app`

Intermediate snapshots of the old lineage, all fully contained in `beta-server-media-gallery`'s history. `legacy-default` and `feat/media-gallery-app` point at the identical commit; `legacy-default` looks like a default-branch-rename artifact. **No unique value — history markers only.**

## State of the project

The November rewrite reads as a deliberate reset: the TS app's complexity (webpack, Express, pnpm, tests) was traded for a zero-dependency, browser-only tool — at the cost of Firefox/Safari support, audio files, true directory navigation, and thumbnails. The active codebase is vanilla `main`, and its headline problem is the unbounded object-URL memory leak that crashes the tab on large media sets.

## Recommendations

Status legend: ⬜ open · 🔶 superseded by the v2 direction below · ✅ done

- 🔶 **R1 — Fix or discard `performance-branch`.** As-is it only regresses the file cap. *Superseded: the v2 direction (server-based streaming + client virtualization) replaces this branch's approach entirely; recommend deleting the branch.*
- ⬜ **R2 — Fix the object-URL leak on `main`.** Revoke every `createObjectURL` when the element leaves the DOM / lightbox closes. Still worth doing even if v2 lands, as `main` is the working app until then.
- ⬜ **R3 — Prune dead branches.** Delete `legacy-default`, `feat/media-gallery-app`, and `server-media-gallery` (all reachable from `beta-server-media-gallery`). Tag `beta-server-media-gallery`'s tip (e.g. `archive/ts-app`) and delete the branch too if the TS app is officially dead — or keep it as the starting point for v2 (see below).
- ✅ **R4 — If reviving the server version: lock the API to a configured root directory** and tighten CORS before anything else. *Done in v2 (`server/Services/PathGuard.cs`): roots allowlist with canonicalization, fail-closed default, `WEBGALLERY_FULL_ACCESS` dev override; client is served same-origin so there is no CORS surface at all.*
- ✅ **R5 — Fix the thumbnail cache-key collision** (key by full path hash, not basename) in any server implementation. *Moot in v2: the app keeps no thumbnail store — the Windows Shell cache (keyed by the Shell itself) is the only cache layer.*

## v2 direction (owner requirements, reviewed 2026-07-12)

1. **Remote viewing via a server-path text input** (replacing the local select-folder flow) — sensible; requires returning to a client/server architecture. The File System Access API approach on `main` cannot do remote viewing.
2. **WebSocket transport** — use for directory listings, search, and events; serve actual media bytes over HTTP with Range requests (browser `<video>`/`<img>` need this for seeking and caching).
3. **Windows thumbnails** — do not parse `thumbcache_*.db` directly (undocumented, per-user, incomplete); use the Windows Shell thumbnail API (`IShellItemImageFactory`), which returns Explorer's own cached thumbnails and generates missing ones. Easiest from C#.
4. **Memory management without pagination** — solve client-side with virtualized (windowed) rendering: only materialize thumbnails near the viewport, release object URLs/DOM nodes as they scroll away, re-request from the server on scroll-back. Re-streaming accepted as a trade-off.
5. **Optional rewrite in Go or C#** — if requirement 3 stands, C# (ASP.NET Core) is the practical choice because the Shell thumbnail API is native to .NET/COM; Go would need fragile COM interop.
