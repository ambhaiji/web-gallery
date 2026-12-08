using System.Text;

namespace WebGallery.Admin.Services;

/// <summary>
/// Strongly-typed representation of every Web Gallery server/.env setting,
/// with lossless round-trip serialization (preserves any unknown custom keys).
/// </summary>
public sealed class EnvConfig
{
    // Access control
    public bool FullAccess { get; set; } = false;
    public List<string> ScopedRoots { get; set; } = [];

    // HTTPS & Network
    public bool HttpsEnabled { get; set; } = true;
    public string BindHost { get; set; } = "0.0.0.0";
    public int HttpsPort { get; set; } = 5211;
    public int HttpPort { get; set; } = 5210;
    public string ExtraTlsHosts { get; set; } = "";
    public string CustomTlsCert { get; set; } = "";
    public string CustomTlsPassword { get; set; } = "";
    public string CustomTlsKey { get; set; } = "";

    // Mutual TLS
    public bool RequireClientCert { get; set; } = false;

    // mDNS
    public bool MdnsEnabled { get; set; } = true;
    public string MdnsHost { get; set; } = "webgallery.local";
    public string MdnsExplicitIp { get; set; } = "";
    public bool MdnsLegacyUnicast { get; set; } = true;

    // Performance & Limits
    public bool ThumbThreadsAuto { get; set; } = true;
    public int ThumbThreadsCount { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
    public bool MetaThreadsAuto { get; set; } = true;
    public int MetaThreadsCount { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
    public bool FlattenUnlimited { get; set; } = false;
    public int MaxFlatEntries { get; set; } = 100000;

    // Logging
    public string LogLevel { get; set; } = "none";

    // Any extra unknown env keys preserved on save
    public Dictionary<string, string> ExtraVars { get; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> KnownKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "WEBGALLERY_FULL_ACCESS",
        "WEBGALLERY_ROOTS",
        "WEBGALLERY_HTTPS",
        "WEBGALLERY_BIND",
        "WEBGALLERY_HTTPS_PORT",
        "WEBGALLERY_HTTP_PORT",
        "WEBGALLERY_TLS_HOSTS",
        "WEBGALLERY_TLS_CERT",
        "WEBGALLERY_TLS_PASSWORD",
        "WEBGALLERY_TLS_KEY",
        "WEBGALLERY_REQUIRE_CLIENT_CERT",
        "WEBGALLERY_MDNS",
        "WEBGALLERY_MDNS_HOST",
        "WEBGALLERY_MDNS_IP",
        "WEBGALLERY_MDNS_LEGACY_UNICAST",
        "WEBGALLERY_THUMB_THREADS",
        "WEBGALLERY_META_THREADS",
        "WEBGALLERY_MAX_FLAT_ENTRIES",
        "WEBGALLERY_LOG_LEVEL",
    };

    public static EnvConfig Load(string envFilePath)
    {
        var cfg = new EnvConfig();
        if (!File.Exists(envFilePath))
            return cfg;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadAllLines(envFilePath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var val = line[(eq + 1)..].Trim().Trim('"');
            map[key] = val;
            if (!KnownKeys.Contains(key))
                cfg.ExtraVars[key] = val;
        }

        cfg.FullAccess = ParseBool(map, "WEBGALLERY_FULL_ACCESS", defaultValue: false);

        if (map.TryGetValue("WEBGALLERY_ROOTS", out var rootsRaw) && !string.IsNullOrWhiteSpace(rootsRaw))
        {
            cfg.ScopedRoots = rootsRaw
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        cfg.HttpsEnabled = ParseBool(map, "WEBGALLERY_HTTPS", defaultValue: true);
        if (map.TryGetValue("WEBGALLERY_BIND", out var bind) && !string.IsNullOrWhiteSpace(bind))
            cfg.BindHost = bind;
        cfg.HttpsPort = ParseInt(map, "WEBGALLERY_HTTPS_PORT", 5211, 1, 65535);
        cfg.HttpPort = ParseInt(map, "WEBGALLERY_HTTP_PORT", 5210, 0, 65535);
        cfg.ExtraTlsHosts = map.GetValueOrDefault("WEBGALLERY_TLS_HOSTS", "");
        cfg.CustomTlsCert = map.GetValueOrDefault("WEBGALLERY_TLS_CERT", "");
        cfg.CustomTlsPassword = map.GetValueOrDefault("WEBGALLERY_TLS_PASSWORD", "");
        cfg.CustomTlsKey = map.GetValueOrDefault("WEBGALLERY_TLS_KEY", "");

        cfg.RequireClientCert = ParseBool(map, "WEBGALLERY_REQUIRE_CLIENT_CERT", defaultValue: false);

        var defaultMdns = cfg.BindHost is "0.0.0.0" or "*" or "+" or "::";
        cfg.MdnsEnabled = ParseBool(map, "WEBGALLERY_MDNS", defaultValue: defaultMdns);
        if (map.TryGetValue("WEBGALLERY_MDNS_HOST", out var mh) && !string.IsNullOrWhiteSpace(mh))
            cfg.MdnsHost = mh;
        cfg.MdnsExplicitIp = map.GetValueOrDefault("WEBGALLERY_MDNS_IP", "");
        cfg.MdnsLegacyUnicast = ParseBool(map, "WEBGALLERY_MDNS_LEGACY_UNICAST", defaultValue: true);

        ParseThreads(map.GetValueOrDefault("WEBGALLERY_THUMB_THREADS", "auto"), out var tAuto, out var tCount);
        cfg.ThumbThreadsAuto = tAuto;
        cfg.ThumbThreadsCount = tCount;

        ParseThreads(map.GetValueOrDefault("WEBGALLERY_META_THREADS", "auto"), out var mAuto, out var mCount);
        cfg.MetaThreadsAuto = mAuto;
        cfg.MetaThreadsCount = mCount;

        var maxFlat = ParseInt(map, "WEBGALLERY_MAX_FLAT_ENTRIES", 100000, 0, 10_000_000);
        cfg.FlattenUnlimited = maxFlat == 0;
        cfg.MaxFlatEntries = maxFlat == 0 ? 100000 : maxFlat;

        if (map.TryGetValue("WEBGALLERY_LOG_LEVEL", out var ll) && !string.IsNullOrWhiteSpace(ll))
            cfg.LogLevel = NormalizeLogLevel(ll);

        return cfg;
    }

    public void Save(string envFilePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(envFilePath)!);

        var sb = new StringBuilder();
        sb.AppendLine("# Web Gallery configuration (managed by Web Gallery Admin)");
        sb.AppendLine();

        sb.AppendLine("# Access control");
        if (FullAccess)
        {
            sb.AppendLine("WEBGALLERY_FULL_ACCESS=1");
            if (ScopedRoots.Count > 0)
                sb.AppendLine($"#WEBGALLERY_ROOTS={string.Join(';', ScopedRoots)}");
        }
        else
        {
            sb.AppendLine("WEBGALLERY_FULL_ACCESS=0");
            sb.AppendLine($"WEBGALLERY_ROOTS={string.Join(';', ScopedRoots)}");
        }
        sb.AppendLine();

        sb.AppendLine("# HTTPS & Network");
        sb.AppendLine($"WEBGALLERY_HTTPS={(HttpsEnabled ? "1" : "0")}");
        sb.AppendLine($"WEBGALLERY_BIND={BindHost.Trim()}");
        sb.AppendLine($"WEBGALLERY_HTTPS_PORT={HttpsPort}");
        sb.AppendLine($"WEBGALLERY_HTTP_PORT={HttpPort}");
        if (!string.IsNullOrWhiteSpace(ExtraTlsHosts))
            sb.AppendLine($"WEBGALLERY_TLS_HOSTS={ExtraTlsHosts.Trim()}");
        if (!string.IsNullOrWhiteSpace(CustomTlsCert))
            sb.AppendLine($"WEBGALLERY_TLS_CERT={CustomTlsCert.Trim()}");
        if (!string.IsNullOrWhiteSpace(CustomTlsPassword))
            sb.AppendLine($"WEBGALLERY_TLS_PASSWORD={CustomTlsPassword}");
        if (!string.IsNullOrWhiteSpace(CustomTlsKey))
            sb.AppendLine($"WEBGALLERY_TLS_KEY={CustomTlsKey.Trim()}");
        sb.AppendLine();

        sb.AppendLine("# Mutual TLS (mTLS)");
        sb.AppendLine($"WEBGALLERY_REQUIRE_CLIENT_CERT={(RequireClientCert && HttpsEnabled ? "1" : "0")}");
        sb.AppendLine();

        sb.AppendLine("# mDNS Discovery");
        sb.AppendLine($"WEBGALLERY_MDNS={(MdnsEnabled ? "1" : "0")}");
        sb.AppendLine($"WEBGALLERY_MDNS_HOST={NormalizeMdnsHost(MdnsHost)}");
        if (!string.IsNullOrWhiteSpace(MdnsExplicitIp))
            sb.AppendLine($"WEBGALLERY_MDNS_IP={MdnsExplicitIp.Trim()}");
        sb.AppendLine($"WEBGALLERY_MDNS_LEGACY_UNICAST={(MdnsLegacyUnicast ? "1" : "0")}");
        sb.AppendLine();

        sb.AppendLine("# Threading & Flatten Limit");
        sb.AppendLine($"WEBGALLERY_THUMB_THREADS={(ThumbThreadsAuto ? "auto" : ThumbThreadsCount.ToString())}");
        sb.AppendLine($"WEBGALLERY_META_THREADS={(MetaThreadsAuto ? "auto" : MetaThreadsCount.ToString())}");
        sb.AppendLine($"WEBGALLERY_MAX_FLAT_ENTRIES={(FlattenUnlimited ? "0" : MaxFlatEntries.ToString())}");
        sb.AppendLine();

        sb.AppendLine("# Logging");
        sb.AppendLine($"WEBGALLERY_LOG_LEVEL={NormalizeLogLevel(LogLevel)}");

        if (ExtraVars.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("# Custom variables");
            foreach (var (k, v) in ExtraVars)
                sb.AppendLine($"{k}={v}");
        }

        File.WriteAllText(envFilePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public string PrimaryGalleryUrl
    {
        get
        {
            var host = MdnsEnabled && BindHost is "0.0.0.0" or "*" or "+" or "::"
                ? NormalizeMdnsHost(MdnsHost)
                : (BindHost is "0.0.0.0" or "*" or "+" or "::" ? "localhost" : BindHost.Trim());
            return HttpsEnabled
                ? $"https://{host}:{HttpsPort}/"
                : $"http://{host}:{HttpPort}/";
        }
    }

    public string SetupHttpsUrl
    {
        get
        {
            var host = MdnsEnabled && BindHost is "0.0.0.0" or "*" or "+" or "::"
                ? NormalizeMdnsHost(MdnsHost)
                : (BindHost is "0.0.0.0" or "*" or "+" or "::" ? "localhost" : BindHost.Trim());
            return $"http://{host}:{HttpPort}/setup-https";
        }
    }

    public static string NormalizeMdnsHost(string? raw)
    {
        var h = (raw ?? "webgallery.local").Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(h)) h = "webgallery.local";
        if (!h.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) h += ".local";
        return h;
    }

    private static string NormalizeLogLevel(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "none" or "off" or "0" => "none",
        "error" => "error",
        "warn" or "warning" => "warning",
        "info" or "information" => "info",
        "debug" => "debug",
        _ => "none",
    };

    private static bool ParseBool(Dictionary<string, string> map, string key, bool defaultValue)
    {
        if (!map.TryGetValue(key, out var val) || string.IsNullOrWhiteSpace(val)) return defaultValue;
        if (val is "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (val is "0" || val.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        return defaultValue;
    }

    private static int ParseInt(Dictionary<string, string> map, string key, int defaultValue, int min, int max)
    {
        if (!map.TryGetValue(key, out var val) || !int.TryParse(val.Trim(), out var parsed)) return defaultValue;
        return Math.Clamp(parsed, min, max);
    }

    private static void ParseThreads(string raw, out bool isAuto, out int count)
    {
        var def = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        if (string.IsNullOrWhiteSpace(raw) || raw.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            isAuto = true;
            count = def;
            return;
        }
        if (int.TryParse(raw.Trim(), out var n) && n >= 1)
        {
            isAuto = false;
            count = Math.Clamp(n, 1, 64);
            return;
        }
        isAuto = true;
        count = def;
    }
}
