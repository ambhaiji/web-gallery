# Web Gallery — HTTPS & Local-Only Passkey Architecture

*Next-phase security blueprint for `Web Gallery v2` (ASP.NET Core `.NET 10` + PWA).*

---

## 1. Why an HTTPS Certificate Cannot Be Bundled Inside a PWA

Browsers forbid web apps and PWAs from shipping, pinning, or trusting their own TLS certificates:

1. **TLS precedes the app:** The browser verifies the server certificate during the TLS handshake *before* downloading `index.html`, `manifest.webmanifest`, or `sw.js`.
2. **Trust store boundary:** Installed PWAs still execute inside the browser sandbox and cannot modify the OS/browser Root CA store.
3. **Secure Context requirement:** Both **Service Workers (PWA installability)** and **WebAuthn (Passkeys)** require a trusted Secure Context. Clicking *"Accept the Risk and Continue"* on an untrusted self-signed certificate breaks Service Worker registration in Chrome, Firefox, and Safari and blocks Passkeys on most devices.

> **Localhost exception:** `http://localhost:5210` is treated by all major browsers as a Secure Context automatically — PWA install, Service Workers, and Passkeys all work on `localhost` today without TLS setup. The TLS options below apply when accessing the server from other devices over LAN or Tailscale.

---

## 2. Three Ways to Get Zero-Warning HTTPS on LAN

### Option A — Tailscale HTTPS (`*.ts.net`) *(Zero client cert installs)*

Best if you already use Tailscale (matches [DESIGN.md](DESIGN.md)). Tailscale automatically provisions **publicly trusted Let's Encrypt certificates** for `<machine>.<tailnet>.ts.net`.

- **Simplest setup (reverse proxy on loopback):**
  1. Enable MagicDNS and HTTPS Certificates in the Tailscale Admin Console.
  2. Keep Kestrel bound safely to loopback (`http://localhost:5210`).
  3. Run:
     ```powershell
     tailscale serve --bg http://localhost:5210
     ```
  4. Open `https://<machine>.<tailnet>.ts.net` on Windows, macOS, iOS, or Android.
- **Direct Kestrel TLS alternative:** Run `tailscale cert <machine>.<tailnet>.ts.net` to obtain PEM files and configure Kestrel's `UseHttps` directly.
- **Pros:** Zero manual cert installs on any phone or laptop; works on LAN and remotely; `.ts.net` is on the Public Suffix List so synced Passkeys (iCloud Keychain / Google Password Manager / 1Password) work cleanly.

### Option B — Your Own Domain + DNS-01 Let's Encrypt Pointing to a Private LAN IP *(Pure LAN, zero client cert installs)*

Works entirely on your local LAN **without Tailscale** and **without opening any router ports** to the internet.

1. Own a domain (e.g., `yourdomain.com`) hosted on a DNS provider with an API (Cloudflare, deSEC, DuckDNS, Route53, etc.).
2. Create an `A` record pointing `gallery.yourdomain.com` → your Windows host's static private LAN IP (e.g., `192.168.1.50`). This record resolves on your LAN while remaining unreachable from the public internet.
3. Use an ACME client on Windows (**Caddy**, **win-acme**, or **Certify The Web**) configured for the **DNS-01 challenge** to automatically issue and renew a real Let's Encrypt certificate (PFX or PEM).
4. Either put Caddy in front of Kestrel (`reverse_proxy localhost:5210`) or point Kestrel directly at the auto-renewed PFX:
   ```powershell
   $env:ASPNETCORE_URLS = "https://0.0.0.0:5211"
   $env:ASPNETCORE_Kestrel__Certificates__Default__Path = "C:\certs\gallery.pfx"
   $env:ASPNETCORE_Kestrel__Certificates__Default__Password = "..."
   ```
- **Pros:** Publicly trusted by Chrome, Firefox, and Safari on every device with zero cert installation; pure LAN traffic; real registrable domain for seamless synced Passkeys.

### Option C — Private Local Root CA (`mkcert`) *(100% offline / air-gapped LAN)*

No domain purchase, no Tailscale, and no internet access required.

1. Install [`mkcert`](https://github.com/FiloSottile/mkcert) on the Windows server and initialize a local Root CA:
   ```powershell
   mkcert -install
   mkcert -pkcs12 -p12-file server\certs\gallery.p12 gallery.local localhost 127.0.0.1 192.168.1.50
   ```
2. Configure Kestrel to load `gallery.p12` over HTTPS (and enable HSTS/HTTPS redirect).
3. Install the generated `rootCA.pem` (`mkcert -CAROOT`) **once** onto each client device:
   - **Windows / macOS:** Import into Trusted Root Certification Authorities / System Keychain (Always Trust).
   - **iOS / iPadOS:** AirDrop or serve `rootCA.pem` → Install Profile in Settings → **Settings → General → About → Certificate Trust Settings → Enable Full Trust**. *(Note: Apple enforces ≤398-day validity on leaf certs; `mkcert` respects this or regenerate annually.)*
   - **Android:** Settings → Security → Encryption & credentials → Install a certificate → CA certificate.
- **Caveat for Passkeys:** Always access via the hostname (`https://gallery.local:5211`), **never** the raw IP (`https://192.168.1.50:5211`), because WebAuthn forbids raw IP addresses as `rpId`. Some cloud-synced passkey managers also prefer a public-suffix domain (Options A/B) over `.local`.

---

## 3. Local-Only Passkey (WebAuthn / FIDO2) Architecture

Passkeys work **100% locally** with zero cloud identity provider: cryptographic challenge signing happens directly between your device's authenticator (Windows Hello, Face ID, Touch ID, Android Biometrics, YubiKey) and your local ASP.NET Core server.

### Core Rules & Design

1. **Relying Party ID (`rpId`)**
   - Must be `localhost` or a valid domain name (`<host>.<tailnet>.ts.net`, `gallery.yourdomain.com`, or `gallery.local`). Raw IP addresses throw `SecurityError` in all browsers.
   - Configured via `WEBGALLERY_RP_ID` and `WEBGALLERY_ORIGIN` (e.g., `https://gallery.yourdomain.com`).
2. **Server Library & Local Storage**
   - Add NuGet package `Fido2.AspNet` (`Fido2NetLib`) to `server/WebGallery.csproj`.
   - Persist registered credentials (Credential ID, COSE Public Key, Sign Counter, AAGUID, Friendly Device Name, CreatedAt) in an encrypted or file-permissioned local store (`server/data/passkeys.json` or SQLite).
3. **HTTPS-Only Enforcement**
   - When `WEBGALLERY_REQUIRE_HTTPS=1` (or when auth is enabled on non-localhost):
     - Enable `app.UseHttpsRedirection()` + `Strict-Transport-Security` header (`max-age=31536000`).
     - Set auth cookies with `HttpOnly = true`, `SecurePolicy = CookieSecurePolicy.Always`, `SameSite = SameSiteMode.Strict`.
     - Upgrade WebSocket connections strictly over `wss://` (already handled automatically by `ws.js` when served over `https://`).

### Enrollment (Bootstrap) Flow

To prevent anyone else on the LAN from claiming an uninitialized server:

1. **Zero credentials enrolled:** On startup, the server generates a cryptographically random one-time **Bootstrap Code** (32 bytes base64url) and logs a single-use enrollment URL to the Windows console (or restricts initial registration strictly to `127.0.0.1` / `::1`).
2. **Register Passkey #1:** The owner opens the enrollment link, taps **Register Passkey**, and confirms with Windows Hello / Face ID / Touch ID. The bootstrap token is immediately invalidated.
3. **Adding more devices:** Authenticated sessions can generate a short-lived (5-minute) single-use **Device Invite Code / QR Code** (`POST /auth/invite`) to enroll a phone, tablet, or hardware security key.

### Endpoints & Media Stream Protection

| Endpoint | Auth Required | Purpose |
|---|---|---|
| `GET /` and static app shell | Public (shell only) | Serves minimal lock-screen UI when unauthenticated; never exposes file paths or listings |
| `GET /auth/status` | Public | Returns `{ authenticated, enrolledCount, rpId }` |
| `POST /auth/register/options` & `/verify` | Bootstrap token or Invite token | Creates WebAuthn attestation challenge & stores verified passkey |
| `POST /auth/login/options` & `/verify` | Public | Creates WebAuthn assertion challenge, verifies signature + counter, issues signed `HttpOnly; Secure; SameSite=Strict` session cookie |
| `POST /auth/logout` | Authenticated | Clears session cookie |
| `GET /ws` | **Authenticated** (`401` before WS upgrade) | Directory listings & drive enumeration |
| `GET /api/media`, `/api/thumb`, `/api/meta` | **Authenticated** (cookie OR signed token) | Streams media with HTTP Range support; browser sends same-origin cookie automatically on `<img>`, `<video>`, `<audio>`, and `fetch` |

### Preserving "Copy Media Link" for External Players (VLC / mpv)

Once cookie authentication is active, pasting a raw `/api/media?path=...` URL into VLC or mpv will return `401 Unauthorized` because external players don't share the browser's cookie jar.

**Solution:** Add `POST /api/media-link` (authenticated) that returns a **short-lived HMAC-SHA256 signed URL** bound to that exact file path and expiration timestamp (e.g., 15 minutes):

```text
https://gallery.yourdomain.com/api/media?path=...&exp=1796600000&sig=<hmac-sha256>
```

`/api/media` accepts *either* a valid authenticated session cookie *or* a valid unexpired HMAC signature for the exact canonicalized path. That keeps both browser streaming and external VLC/mpv playback secure and effortless.

### Cross-Browser Passkey Notes (Chrome, Firefox, Safari)

- Use `navigator.credentials.create` / `get` with standard `PublicKeyCredential` APIs and `userVerification: "preferred"` (or `"required"` for biometric-only unlock).
- Use `base64url` helpers explicitly in JS (don't rely solely on Chrome/Safari's newer `PublicKeyCredential.parseCreationOptionsFromJSON` without a fallback so older Firefox/Safari versions work identically).
- Always trigger `navigator.credentials.get()` inside a direct user gesture (`click` handler) so Safari/iOS never suppresses the Face ID / Touch ID sheet.
