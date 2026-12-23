using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Shared.Contracts;
using Shared.Core;

namespace Shared.Networking;

public static class ExponentialBackoff
{
    public static TimeSpan ComputeDelay(int consecutiveFailures, int baseMs = 1000, int maxMs = 30_000)
    {
        var exp = Math.Min(6, Math.Max(0, consecutiveFailures));
        var raw = Math.Min(maxMs, baseMs * (1 << exp));
        var jitter = Random.Shared.Next(0, Math.Max(100, raw / 5));
        return TimeSpan.FromMilliseconds(Math.Min(maxMs, raw + jitter));
    }
}

public sealed class PinnedServerHttpClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _pinnedThumbprintSha256;

    public string BaseUrl { get; }
    public string PinnedThumbprintSha256 => _pinnedThumbprintSha256;

    public PinnedServerHttpClient(string baseUrl, string pinnedThumbprintSha256, string? bearerToken = null, TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(pinnedThumbprintSha256))
            throw new ArgumentException("Bắt buộc phải có mã vân tay chứng chỉ SHA-256 của Server để xác thực TLS.", nameof(pinnedThumbprintSha256));

        BaseUrl = baseUrl.TrimEnd('/');
        _pinnedThumbprintSha256 = NormalizeThumbprint(pinnedThumbprintSha256);

        var handler = CreatePinnedHandler(_pinnedThumbprintSha256);
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri(BaseUrl + "/"),
            Timeout = timeout ?? TimeSpan.FromSeconds(30)
        };

        if (!string.IsNullOrWhiteSpace(bearerToken))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }
    }

    public static HttpClientHandler CreatePinnedHandler(string expectedSha256Thumbprint)
    {
        var expected = NormalizeThumbprint(expectedSha256Thumbprint);
        return new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, sslErrors) =>
            {
                if (sslErrors == System.Net.Security.SslPolicyErrors.None)
                    return true;

                if (cert is null)
                    return false;

                using var x509 = new X509Certificate2(cert);
                Span<byte> hash = stackalloc byte[32];
                if (!x509.TryGetCertHash(HashAlgorithmName.SHA256, hash, out _))
                    return false;

                var actual = Convert.ToHexString(hash).ToUpperInvariant();
                return CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(actual),
                    System.Text.Encoding.ASCII.GetBytes(expected));
            }
        };
    }

    /// <summary>
    /// Probes a Server's TLS certificate SHA-256 fingerprint during first-time Pairing ONLY so the user/pairing code can pin it.
    /// </summary>
    public static async Task<(bool Reachable, string? CertThumbprintSha256, ServerInfoDto? PublicInfo, string? ErrorVi)> ProbeServerForPairingAsync(
        string baseUrl,
        CancellationToken ct = default)
    {
        string? observedThumbprint = null;
        try
        {
            using var probeHandler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    using var x509 = new X509Certificate2(cert);
                    Span<byte> hash = stackalloc byte[32];
                    if (x509.TryGetCertHash(HashAlgorithmName.SHA256, hash, out _))
                    {
                        observedThumbprint = Convert.ToHexString(hash).ToUpperInvariant();
                        return true;
                    }
                    return false;
                }
            };

            using var probeClient = new HttpClient(probeHandler)
            {
                BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
                Timeout = TimeSpan.FromSeconds(6)
            };

            var info = await probeClient.GetFromJsonAsync<ServerInfoDto>("api/v1/server/info", ct);
            if (info is null || string.IsNullOrWhiteSpace(observedThumbprint))
                return (false, null, null, "Máy chủ không trả về thông tin định danh hợp lệ.");

            if (!string.Equals(info.CertThumbprintSha256, observedThumbprint, StringComparison.OrdinalIgnoreCase))
                return (false, null, null, "Phát hiện sai lệch vân tay chứng chỉ TLS (nghi vấn tấn công trung gian MITM).");

            return (true, observedThumbprint, info, null);
        }
        catch (Exception ex)
        {
            return (false, null, null, $"Không thể kết nối tới máy chủ '{baseUrl}': {ex.Message}");
        }
    }

    /// <summary>
    /// Verifies a previously paired Server at candidateBaseUrl:
    /// 1) If ServerId and pinned CertThumbprintSha256 already match, succeeds immediately.
    /// 2) If ServerId matches while Server rotated its self-signed TLS cert (e.g. across upgrades),
    ///    performs a zero-knowledge mutual HMAC proof over SHA-256(AccessToken) so genuine paired
    ///    Clients auto-update the pinned certificate with zero user re-pairing and zero token exposure.
    /// </summary>
    public static async Task<(bool Verified, string? VerifiedThumbprintSha256, ServerInfoDto? ServerInfo)> VerifyPairedServerOrRebindCertAsync(
        string candidateBaseUrl,
        string clientDeviceId,
        string expectedServerId,
        string? currentPinnedThumbprintSha256,
        string rawAccessToken,
        CancellationToken ct = default)
    {
        var (reachable, observedThumb, info, _) = await ProbeServerForPairingAsync(candidateBaseUrl, ct);
        if (!reachable || info is null || string.IsNullOrWhiteSpace(observedThumb))
            return (false, null, null);

        if (!string.Equals(info.ServerId, expectedServerId, StringComparison.OrdinalIgnoreCase))
            return (false, null, null);

        if (!string.IsNullOrWhiteSpace(currentPinnedThumbprintSha256) &&
            string.Equals(NormalizeThumbprint(observedThumb), NormalizeThumbprint(currentPinnedThumbprintSha256), StringComparison.OrdinalIgnoreCase))
        {
            return (true, NormalizeThumbprint(observedThumb), info);
        }

        try
        {
            var tokenHashHex = Sha256Helper.ComputeBytesSha256(Encoding.UTF8.GetBytes(rawAccessToken));
            var nonce = Sha256Helper.GenerateSecureToken(24);
            var clientProof = HmacRebindProofHelper.ComputeClientProofHex(
                tokenHashHex,
                clientDeviceId,
                info.ServerId,
                observedThumb,
                nonce);

            using var tempPinned = new PinnedServerHttpClient(candidateBaseUrl, observedThumb, timeout: TimeSpan.FromSeconds(6));
            var req = new VerifyClientRebindRequest(clientDeviceId, nonce, observedThumb, clientProof);
            using var resp = await tempPinned.RawClient.PostAsJsonAsync("api/v1/clients/verify-rebind", req, ct);
            if (!resp.IsSuccessStatusCode)
                return (false, null, null);

            var body = await resp.Content.ReadFromJsonAsync<VerifyClientRebindResponse>(cancellationToken: ct);
            if (body is null || !body.Verified || string.IsNullOrWhiteSpace(body.ServerHmacProofHex))
                return (false, null, null);

            var expectedServerProof = HmacRebindProofHelper.ComputeServerProofHex(
                tokenHashHex,
                clientDeviceId,
                info.ServerId,
                observedThumb,
                nonce);

            if (!HmacRebindProofHelper.FixedTimeHexEquals(expectedServerProof, body.ServerHmacProofHex))
                return (false, null, null);

            return (true, NormalizeThumbprint(observedThumb), info);
        }
        catch
        {
            return (false, null, null);
        }
    }

    public HttpClient RawClient => _http;

    public HubConnection BuildSignalRConnection(string? bearerToken)
    {
        var pinned = _pinnedThumbprintSha256;
        return new HubConnectionBuilder()
            .WithUrl($"{BaseUrl}/hubs/print", options =>
            {
                if (!string.IsNullOrWhiteSpace(bearerToken))
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(bearerToken);
                }
                options.HttpMessageHandlerFactory = _ => CreatePinnedHandler(pinned);
            })
            .WithAutomaticReconnect(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(20) })
            .Build();
    }

    public async Task<SubmitPrintJobResponse> SubmitPrintJobAsync(
        SubmitPrintJobMetadataDto metadata,
        string pdfFilePath,
        CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        var metaJson = JsonSerializer.Serialize(metadata);
        form.Add(new StringContent(metaJson, System.Text.Encoding.UTF8, "application/json"), "metadata");

        await using var fs = new FileStream(pdfFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var streamContent = new StreamContent(fs, 81920);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(streamContent, "document", Path.GetFileName(pdfFilePath));

        using var response = await _http.PostAsync("api/v1/jobs", form, ct);
        if (!response.IsSuccessStatusCode)
        {
            var errBody = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Máy chủ từ chối lệnh in ({(int)response.StatusCode}): {errBody}", null, response.StatusCode);
        }

        var result = await response.Content.ReadFromJsonAsync<SubmitPrintJobResponse>(cancellationToken: ct);
        return result ?? throw new InvalidOperationException("Phản hồi từ máy chủ rỗng.");
    }

    private static string NormalizeThumbprint(string raw) =>
        raw.Replace(":", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();

    public void Dispose() => _http.Dispose();
}
