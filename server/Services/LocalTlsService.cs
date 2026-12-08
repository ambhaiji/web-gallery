using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace WebGallery.Services;

/// <summary>
/// Manages a private local Root CA, auto-maintained TLS server leaf certificate, and optional
/// Mutual TLS (mTLS) client certificates for zero-warning LAN HTTPS and cryptographic device gating.
///
/// Files written under server/certs/ (gitignored):
///  - webgallery-ca.crt          : Public Root CA cert (PEM) — install once on each phone/PC.
///  - webgallery-ca.pfx          : Private Root CA keypair (never served over HTTP).
///  - server.pfx                 : 365-day server leaf cert signed by the local CA.
///  - clients/<device>.p12       : RSA-2048 client certificates (id-kp-clientAuth) for mTLS.
///  - clients/issued.json        : Local registry of issued client certificates.
///  - revoked.txt                : Revoked client certificate serial numbers (checked live).
/// </summary>
public sealed class LocalTlsService
{
    private const string OidServerAuth = "1.3.6.1.5.5.7.3.1";
    private const string OidClientAuth = "1.3.6.1.5.5.7.3.2";

    private static readonly JsonSerializerOptions PrettyJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed class RevocationCacheEntry
    {
        public long LastCheckedTick;
        public DateTime LastWriteUtc;
        public volatile HashSet<string> Serials = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, RevocationCacheEntry> RevocationCache =
        new(StringComparer.OrdinalIgnoreCase);

    public sealed record TlsMaterial(
        X509Certificate2 ServerCertificate,
        X509Certificate2? CaPublicCertificate,
        string? PublicCaPemPath,
        string CertDir,
        string? CaFingerprintSha256,
        IReadOnlyList<string> SanEntries,
        bool IsCustomCert);

    public sealed record ClientCertRecord(
        string Name,
        string Serial,
        string Thumbprint,
        string P12File,
        DateTimeOffset IssuedUtc,
        DateTimeOffset ExpiresUtc);

    public static string ResolveCertDir(IConfiguration config, string contentRoot)
    {
        var certDir = config["WEBGALLERY_CERT_DIR"];
        if (string.IsNullOrWhiteSpace(certDir))
        {
            var dataDir = config["WEBGALLERY_DATA_DIR"] ?? Environment.GetEnvironmentVariable("WEBGALLERY_DATA_DIR");
            var baseDir = !string.IsNullOrWhiteSpace(dataDir) ? dataDir.Trim() : contentRoot;
            certDir = Path.Combine(baseDir, "certs");
        }
        Directory.CreateDirectory(certDir);
        return certDir;
    }

    public static TlsMaterial LoadOrCreate(IConfiguration config, string contentRoot, ILogger? log = null)
    {
        var certDir = ResolveCertDir(config, contentRoot);

        // Optional user-supplied custom certificate (PFX or PEM + KEY, e.g. from mkcert or Let's Encrypt)
        var customPath = config["WEBGALLERY_TLS_CERT"];
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            var fullCert = Path.GetFullPath(customPath, contentRoot);
            var keyPath = config["WEBGALLERY_TLS_KEY"];
            var pwd = config["WEBGALLERY_TLS_PASSWORD"];

            X509Certificate2 cert;
            if (!string.IsNullOrWhiteSpace(keyPath))
            {
                var fullKey = Path.GetFullPath(keyPath, contentRoot);
                using var ephemeral = X509Certificate2.CreateFromPemFile(fullCert, fullKey);
                cert = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
            }
            else
            {
                cert = X509CertificateLoader.LoadPkcs12FromFile(fullCert, pwd);
            }

            var caOverride = config["WEBGALLERY_TLS_CA_CERT"];
            string? caPem = !string.IsNullOrWhiteSpace(caOverride) && File.Exists(caOverride)
                ? Path.GetFullPath(caOverride)
                : null;
            X509Certificate2? customCa = caPem is not null ? X509CertificateLoader.LoadCertificateFromFile(caPem) : null;
            return new TlsMaterial(cert, customCa, caPem, certDir, null, ReadSanList(cert), IsCustomCert: true);
        }

        // Built-in Private Local Root CA mode
        var caPfxPath = Path.Combine(certDir, "webgallery-ca.pfx");
        var caPemPath = Path.Combine(certDir, "webgallery-ca.crt");
        var leafPfxPath = Path.Combine(certDir, "server.pfx");

        using var caCert = LoadOrCreateCa(caPfxPath, caPemPath, log);
        var caPublic = X509CertificateLoader.LoadCertificate(caCert.RawData);
        var desiredHosts = CollectDesiredHosts(config);
        var desiredIps = CollectDesiredIps(config);

        var serverCert = LoadOrCreateLeaf(leafPfxPath, caCert, desiredHosts, desiredIps, log);
        var fingerprint = FormatFingerprint(caCert.GetCertHash(HashAlgorithmName.SHA256));

        var allSans = desiredHosts.Select(h => $"DNS:{h}")
            .Concat(desiredIps.Select(ip => $"IP:{ip}"))
            .ToArray();

        return new TlsMaterial(serverCert, caPublic, caPemPath, certDir, fingerprint, allSans, IsCustomCert: false);
    }

    /// <summary>
    /// Issues a password-protected RSA-2048 client PKCS#12 (.p12) certificate signed by the local Root CA.
    /// Compatible with Windows, macOS, iOS, Android, Chrome, Firefox, and Safari.
    /// </summary>
    public static (ClientCertRecord Record, string P12Path) IssueClientCertificate(
        IConfiguration config,
        string contentRoot,
        string deviceName,
        string password,
        int validDays = 1095)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
            throw new ArgumentException("Device name cannot be empty.", nameof(deviceName));

        var cleanName = deviceName.Trim();
        var certDir = ResolveCertDir(config, contentRoot);
        var clientsDir = Path.Combine(certDir, "clients");
        Directory.CreateDirectory(clientsDir);

        var caPfxPath = Path.Combine(certDir, "webgallery-ca.pfx");
        var caPemPath = Path.Combine(certDir, "webgallery-ca.crt");
        using var caCert = LoadOrCreateCa(caPfxPath, caPemPath, log: null);

        // RSA-2048 ensures universal compatibility across Android KeyChain, iOS, Windows, macOS, and all browsers
        using var clientKey = RSA.Create(2048);
        var req = new CertificateRequest(
            $"CN={EscapeDnValue(cleanName)}, OU=Web Gallery Client, O=Web Gallery Local",
            clientKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: false,
            hasPathLengthConstraint: false,
            pathLengthConstraint: 0,
            critical: true));

        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature,
            critical: true));

        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid(OidClientAuth)],
            critical: true));

        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(
            caCert, includeKeyIdentifier: true, includeIssuerAndSerial: false));

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        if (serial[0] == 0) serial[0] = 1;

        var now = DateTimeOffset.UtcNow;
        var expires = now.AddDays(Math.Clamp(validDays, 1, 3650));

        // Use explicit X509SignatureGenerator so an ECDSA Root CA can cleanly sign an RSA-2048 client cert
        X509SignatureGenerator signer;
        IDisposable caPrivateKey;
        var caEcdsa = caCert.GetECDsaPrivateKey();
        if (caEcdsa is not null)
        {
            caPrivateKey = caEcdsa;
            signer = X509SignatureGenerator.CreateForECDsa(caEcdsa);
        }
        else
        {
            var caRsa = caCert.GetRSAPrivateKey()
                ?? throw new InvalidOperationException("Local Root CA has no supported private key.");
            caPrivateKey = caRsa;
            signer = X509SignatureGenerator.CreateForRSA(caRsa, RSASignaturePadding.Pkcs1);
        }

        using var _ = caPrivateKey;
        using var signedPublic = req.Create(caCert.SubjectName, signer, now.AddMinutes(-5), expires, serial);
        using var withKey = signedPublic.CopyWithPrivateKey(clientKey);

        // Bundle client cert + key + public Root CA in a single .p12 for clean import on iOS/Android/Windows
        var collection = new X509Certificate2Collection
        {
            withKey,
            X509CertificateLoader.LoadCertificate(caCert.RawData),
        };
        var p12Bytes = collection.Export(X509ContentType.Pkcs12, password)
            ?? throw new InvalidOperationException("Failed to export client PKCS#12 bundle.");

        var fileSafe = SanitizeFileName(cleanName);
        var fileName = $"{fileSafe}.p12";
        var p12Path = Path.Combine(clientsDir, fileName);
        if (File.Exists(p12Path))
        {
            fileName = $"{fileSafe}-{Convert.ToHexString(serial[..3]).ToLowerInvariant()}.p12";
            p12Path = Path.Combine(clientsDir, fileName);
        }
        File.WriteAllBytes(p12Path, p12Bytes);

        var record = new ClientCertRecord(
            Name: cleanName,
            Serial: withKey.SerialNumber.ToUpperInvariant(),
            Thumbprint: withKey.Thumbprint.ToUpperInvariant(),
            P12File: fileName,
            IssuedUtc: now,
            ExpiresUtc: expires);

        var list = LoadClientRegistry(certDir);
        list.Add(record);
        SaveClientRegistry(certDir, list);

        return (record, p12Path);
    }

    public static List<ClientCertRecord> LoadClientRegistry(string certDir)
    {
        var path = Path.Combine(certDir, "clients", "issued.json");
        if (!File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<ClientCertRecord>>(File.ReadAllText(path), PrettyJson) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static HashSet<string> LoadRevokedSerials(string certDir)
    {
        var path = Path.Combine(certDir, "revoked.txt");
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return set;
        try
        {
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Split('#')[0].Trim();
                if (line.Length > 0) set.Add(line.Replace(":", "").Replace(" ", "").ToUpperInvariant());
            }
        }
        catch { }
        return set;
    }

    /// <summary>Revokes one or more issued client certs by device name, serial number, or thumbprint.</summary>
    public static int RevokeClientCertificate(string certDir, string nameOrSerial)
    {
        var query = nameOrSerial.Trim();
        var normQuery = query.Replace(":", "").Replace(" ", "").ToUpperInvariant();
        var registry = LoadClientRegistry(certDir);
        var revoked = LoadRevokedSerials(certDir);
        var revokeFile = Path.Combine(certDir, "revoked.txt");

        var matches = registry.Where(r =>
            r.Name.Equals(query, StringComparison.OrdinalIgnoreCase) ||
            r.Serial.Equals(normQuery, StringComparison.OrdinalIgnoreCase) ||
            r.Thumbprint.Equals(normQuery, StringComparison.OrdinalIgnoreCase)).ToList();

        int added = 0;
        if (matches.Count > 0)
        {
            foreach (var m in matches)
            {
                if (revoked.Add(m.Serial))
                {
                    File.AppendAllText(revokeFile, $"{m.Serial} # {m.Name} (revoked {DateTimeOffset.UtcNow:u}){Environment.NewLine}");
                    added++;
                }
            }
            return added;
        }

        // Allow revoking a raw hex serial directly even if not in issued.json
        if (normQuery.Length >= 8 && normQuery.All(c => Uri.IsHexDigit(c)) && revoked.Add(normQuery))
        {
            File.AppendAllText(revokeFile, $"{normQuery} # manual revoke ({DateTimeOffset.UtcNow:u}){Environment.NewLine}");
            return 1;
        }

        return 0;
    }

    /// <summary>
    /// Strict mTLS client certificate verification:
    ///  1. Within validity window
    ///  2. Must NOT be a CA certificate
    ///  3. Must explicitly carry TLS Web Client Authentication EKU (1.3.6.1.5.5.7.3.2)
    ///  4. Cryptographic chain must terminate at our exact local Root CA via CustomRootTrust
    ///  5. Serial number must not appear in server/certs/revoked.txt (checked live)
    /// </summary>
    public static bool ValidateClientCertificate(
        X509Certificate2? clientCert,
        X509Certificate2? trustedCa,
        string certDir,
        ILogger? log = null)
    {
        if (clientCert is null || trustedCa is null) return false;

        var now = DateTime.UtcNow;
        if (now < clientCert.NotBefore.ToUniversalTime() || now > clientCert.NotAfter.ToUniversalTime())
        {
            log?.LogWarning("mTLS rejected expired/not-yet-valid client cert: {Subject}", clientCert.Subject);
            return false;
        }

        // Reject any CA cert presented as a client cert
        var bc = clientCert.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault();
        if (bc is not null && bc.CertificateAuthority)
        {
            log?.LogWarning("mTLS rejected CA certificate used as client cert: {Subject}", clientCert.Subject);
            return false;
        }

        // Require explicit id-kp-clientAuth EKU (prevents server.pfx from authenticating as a client)
        var eku = clientCert.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
        bool hasClientAuth = eku is not null &&
            eku.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == OidClientAuth);
        if (!hasClientAuth)
        {
            log?.LogWarning("mTLS rejected cert missing clientAuth EKU: {Subject}", clientCert.Subject);
            return false;
        }

        // Live revocation check (takes effect immediately without server restart)
        if (IsSerialRevokedCached(certDir, clientCert.SerialNumber))
        {
            log?.LogWarning("mTLS rejected REVOKED client cert: {Subject} (Serial: {Serial})", clientCert.Subject, clientCert.SerialNumber);
            return false;
        }

        // Cryptographic signature & chain check anchored strictly to our private local Root CA
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(trustedCa);
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(OidClientAuth));

        bool built = chain.Build(clientCert);
        bool matchesRoot = built &&
            chain.ChainElements.Count >= 2 &&
            chain.ChainElements[^1].Certificate.Thumbprint.Equals(trustedCa.Thumbprint, StringComparison.OrdinalIgnoreCase);

        if (!matchesRoot)
        {
            log?.LogWarning("mTLS rejected untrusted client cert: {Subject}", clientCert.Subject);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Fast O(1) per-request check for connections whose client certificate already passed full
    /// cryptographic chain + EKU validation during Kestrel's TLS handshake.
    /// Checks expiry and a lock-free cached view of revoked.txt (refreshed on mtime change within ~500ms)
    /// without invoking Windows CryptoAPI (X509Chain.Build) on every thumbnail/API request.
    /// </summary>
    public static bool IsClientCertificateActiveFast(X509Certificate2 clientCert, string certDir)
    {
        if (DateTime.UtcNow > clientCert.NotAfter.ToUniversalTime())
            return false;
        return !IsSerialRevokedCached(certDir, clientCert.SerialNumber);
    }

    private static bool IsSerialRevokedCached(string certDir, string serial)
    {
        var entry = RevocationCache.GetOrAdd(certDir, _ => new RevocationCacheEntry());
        var nowTick = Environment.TickCount64;
        if (nowTick - Volatile.Read(ref entry.LastCheckedTick) >= 500)
        {
            lock (entry)
            {
                nowTick = Environment.TickCount64;
                if (nowTick - entry.LastCheckedTick >= 500)
                {
                    var path = Path.Combine(certDir, "revoked.txt");
                    var mtime = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                    if (mtime != entry.LastWriteUtc)
                    {
                        entry.Serials = LoadRevokedSerials(certDir);
                        entry.LastWriteUtc = mtime;
                    }
                    Volatile.Write(ref entry.LastCheckedTick, nowTick);
                }
            }
        }
        return entry.Serials.Contains(serial);
    }

    private static void SaveClientRegistry(string certDir, List<ClientCertRecord> list)
    {
        var clientsDir = Path.Combine(certDir, "clients");
        Directory.CreateDirectory(clientsDir);
        File.WriteAllText(Path.Combine(clientsDir, "issued.json"), JsonSerializer.Serialize(list, PrettyJson));
    }

    private static string SanitizeFileName(string name)
    {
        var chars = name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray();
        var s = new string(chars).Trim('-').ToLowerInvariant();
        return s.Length > 0 ? s : "client";
    }

    private static string EscapeDnValue(string val) =>
        val.Replace("\\", "\\\\").Replace(",", "\\,").Replace("+", "\\+").Replace("\"", "\\\"")
           .Replace("<", "\\<").Replace(">", "\\>").Replace(";", "\\;").Replace("=", "\\=");

    private static X509Certificate2 LoadOrCreateCa(string caPfxPath, string caPemPath, ILogger? log)
    {
        if (File.Exists(caPfxPath))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(caPfxPath, null, X509KeyStorageFlags.Exportable);
                if (existing.HasPrivateKey && existing.NotAfter > DateTimeOffset.UtcNow.AddDays(30))
                {
                    if (!File.Exists(caPemPath))
                        File.WriteAllText(caPemPath, existing.ExportCertificatePem());
                    return existing;
                }
                existing.Dispose();
            }
            catch (Exception ex)
            {
                log?.LogWarning(ex, "Existing local CA could not be loaded; generating a new one.");
            }
        }

        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(
            "CN=Web Gallery Local Root CA, O=Web Gallery Local",
            caKey,
            HashAlgorithmName.SHA256);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: true,
            hasPathLengthConstraint: true,
            pathLengthConstraint: 0,
            critical: true));

        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign,
            critical: true));

        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));

        var now = DateTimeOffset.UtcNow;
        using var created = req.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));

        var pfxBytes = created.Export(X509ContentType.Pfx);
        File.WriteAllBytes(caPfxPath, pfxBytes);
        File.WriteAllText(caPemPath, created.ExportCertificatePem());

        log?.LogInformation("Generated new Private Local Root CA at {CaPem}", caPemPath);
        return X509CertificateLoader.LoadPkcs12(pfxBytes, null, X509KeyStorageFlags.Exportable);
    }

    private static X509Certificate2 LoadOrCreateLeaf(
        string leafPfxPath,
        X509Certificate2 caCert,
        IReadOnlyList<string> desiredHosts,
        IReadOnlyList<IPAddress> desiredIps,
        ILogger? log)
    {
        if (File.Exists(leafPfxPath))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(leafPfxPath, null);
                if (existing.HasPrivateKey &&
                    existing.NotAfter > DateTimeOffset.UtcNow.AddDays(30) &&
                    existing.IssuerName.RawData.SequenceEqual(caCert.SubjectName.RawData) &&
                    CoversAllSans(existing, desiredHosts, desiredIps))
                {
                    return existing;
                }
                existing.Dispose();
            }
            catch (Exception ex)
            {
                log?.LogWarning(ex, "Existing server leaf cert invalid or outdated; re-issuing.");
            }
        }

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var primaryCn = desiredHosts.FirstOrDefault(h => h.Equals("webgallery.local", StringComparison.OrdinalIgnoreCase))
                        ?? desiredHosts.FirstOrDefault(h => h.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
                        ?? "localhost";
        var req = new CertificateRequest(
            $"CN={primaryCn}, O=Web Gallery Local",
            leafKey,
            HashAlgorithmName.SHA256);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: false,
            hasPathLengthConstraint: false,
            pathLengthConstraint: 0,
            critical: true));

        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature,
            critical: true));

        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid(OidServerAuth)],
            critical: true));

        var san = new SubjectAlternativeNameBuilder();
        foreach (var host in desiredHosts) san.AddDnsName(host);
        foreach (var ip in desiredIps) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build(critical: false));

        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(
            caCert, includeKeyIdentifier: true, includeIssuerAndSerial: false));

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        if (serial[0] == 0) serial[0] = 1;

        var now = DateTimeOffset.UtcNow;
        using var signedPublic = req.Create(caCert, now.AddMinutes(-5), now.AddDays(365), serial);
        using var withKey = signedPublic.CopyWithPrivateKey(leafKey);

        var pfxBytes = withKey.Export(X509ContentType.Pfx);
        File.WriteAllBytes(leafPfxPath, pfxBytes);

        log?.LogInformation(
            "Issued 365-day local HTTPS server certificate covering: {Sans}",
            string.Join(", ", desiredHosts.Concat(desiredIps.Select(i => i.ToString()))));

        return X509CertificateLoader.LoadPkcs12(pfxBytes, null);
    }

    private static List<string> CollectDesiredHosts(IConfiguration config)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "localhost" };
        var host = Dns.GetHostName();
        if (!string.IsNullOrWhiteSpace(host))
        {
            var clean = host.Trim().ToLowerInvariant();
            set.Add(clean);
            if (!clean.Contains('.')) set.Add($"{clean}.local");
        }
        var mdnsHost = (config["WEBGALLERY_MDNS_HOST"] ?? "webgallery.local").Trim().TrimEnd('.').ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(mdnsHost))
        {
            if (!mdnsHost.Contains('.')) mdnsHost += ".local";
            set.Add(mdnsHost);
        }

        var extra = config["WEBGALLERY_TLS_HOSTS"] ?? "";
        foreach (var item in extra.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!IPAddress.TryParse(item, out _)) set.Add(item);
        }

        return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<IPAddress> CollectDesiredIps(IConfiguration config)
    {
        var list = new List<IPAddress> { IPAddress.Loopback, IPAddress.IPv6Loopback };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "127.0.0.1", "::1" };

        void AddIp(IPAddress ip)
        {
            if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv6LinkLocal) return;
            var str = ip.ToString();
            if (str.StartsWith("169.254.", StringComparison.Ordinal)) return;
            if (seen.Add(str)) list.Add(ip);
        }

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback) continue;
                foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily == AddressFamily.InterNetwork)
                        AddIp(uni.Address);
                }
            }
        }
        catch { }

        var extra = config["WEBGALLERY_TLS_HOSTS"] ?? "";
        foreach (var item in extra.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IPAddress.TryParse(item, out var ip)) AddIp(ip);
        }

        return list;
    }

    private static bool CoversAllSans(
        X509Certificate2 cert,
        IReadOnlyList<string> desiredHosts,
        IReadOnlyList<IPAddress> desiredIps)
    {
        var sanExt = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (sanExt is null) return false;

        var existingDns = new HashSet<string>(sanExt.EnumerateDnsNames(), StringComparer.OrdinalIgnoreCase);
        var existingIps = new HashSet<string>(sanExt.EnumerateIPAddresses().Select(ip => ip.ToString()), StringComparer.OrdinalIgnoreCase);

        return desiredHosts.All(existingDns.Contains) &&
               desiredIps.All(ip => existingIps.Contains(ip.ToString()));
    }

    private static string[] ReadSanList(X509Certificate2 cert)
    {
        var sanExt = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (sanExt is null) return [];
        return sanExt.EnumerateDnsNames().Select(d => $"DNS:{d}")
            .Concat(sanExt.EnumerateIPAddresses().Select(ip => $"IP:{ip}"))
            .ToArray();
    }

    private static string FormatFingerprint(byte[] hash) =>
        string.Join(':', hash.Select(b => b.ToString("X2")));
}
