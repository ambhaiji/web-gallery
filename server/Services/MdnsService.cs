using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace WebGallery.Services;

/// <summary>
/// Zero-dependency RFC 6762 (mDNS) + RFC 6763 (DNS-SD) responder.
/// Broadcasts & answers queries for `<hostname>.local` (default: `webgallery.local`)
/// and `_https._tcp.local` on multicast group 224.0.0.251:5353 across active physical LAN IPv4 interfaces.
///
/// Virtual/tunnel adapters (WSL, Hyper-V, Docker, VirtualBox, VMware, Loopback, APIPA) are excluded
/// by default so phones on the LAN always receive the reachable LAN IPv4 address.
/// </summary>
public sealed class MdnsService : BackgroundService
{
    private static readonly IPAddress MulticastAddr = IPAddress.Parse("224.0.0.251");
    private static readonly IPEndPoint MulticastEp = new(MulticastAddr, 5353);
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

    private readonly string _hostName;      // e.g. "webgallery.local"
    private readonly string _serviceType;   // "_https._tcp.local" or "_http._tcp.local"
    private readonly string _serviceInstance; // "Web Gallery._https._tcp.local"
    private readonly ushort _servicePort;
    private readonly IPAddress? _explicitIp;
    private readonly ILogger<MdnsService> _log;

    private sealed record InterfaceSocket(string Name, IPAddress Address, IPAddress Mask, UdpClient Client);

    public string HostName => _hostName;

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
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var sockets = OpenInterfaceSockets();
        if (sockets.Count == 0)
        {
            _log.LogWarning("mDNS: no eligible IPv4 LAN interfaces found; {Host} will not be broadcast.", _hostName);
            return;
        }

        _log.LogInformation("mDNS active: advertising {Host} -> {Ips} (service {Svc} port {Port})",
            _hostName,
            string.Join(", ", sockets.Select(s => $"{s.Address} ({s.Name})")),
            _serviceType,
            _servicePort);

        try
        {
            // RFC 6762 §8.3: initial unsolicited announcements (0s, 1s, 3s)
            await AnnounceAllAsync(sockets, DefaultTtl, stoppingToken);
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1000, stoppingToken);
                    await AnnounceAllAsync(sockets, DefaultTtl, stoppingToken);
                    await Task.Delay(2000, stoppingToken);
                    await AnnounceAllAsync(sockets, DefaultTtl, stoppingToken);
                }
                catch (OperationCanceledException) { }
            }, stoppingToken);

            // Listen on every bound LAN socket concurrently
            var tasks = sockets.Select(s => ListenLoopAsync(s, stoppingToken)).ToArray();
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) { }
        finally
        {
            // RFC 6762 §10.1: send TTL=0 goodbye packet so LAN devices drop cached entries immediately
            try
            {
                using var byeCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await AnnounceAllAsync(sockets, ttl: 0, byeCts.Token);
            }
            catch { }

            foreach (var s in sockets)
            {
                try { s.Client.Dispose(); } catch { }
            }
        }
    }

    private List<InterfaceSocket> OpenInterfaceSockets()
    {
        var result = new List<InterfaceSocket>();
        var candidates = DiscoverLanInterfaces();

        foreach (var (name, ip, mask) in candidates)
        {
            try
            {
                var client = new UdpClient();
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                client.ExclusiveAddressUse = false;
                client.Client.Bind(new IPEndPoint(ip, MdnsPort));
                client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, ip.GetAddressBytes());
                client.JoinMulticastGroup(MulticastAddr, ip);
                client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                client.MulticastLoopback = true;
                result.Add(new InterfaceSocket(name, ip, mask, client));
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "mDNS: could not bind interface {Name} ({Ip})", name, ip);
            }
        }

        // Fallback: single IPAddress.Any listener if per-IP bind failed
        if (result.Count == 0 && candidates.Count > 0)
        {
            try
            {
                var primary = candidates[0];
                var client = new UdpClient();
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                client.ExclusiveAddressUse = false;
                client.Client.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
                foreach (var (_, ip, _) in candidates)
                {
                    try { client.JoinMulticastGroup(MulticastAddr, ip); } catch { }
                }
                client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                client.MulticastLoopback = true;
                result.Add(new InterfaceSocket(primary.Name, primary.Address, primary.Mask, client));
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "mDNS: failed to bind UDP port 5353.");
            }
        }

        return result;
    }

    private List<(string Name, IPAddress Address, IPAddress Mask)> DiscoverLanInterfaces()
    {
        var list = new List<(string, IPAddress, IPAddress)>();
        if (_explicitIp is not null)
        {
            list.Add(("explicit", _explicitIp, IPAddress.Parse("255.255.255.0")));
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

                foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var str = uni.Address.ToString();
                    if (str.StartsWith("127.", StringComparison.Ordinal) ||
                        str.StartsWith("169.254.", StringComparison.Ordinal)) continue;

                    list.Add((nic.Name, uni.Address, uni.IPv4Mask ?? IPAddress.Parse("255.255.255.0")));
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

    private async Task ListenLoopAsync(InterfaceSocket iface, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult rx;
            try
            {
                rx = await iface.Client.ReceiveAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            try
            {
                await HandlePacketAsync(iface, rx.Buffer, rx.RemoteEndPoint, ct);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "mDNS: ignored malformed packet from {Ep}", rx.RemoteEndPoint);
            }
        }
    }

    private async Task HandlePacketAsync(InterfaceSocket iface, byte[] packet, IPEndPoint remote, CancellationToken ct)
    {
        if (packet.Length < 12) return;

        var txId = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(0, 2));
        var flags = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2, 2));
        var isResponse = (flags & 0x8000) != 0;
        if (isResponse) return; // ignore responses from other hosts

        var qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4, 2));
        if (qdCount == 0 || qdCount > 32) return;

        int offset = 12;
        bool wantHostA = false;
        bool wantHostAaaaOnly = false;
        bool wantServicePtr = false;
        bool wantServiceEnum = false;
        bool wantInstance = false;
        bool wantUnicast = remote.Port != MdnsPort; // RFC 6762 §6.7 legacy one-shot unicast query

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
        var replyId = legacyMode ? txId : (ushort)0;
        var reply = BuildResponse(
            replyId,
            iface.Address,
            DefaultTtl,
            includeHostA: wantHostA,
            includeHostNsec: wantHostA || wantHostAaaaOnly,
            includeServiceEnum: wantServiceEnum,
            includeServicePtr: wantServicePtr,
            includeInstance: wantInstance || wantServicePtr,
            legacyUnicast: legacyMode);

        if (reply.Length == 0) return;

        var target = wantUnicast ? remote : MulticastEp;
        await iface.Client.SendAsync(reply, target, ct);
    }

    private async Task AnnounceAllAsync(List<InterfaceSocket> sockets, uint ttl, CancellationToken ct)
    {
        foreach (var s in sockets)
        {
            var packet = BuildResponse(
                txId: 0,
                ip: s.Address,
                ttl: ttl,
                includeHostA: true,
                includeHostNsec: ttl > 0,
                includeServiceEnum: true,
                includeServicePtr: true,
                includeInstance: true,
                legacyUnicast: false);

            try { await s.Client.SendAsync(packet, MulticastEp, ct); }
            catch { }
        }
    }

    private byte[] BuildResponse(
        ushort txId,
        IPAddress ip,
        uint ttl,
        bool includeHostA,
        bool includeHostNsec,
        bool includeServiceEnum,
        bool includeServicePtr,
        bool includeInstance,
        bool legacyUnicast)
    {
        var answers = new List<byte[]>();
        var additionals = new List<byte[]>();
        var flushClass = legacyUnicast ? ClassIn : ClassInFlush;
        var effectiveTtl = legacyUnicast ? Math.Min(ttl, 10u) : ttl;

        if (includeHostA)
            answers.Add(BuildARecord(_hostName, ip, effectiveTtl, flushClass));

        // RFC 6762 §6.1: negative NSEC record proving only Type A exists for webgallery.local
        // Prevents 2–5s AAAA lookup stalls on iOS Safari & Windows 11.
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

        if (answers.Count == 0 && additionals.Count == 0) return [];

        using var ms = new MemoryStream(512);
        WriteUInt16(ms, txId);
        WriteUInt16(ms, 0x8400); // QR=1 (response), AA=1 (authoritative)
        WriteUInt16(ms, 0);      // QDCOUNT=0 (RFC 6762 §6)
        WriteUInt16(ms, (ushort)answers.Count);
        WriteUInt16(ms, 0);      // NSCOUNT=0
        WriteUInt16(ms, (ushort)additionals.Count);

        foreach (var rr in answers) ms.Write(rr);
        foreach (var rr in additionals) ms.Write(rr);
        return ms.ToArray();
    }

    private static byte[] BuildARecord(string name, IPAddress ip, uint ttl, ushort rrClass)
    {
        var rdata = ip.GetAddressBytes();
        return BuildRecord(name, TypeA, rrClass, ttl, rdata);
    }

    private static byte[] BuildPtrRecord(string name, string target, uint ttl, ushort rrClass)
    {
        return BuildRecord(name, TypePtr, rrClass, ttl, EncodeName(target));
    }

    private static byte[] BuildSrvRecord(string name, string targetHost, ushort port, uint ttl, ushort rrClass)
    {
        using var ms = new MemoryStream();
        WriteUInt16(ms, 0);    // priority
        WriteUInt16(ms, 0);    // weight
        WriteUInt16(ms, port); // port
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
        // Type Bit Map: window block 0, bitmap length 1 byte, bit for Type A (type 1 -> bit 6 of byte 0 = 0x40)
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
