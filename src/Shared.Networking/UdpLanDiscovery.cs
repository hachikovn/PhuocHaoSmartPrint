using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Shared.Contracts;
using Shared.Core;

namespace Shared.Networking;

public static class DiscoveryProtocol
{
    public const string RequestMagic = "PH_SMARTPRINT_DISCOVER_REQ_V1";
    public const string ResponseMagic = "PH_SMARTPRINT_DISCOVER_RES_V1";
}

public sealed class UdpDiscoveryResponder : IDisposable
{
    private readonly int _udpPort;
    private readonly Func<LanDiscoveryBeaconDto> _beaconFactory;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public UdpDiscoveryResponder(int udpPort, Func<LanDiscoveryBeaconDto> beaconFactory)
    {
        _udpPort = udpPort;
        _beaconFactory = beaconFactory;
    }

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _udp = new UdpClient();
        _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _udp.Client.Bind(new IPEndPoint(IPAddress.Any, _udpPort));
        _loopTask = Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _udp is not null)
        {
            try
            {
                var received = await _udp.ReceiveAsync(ct);
                var json = Encoding.UTF8.GetString(received.Buffer);
                var req = JsonSerializer.Deserialize<LanDiscoveryRequestDto>(json);
                if (req is null || !string.Equals(req.MagicHeader, DiscoveryProtocol.RequestMagic, StringComparison.Ordinal))
                    continue;

                var beacon = _beaconFactory() with { EchoNonce = req.Nonce };
                if (!string.IsNullOrWhiteSpace(req.ExpectedServerId) &&
                    !string.Equals(req.ExpectedServerId, beacon.ServerId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(beacon));
                await _udp.SendAsync(payload, received.RemoteEndPoint, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _udp?.Dispose();
        _cts?.Dispose();
        _cts = null;
        _udp = null;
    }
}

public static class UdpDiscoveryLocator
{
    public static async Task<IReadOnlyList<DiscoveredServerEndpoint>> DiscoverServersAsync(
        string clientDeviceId,
        int udpPort = BrandConstants.DefaultDiscoveryUdpPort,
        string? expectedServerId = null,
        string? expectedCertThumbprint = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var waitTime = timeout ?? TimeSpan.FromMilliseconds(1600);
        var nonce = Random.Shared.NextInt64(100_000, long.MaxValue);
        var req = new LanDiscoveryRequestDto(DiscoveryProtocol.RequestMagic, clientDeviceId, expectedServerId, nonce);
        var reqBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(req));

        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        if (OperatingSystem.IsWindows())
        {
            // Disable Winsock SIO_UDP_CONNRESET (-1744830452) so ICMP Port Unreachable on 127.0.0.1
            // never aborts ReceiveAsync while waiting for LAN broadcast responses!
            const int SIO_UDP_CONNRESET = -1744830452;
            try { udp.Client.IOControl((IOControlCode)SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null); } catch { }
        }

        try { await udp.SendAsync(reqBytes, new IPEndPoint(IPAddress.Broadcast, udpPort), ct); } catch { }
        try { await udp.SendAsync(reqBytes, new IPEndPoint(IPAddress.Loopback, udpPort), ct); } catch { }

        // Also send subnet directed broadcasts for multi-NIC machines
        foreach (var localIp in NetworkAddressHelper.GetLocalIPv4Addresses())
        {
            if (IPAddress.TryParse(localIp, out var ip))
            {
                var octets = ip.GetAddressBytes();
                octets[3] = 255;
                try
                {
                    await udp.SendAsync(reqBytes, new IPEndPoint(new IPAddress(octets), udpPort), ct);
                }
                catch
                {
                    // Ignore subnet broadcast error if restricted
                }
            }
        }

        var results = new Dictionary<string, DiscoveredServerEndpoint>(StringComparer.OrdinalIgnoreCase);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(waitTime);

        while (!timeoutCts.IsCancellationRequested)
        {
            try
            {
                var res = await udp.ReceiveAsync(timeoutCts.Token);
                var beacon = JsonSerializer.Deserialize<LanDiscoveryBeaconDto>(Encoding.UTF8.GetString(res.Buffer));
                if (beacon is null ||
                    !string.Equals(beacon.MagicHeader, DiscoveryProtocol.ResponseMagic, StringComparison.Ordinal) ||
                    beacon.EchoNonce != nonce)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(expectedServerId) &&
                    !string.Equals(expectedServerId, beacon.ServerId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(expectedCertThumbprint) &&
                    !string.Equals(expectedCertThumbprint, beacon.CertThumbprintSha256, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var senderIp = res.RemoteEndPoint.Address.ToString();
                var baseUri = $"https://{senderIp}:{beacon.HttpsPort}";
                results[beacon.ServerId] = new DiscoveredServerEndpoint(
                    beacon.ServerId,
                    beacon.ServerName,
                    baseUri,
                    senderIp,
                    beacon.HttpsPort,
                    beacon.CertThumbprintSha256,
                    beacon.Version);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                continue;
            }
            catch
            {
                continue;
            }
        }

        if (results.Count == 0)
        {
            // Fallback: fast parallel TCP port 5443 subnet probe when router/firewall blocks UDP broadcast!
            var tcpFound = await ScanLocalSubnetsTcpAsync(
                BrandConstants.DefaultServerHttpsPort,
                expectedServerId,
                expectedCertThumbprint,
                ct);
            foreach (var item in tcpFound)
                results[item.ServerId] = item;
        }

        return results.Values.ToList();
    }

    public static async Task<IReadOnlyList<DiscoveredServerEndpoint>> ScanLocalSubnetsTcpAsync(
        int httpsPort = BrandConstants.DefaultServerHttpsPort,
        string? expectedServerId = null,
        string? expectedCertThumbprint = null,
        CancellationToken ct = default)
    {
        var candidateIps = new List<string>();
        foreach (var localIp in NetworkAddressHelper.GetLocalIPv4Addresses())
        {
            var parts = localIp.Split('.');
            if (parts.Length != 4) continue;
            var prefix = $"{parts[0]}.{parts[1]}.{parts[2]}.";
            // Check .1 (common host/gateway) first, then full /24
            candidateIps.Add(prefix + "1");
            for (int host = 2; host <= 254; host++)
            {
                var candidate = prefix + host;
                if (!string.Equals(candidate, localIp, StringComparison.Ordinal))
                    candidateIps.Add(candidate);
            }
        }

        var distinctCandidates = candidateIps.Distinct(StringComparer.Ordinal).ToList();
        var openHosts = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var gate = new SemaphoreSlim(48, 48);

        var probeTasks = distinctCandidates.Select(async ip =>
        {
            await gate.WaitAsync(ct);
            try
            {
                using var tcp = new TcpClient();
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(320);
                await tcp.ConnectAsync(ip, httpsPort, connectCts.Token);
                openHosts.Add(ip);
            }
            catch
            {
                // Port closed or host unreachable
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(probeTasks);

        var verified = new List<DiscoveredServerEndpoint>();
        foreach (var ip in openHosts)
        {
            var url = $"https://{ip}:{httpsPort}";
            var (ok, thumb, info, _) = await PinnedServerHttpClient.ProbeServerForPairingAsync(url, ct);
            if (!ok || info is null || string.IsNullOrWhiteSpace(thumb))
                continue;

            if (!string.IsNullOrWhiteSpace(expectedServerId) &&
                !string.Equals(expectedServerId, info.ServerId, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.IsNullOrWhiteSpace(expectedCertThumbprint) &&
                !string.Equals(expectedCertThumbprint, thumb, StringComparison.OrdinalIgnoreCase))
                continue;

            verified.Add(new DiscoveredServerEndpoint(
                info.ServerId,
                info.ServerName,
                url,
                ip,
                httpsPort,
                thumb,
                info.Version));
        }

        return verified;
    }
}

public sealed record DiscoveredServerEndpoint(
    string ServerId,
    string ServerName,
    string BaseHttpsUrl,
    string HostOrIp,
    int HttpsPort,
    string CertThumbprintSha256,
    string Version);
