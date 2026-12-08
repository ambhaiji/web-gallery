using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace WebGallery.Services;

/// <summary>
/// Zero-dependency RFC 6762 (mDNS) + RFC 6763 (DNS-SD) responder.
/// Listens on BOTH IPv4 (224.0.0.251:5353) and IPv6 (ff02::fb:5353) multicast groups so
/// Windows, macOS, iOS, and Android devices can resolve `<hostname>.local` (default: `webgallery.local`)
/// immediately regardless of whether the client sends mDNS queries over IPv4 or IPv6.
/// </summary>
public sealed class MdnsService : BackgroundService
{
    private static readonly IPAddress MulticastV4 = IPAddress.Parse("224.0.0.251");
    private static readonly IPAddress MulticastV6 = IPAddress.Parse("ff02::fb");
    private static readonly IPEndPoint MulticastEpV4 = new(MulticastV4, 5353);
    private static readonly IPEndPoint MulticastEpV6 = new(MulticastV6, 5353);
    private const int MdnsPort = 5353;

    private const ushort TypeA = 1;
    private const ushort TypePtr = 12;
    private const ushort TypeTxt = 16;
    private const ushort TypeAaaa = 28;
    private const ushort TypeSrv = 33;
    private const ushort TypeNsec = 47;
    private const ushort TypeAny = 255;

    private const ushort ClassIn = 1;
    private const ushort ClassInFlush = 0x8001;
    private const uint DefaultTtl = 120;

    private readonly string _hostName;
    private readonly string _serviceType;
    private readonly string _serviceInstance;
    private readonly ushort _servicePort;
    private readonly IPAddress? _explicitIp;
    private readonly bool _allowLegacyUnicast;
    private readonly ILogger<MdnsService> _log;

    private sealed record LanNic(string Name, IPAddress IPv4, IPAddress Mask, int? IPv6Index);

    public string HostName => _hostName;
    public bool AllowLegacyUnicast => _allowLegacyUnicast;

    public MdnsService(IConfiguration config, ILogger<MdnsService> log)
    {
        _log = log;

        var rawHost = (config["WEBGALLERY_MDNS_HOST"] ?? "webgallery.local").Trim().TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(rawHost)) rawHost = "webgallery.local";
        if (!rawHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) rawHost += ".local";
        _hostName = rawHost;

        var httpsFlag = config["WEBGALLERY_HTTPS"];
        var httpsEnabled = httpsFlag is null ||
                           (!httpsFlag.Equals("0") && !httpsFlag.Equals("false", StringComparison.OrdinalIgnoreCase));

        _serviceType = httpsEnabled ? "_https._tcp.local" : "_http._tcp.local";
        _serviceInstance = $"Web Gallery.{_serviceType}";

        var portVar = httpsEnabled ? config["WEBGALLERY_HTTPS_PORT"] : config["WEBGALLERY_HTTP_PORT"];
        _servicePort = ushort.TryParse(portVar, out var p) ? p : (ushort)(httpsEnabled ? 5211 : 5210);

        var explicitIpStr = config["WEBGALLERY_MDNS_IP"];
        if (!string.IsNullOrWhiteSpace(explicitIpStr) && IPAddress.TryParse(explicitIpStr.Trim(), out var parsed))
            _explicitIp = parsed;

        var legacyFlag = config["WEBGALLERY_MDNS_LEGACY_UNICAST"];
        _allowLegacyUnicast = legacyFlag is null ||
                              (!legacyFlag.Equals("0") && !legacyFlag.Equals("false", StringComparison.OrdinalIgnoreCase));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nics = DiscoverLanInterfaces();
        if (nics.Count == 0)
        {
            _log.LogWarning("mDNS: no eligible IPv4 LAN interfaces found; {Host} will not be broadcast.", _hostName);
            return;
        }

        using var v4Client = TryOpenV4Socket(nics);
        using var v6Client = TryOpenV6Socket(nics);

        if (v4Client is null && v6Client is null)
        {
            _log.LogWarning("mDNS: failed to open UDP 5353 sockets; {Host} will not be broadcast.", _hostName);
            return;
        }

        _log.LogInformation("mDNS active ({Stack}, legacy-unicast={Legacy}): advertising {Host} -> {Ips} (service {Svc} port {Port})",
            (v4Client is not null && v6Client is not null) ? "IPv4+IPv6" : (v4Client is not null ? "IPv4" : "IPv6"),
            _allowLegacyUnicast ? "on" : "off",
            _hostName,
            string.Join(", ", nics.Select(n => $"{n.IPv4} ({n.Name})")),
            _serviceType,
            _servicePort);

        try
        {
            // RFC 6762 §8.3: initial unsolicited announcements (0s, 1s, 3s) + gentle 60s refresh
            await AnnounceAllAsync(v4Client, v6Client, nics, DefaultTtl, stoppingToken);
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1000, stoppingToken);
                    await AnnounceAllAsync(v4Client, v6Client, nics, DefaultTtl, stoppingToken);
                    await Task.Delay(2000, stoppingToken);
                    await AnnounceAllAsync(v4Client, v6Client, nics, DefaultTtl, stoppingToken);
                    while (!stoppingToken.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
                        await AnnounceAllAsync(v4Client, v6Client, nics, DefaultTtl, stoppingToken);
                    }
                }
                catch (OperationCanceledException) { }
            }, stoppingToken);

            var tasks = new List<Task>();
            if (v4Client is not null) tasks.Add(ListenLoopAsync(v4Client, isV6: false, nics, stoppingToken));
            if (v6Client is not null) tasks.Add(ListenLoopAsync(v6Client, isV6: true, nics, stoppingToken));
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) { }
        finally
        {
            try
            {
                using var byeCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await AnnounceAllAsync(v4Client, v6Client, nics, ttl: 0, byeCts.Token);
            }
            catch { }
        }
    }

    private UdpClient? TryOpenV4Socket(List<LanNic> nics)
    {
        try
        {
            var client = new UdpClient(AddressFamily.InterNetwork);
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.ExclusiveAddressUse = false;
            // Bind IPAddress.Any:5353 so Winsock delivers inbound multicast 224.0.0.251 packets from all LAN hosts
            client.Client.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
            foreach (var nic in nics)
            {
                try { client.JoinMulticastGroup(MulticastV4, nic.IPv4); }
                catch (Exception ex) { _log.LogDebug(ex, "mDNS IPv4 join failed on {Name}", nic.Name); }
            }
            client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, nics[0].IPv4.GetAddressBytes());
            client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            client.MulticastLoopback = true;
            return client;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "mDNS: could not open IPv4 UDP 5353 socket.");
            return null;
        }
    }

    private UdpClient? TryOpenV6Socket(List<LanNic> nics)
    {
        try
        {
            var v6Indices = nics.Where(n => n.IPv6Index.HasValue).Select(n => n.IPv6Index!.Value).Distinct().ToList();
            if (v6Indices.Count == 0) return null;

            var client = new UdpClient(AddressFamily.InterNetworkV6);
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.ExclusiveAddressUse = false;
            client.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, MdnsPort));
            foreach (var idx in v6Indices)
            {
                try { client.JoinMulticastGroup(idx, MulticastV6); }
                catch (Exception ex) { _log.LogDebug(ex, "mDNS IPv6 join failed on ifIndex {Idx}", idx); }
            }
            client.Client.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastInterface, BitConverter.GetBytes(v6Indices[0]));
            client.Client.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastTimeToLive, 255);
            client.MulticastLoopback = true;
            return client;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "mDNS: IPv6 multicast socket unavailable (continuing with IPv4).");
            return null;
        }
    }

    private List<LanNic> DiscoverLanInterfaces()
    {
        var list = new List<LanNic>();
        if (_explicitIp is not null)
        {
            list.Add(new LanNic("explicit", _explicitIp, IPAddress.Parse("255.255.255.0"), null));
            return list;
        }

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (!nic.SupportsMulticast) continue;

                var label = $"{nic.Name} {nic.Description}";
                if (IsVirtualAdapter(label)) continue;

                var props = nic.GetIPProperties();
                int? v6Idx = null;
                try { v6Idx = props.GetIPv6Properties()?.Index; } catch { }

                foreach (var uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var str = uni.Address.ToString();
                    if (str.StartsWith("127.", StringComparison.Ordinal) ||
                        str.StartsWith("169.254.", StringComparison.Ordinal)) continue;

                    list.Add(new LanNic(nic.Name, uni.Address, uni.IPv4Mask ?? IPAddress.Parse("255.255.255.0"), v6Idx));
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "mDNS: error enumerating network interfaces.");
        }

        return list;
    }

    private static bool IsVirtualAdapter(string text)
    {
        string[] skip = ["vEthernet", "WSL", "Hyper-V", "Docker", "VirtualBox", "VMware", "Loopback", "Npcap", "Tailscale"];
        foreach (var token in skip)
        {
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static IPAddress SelectResponseIp(List<LanNic> nics, IPAddress remote)
    {
        if (remote.AddressFamily == AddressFamily.InterNetwork && nics.Count > 1)
        {
            var rBytes = remote.GetAddressBytes();
            foreach (var nic in nics)
            {
                var iBytes = nic.IPv4.GetAddressBytes();
                var mBytes = nic.Mask.GetAddressBytes();
                bool match = true;
                for (int i = 0; i < 4; i++)
                {
                    if ((rBytes[i] & mBytes[i]) != (iBytes[i] & mBytes[i])) { match = false; break; }
                }
                if (match) return nic.IPv4;
            }
        }
        return nics[0].IPv4;
    }

    private async Task ListenLoopAsync(UdpClient client, bool isV6, List<LanNic> nics, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult rx;
            try
            {
                rx = await client.ReceiveAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            try
            {
                await HandlePacketAsync(client, isV6, nics, rx.Buffer, rx.RemoteEndPoint, ct);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "mDNS: ignored malformed packet from {Ep}", rx.RemoteEndPoint);
            }
        }
    }

    private async Task HandlePacketAsync(
        UdpClient client,
        bool isV6,
        List<LanNic> nics,
        byte[] packet,
        IPEndPoint remote,
        CancellationToken ct)
    {
        if (packet.Length < 12) return;

        var txId = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(0, 2));
        var flags = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2, 2));
        var isResponse = (flags & 0x8000) != 0;
        if (isResponse) return;

        var qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4, 2));
        if (qdCount == 0 || qdCount > 32) return;

        int offset = 12;
        bool wantHostA = false;
        bool wantHostAaaaOnly = false;
        bool wantServicePtr = false;
        bool wantServiceEnum = false;
        bool wantInstance = false;
        bool wantUnicast = remote.Port != MdnsPort;

        for (int i = 0; i < qdCount; i++)
        {
            if (!TryReadName(packet, ref offset, out var qName) || offset + 4 > packet.Length)
                return;

            var qType = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset, 2));
            var qClassRaw = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset + 2, 2));
            offset += 4;

            if ((qClassRaw & 0x8000) != 0) wantUnicast = true;
            var qClass = (ushort)(qClassRaw & 0x7FFF);
            if (qClass != ClassIn && qClass != TypeAny) continue;

            if (qName.Equals(_hostName, StringComparison.OrdinalIgnoreCase))
            {
                if (qType is TypeA or TypeAny) wantHostA = true;
                else if (qType == TypeAaaa) wantHostAaaaOnly = true;
            }
            else if (qName.Equals(_serviceType, StringComparison.OrdinalIgnoreCase))
            {
                if (qType is TypePtr or TypeAny) wantServicePtr = true;
            }
            else if (qName.Equals("_services._dns-sd._udp.local", StringComparison.OrdinalIgnoreCase))
            {
                if (qType is TypePtr or TypeAny) wantServiceEnum = true;
            }
            else if (qName.Equals(_serviceInstance, StringComparison.OrdinalIgnoreCase))
            {
                if (qType is TypeSrv or TypeTxt or TypeAny) wantInstance = true;
            }
        }

        if (!wantHostA && !wantHostAaaaOnly && !wantServicePtr && !wantServiceEnum && !wantInstance)
            return;

        var legacyMode = remote.Port != MdnsPort;
        if (legacyMode && !_allowLegacyUnicast) return;

        var answerIp = SelectResponseIp(nics, remote.Address);
        var replyId = legacyMode ? txId : (ushort)0;
        var questionBytes = legacyMode ? packet.AsSpan(12, offset - 12).ToArray() : [];
        var replyFlags = legacyMode ? (ushort)(0x8400 | (flags & 0x0100)) : (ushort)0x8400;

        var reply = BuildResponse(
            replyId,
            replyFlags,
            answerIp,
            DefaultTtl,
            includeHostA: wantHostA,
            includeHostNsec: !legacyMode && (wantHostA || wantHostAaaaOnly),
            includeServiceEnum: wantServiceEnum,
            includeServicePtr: wantServicePtr,
            includeInstance: wantInstance || wantServicePtr,
            legacyUnicast: legacyMode,
            legacyQdCount: legacyMode ? qdCount : (ushort)0,
            legacyQuestions: questionBytes);

        if (reply.Length == 0) return;

        var target = wantUnicast ? remote : (isV6 ? MulticastEpV6 : MulticastEpV4);
        await client.SendAsync(reply, target, ct);

        if (!IPAddress.IsLoopback(remote.Address) && !nics.Any(n => n.IPv4.Equals(remote.Address)))
        {
            _log.LogInformation("mDNS answered {Host} ({Kind}) from {Remote} -> {Ip} ({Mode})",
                _hostName,
                wantHostA ? "A" : (wantHostAaaaOnly ? "AAAA-NODATA" : "DNS-SD"),
                remote,
                answerIp,
                legacyMode ? "legacy-unicast" : (isV6 ? "IPv6-mcast" : "IPv4-mcast"));
        }
    }

    private async Task AnnounceAllAsync(
        UdpClient? v4Client,
        UdpClient? v6Client,
        List<LanNic> nics,
        uint ttl,
        CancellationToken ct)
    {
        foreach (var nic in nics)
        {
            var packet = BuildResponse(
                txId: 0,
                responseFlags: 0x8400,
                ip: nic.IPv4,
                ttl: ttl,
                includeHostA: true,
                includeHostNsec: ttl > 0,
                includeServiceEnum: true,
                includeServicePtr: true,
                includeInstance: true,
                legacyUnicast: false,
                legacyQdCount: 0,
                legacyQuestions: []);

            if (v4Client is not null)
            {
                try
                {
                    v4Client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, nic.IPv4.GetAddressBytes());
                    await v4Client.SendAsync(packet, MulticastEpV4, ct);
                }
                catch { }
            }

            if (v6Client is not null && nic.IPv6Index.HasValue)
            {
                try
                {
                    v6Client.Client.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.MulticastInterface, BitConverter.GetBytes(nic.IPv6Index.Value));
                    await v6Client.SendAsync(packet, MulticastEpV6, ct);
                }
                catch { }
            }
        }
    }

    private byte[] BuildResponse(
        ushort txId,
        ushort responseFlags,
        IPAddress ip,
        uint ttl,
        bool includeHostA,
        bool includeHostNsec,
        bool includeServiceEnum,
        bool includeServicePtr,
        bool includeInstance,
        bool legacyUnicast,
        ushort legacyQdCount,
        byte[] legacyQuestions)
    {
        var answers = new List<byte[]>();
        var additionals = new List<byte[]>();
        var flushClass = legacyUnicast ? ClassIn : ClassInFlush;
        var effectiveTtl = legacyUnicast ? Math.Min(ttl, 10u) : ttl;

        if (includeHostA)
            answers.Add(BuildARecord(_hostName, ip, effectiveTtl, flushClass));

        if (includeHostNsec)
        {
            var nsec = BuildNsecRecord(_hostName, TypeA, effectiveTtl, flushClass);
            if (!includeHostA) answers.Add(nsec);
            else additionals.Add(nsec);
        }

        if (includeServiceEnum)
            answers.Add(BuildPtrRecord("_services._dns-sd._udp.local", _serviceType, effectiveTtl, ClassIn));

        if (includeServicePtr)
            answers.Add(BuildPtrRecord(_serviceType, _serviceInstance, effectiveTtl, ClassIn));

        if (includeInstance)
        {
            var srv = BuildSrvRecord(_serviceInstance, _hostName, _servicePort, effectiveTtl, flushClass);
            var txt = BuildTxtRecord(_serviceInstance, ["path=/", "app=WebGallery"], effectiveTtl, flushClass);
            if (includeServicePtr)
            {
                additionals.Add(srv);
                additionals.Add(txt);
            }
            else
            {
                answers.Add(srv);
                answers.Add(txt);
            }
            if (!includeHostA)
                additionals.Add(BuildARecord(_hostName, ip, effectiveTtl, flushClass));
        }

        // For legacy unicast AAAA queries, a valid NOERROR/NODATA reply has 0 answers + echoed question
        if (!legacyUnicast && answers.Count == 0 && additionals.Count == 0) return [];

        using var ms = new MemoryStream(512);
        WriteUInt16(ms, txId);
        WriteUInt16(ms, responseFlags);
        WriteUInt16(ms, legacyQdCount);
        WriteUInt16(ms, (ushort)answers.Count);
        WriteUInt16(ms, 0);
        WriteUInt16(ms, (ushort)additionals.Count);

        if (legacyQdCount > 0 && legacyQuestions.Length > 0)
            ms.Write(legacyQuestions);
        foreach (var rr in answers) ms.Write(rr);
        foreach (var rr in additionals) ms.Write(rr);
        return ms.ToArray();
    }

    private static byte[] BuildARecord(string name, IPAddress ip, uint ttl, ushort rrClass) =>
        BuildRecord(name, TypeA, rrClass, ttl, ip.GetAddressBytes());

    private static byte[] BuildPtrRecord(string name, string target, uint ttl, ushort rrClass) =>
        BuildRecord(name, TypePtr, rrClass, ttl, EncodeName(target));

    private static byte[] BuildSrvRecord(string name, string targetHost, ushort port, uint ttl, ushort rrClass)
    {
        using var ms = new MemoryStream();
        WriteUInt16(ms, 0);
        WriteUInt16(ms, 0);
        WriteUInt16(ms, port);
        ms.Write(EncodeName(targetHost));
        return BuildRecord(name, TypeSrv, rrClass, ttl, ms.ToArray());
    }

    private static byte[] BuildTxtRecord(string name, string[] pairs, uint ttl, ushort rrClass)
    {
        using var ms = new MemoryStream();
        foreach (var pair in pairs)
        {
            var bytes = Encoding.UTF8.GetBytes(pair);
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }
        return BuildRecord(name, TypeTxt, rrClass, ttl, ms.ToArray());
    }

    private static byte[] BuildNsecRecord(string name, ushort presentType, uint ttl, ushort rrClass)
    {
        using var ms = new MemoryStream();
        ms.Write(EncodeName(name));
        ms.WriteByte(0);
        ms.WriteByte(1);
        ms.WriteByte((byte)(0x80 >> presentType));
        return BuildRecord(name, TypeNsec, rrClass, ttl, ms.ToArray());
    }

    private static byte[] BuildRecord(string name, ushort type, ushort rrClass, uint ttl, byte[] rdata)
    {
        using var ms = new MemoryStream();
        ms.Write(EncodeName(name));
        WriteUInt16(ms, type);
        WriteUInt16(ms, rrClass);
        WriteUInt32(ms, ttl);
        WriteUInt16(ms, (ushort)rdata.Length);
        ms.Write(rdata);
        return ms.ToArray();
    }

    private static byte[] EncodeName(string name)
    {
        using var ms = new MemoryStream();
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }
        ms.WriteByte(0);
        return ms.ToArray();
    }

    private static bool TryReadName(byte[] packet, ref int offset, out string name)
    {
        var labels = new List<string>();
        int pos = offset;
        bool jumped = false;
        int safety = 0;

        while (pos < packet.Length && safety++ < 64)
        {
            byte len = packet[pos];
            if (len == 0)
            {
                if (!jumped) offset = pos + 1;
                name = string.Join('.', labels);
                return true;
            }
            if ((len & 0xC0) == 0xC0)
            {
                if (pos + 1 >= packet.Length) { name = ""; return false; }
                int ptr = ((len & 0x3F) << 8) | packet[pos + 1];
                if (!jumped) offset = pos + 2;
                pos = ptr;
                jumped = true;
                continue;
            }
            if ((len & 0xC0) != 0) { name = ""; return false; }
            pos++;
            if (pos + len > packet.Length) { name = ""; return false; }
            labels.Add(Encoding.UTF8.GetString(packet, pos, len));
            pos += len;
        }

        name = "";
        return false;
    }

    private static void WriteUInt16(Stream s, ushort val)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buf, val);
        s.Write(buf);
    }

    private static void WriteUInt32(Stream s, uint val)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, val);
        s.Write(buf);
    }
}
