using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace WebGallery.Services;

/// <summary>
/// Manages a private local Root CA and auto-maintained TLS leaf certificate for zero-warning
/// HTTPS over LAN (Chrome, Firefox, Safari, iOS, Android).
///
/// Files written under server/certs/ (gitignored):
///  - webgallery-ca.crt : Public Root CA cert (PEM) — install once on each phone/PC.
///  - webgallery-ca.pfx : Private Root CA keypair (never served over HTTP).
///  - server.pfx        : 365-day leaf cert signed by the local CA, containing SANs for
///                        localhost, machine.local, custom WEBGALLERY_TLS_HOSTS, and all active LAN IPs.
///
/// If the machine's LAN IP changes or the leaf cert is within 30 days of expiry, a fresh leaf
/// cert is automatically re-signed by the SAME Root CA — client devices keep trusting it
/// without ever re-installing the Root CA.
/// </summary>
public sealed class LocalTlsService
{
    public sealed record TlsMaterial(
        X509Certificate2 ServerCertificate,
        string? PublicCaPemPath,
        string? CaFingerprintSha256,
        IReadOnlyList<string> SanEntries,
        bool IsCustomCert);

    public static TlsMaterial LoadOrCreate(IConfiguration config, string contentRoot, ILogger? log = null)
    {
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
                // Re-export to PKCS#12 so Windows Schannel/Kestrel can use the private key cleanly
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
            return new TlsMaterial(cert, caPem, null, ReadSanList(cert), IsCustomCert: true);
        }

        // Built-in Private Local Root CA mode
        var certDir = config["WEBGALLERY_CERT_DIR"];
        if (string.IsNullOrWhiteSpace(certDir))
            certDir = Path.Combine(contentRoot, "certs");
        Directory.CreateDirectory(certDir);

        var caPfxPath = Path.Combine(certDir, "webgallery-ca.pfx");
        var caPemPath = Path.Combine(certDir, "webgallery-ca.crt");
        var leafPfxPath = Path.Combine(certDir, "server.pfx");

        using var caCert = LoadOrCreateCa(caPfxPath, caPemPath, log);
        var desiredHosts = CollectDesiredHosts(config);
        var desiredIps = CollectDesiredIps(config);

        var serverCert = LoadOrCreateLeaf(leafPfxPath, caCert, desiredHosts, desiredIps, log);
        var fingerprint = FormatFingerprint(caCert.GetCertHash(HashAlgorithmName.SHA256));

        var allSans = desiredHosts.Select(h => $"DNS:{h}")
            .Concat(desiredIps.Select(ip => $"IP:{ip}"))
            .ToArray();

        return new TlsMaterial(serverCert, caPemPath, fingerprint, allSans, IsCustomCert: false);
    }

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

        // ECDSA P-256 Root CA: fast, modern, universally accepted by Windows, macOS, iOS, Android, Chrome, Firefox, Safari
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
            [new Oid("1.3.6.1.5.5.7.3.1")], // TLS Web Server Authentication (id-kp-serverAuth)
            critical: true));

        var san = new SubjectAlternativeNameBuilder();
        foreach (var host in desiredHosts) san.AddDnsName(host);
        foreach (var ip in desiredIps) san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build(critical: false));

        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(
            caCert, includeKeyIdentifier: true, includeIssuerAndSerial: false));

        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F; // positive ASN.1 integer
        if (serial[0] == 0) serial[0] = 1;

        // Strictly <= 398 days for Apple Safari / iOS leaf certificate validity compliance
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
            if (str.StartsWith("169.254.", StringComparison.Ordinal)) return; // APIPA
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
        catch { /* fall back to loopback + explicit config */ }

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
