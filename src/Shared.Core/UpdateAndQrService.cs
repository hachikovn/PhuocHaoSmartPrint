using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using QRCoder;
using Shared.Contracts;

namespace Shared.Core;

public static class SupportContactHelper
{
    private static byte[]? _cachedQrPng;

    public static byte[] GetZaloQrPngBytes(int pixelsPerModule = 10)
    {
        if (_cachedQrPng is not null)
            return _cachedQrPng;

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(BrandConstants.ZaloSupportUrl, QRCodeGenerator.ECCLevel.Q);
        using var pngQr = new PngByteQRCode(data);
        // Official Phước Hào Royal Blue (#20409A -> RGB 32, 64, 154) on crisp white background
        _cachedQrPng = pngQr.GetGraphic(pixelsPerModule, new byte[] { 32, 64, 154, 255 }, new byte[] { 255, 255, 255, 255 });
        return _cachedQrPng;
    }

    public static void OpenZaloSupportInBrowser() =>
        OpenUrlSafely(BrandConstants.ZaloSupportUrl);

    public static void OpenUrlSafely(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore if browser launch fails in restricted session
        }
    }
}

public static class AppUpdateService
{
    public static async Task<UpdateCheckResultDto> CheckForUpdatesAsync(
        bool isServerRole,
        HttpClient? lanServerClient = null,
        CancellationToken ct = default)
    {
        var currentVerStr = BrandConstants.CurrentVersion;
        var currentVer = ParseSemVer(currentVerStr);

        // 1. For Clients: first check paired LAN Print Server (works offline without Internet!)
        if (!isServerRole && lanServerClient is not null)
        {
            try
            {
                using var ctsLan = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ctsLan.CancelAfter(TimeSpan.FromSeconds(4));
                var lanManifest = await lanServerClient.GetFromJsonAsync<ReleaseManifestDto>("api/v1/updates/manifest", ctsLan.Token);
                if (lanManifest is not null && ParseSemVer(lanManifest.Version) > currentVer)
                {
                    var dlUrl = !string.IsNullOrWhiteSpace(lanManifest.ClientInstallerUrl)
                        ? lanManifest.ClientInstallerUrl
                        : null;
                    return new UpdateCheckResultDto(
                        true,
                        currentVerStr,
                        lanManifest.Version,
                        lanManifest.ReleaseNotesVi,
                        dlUrl,
                        lanManifest.ClientInstallerSha256,
                        lanManifest.ReleasePageUrl,
                        "Máy chủ LAN nội bộ");
                }
            }
            catch
            {
                // Fallback to GitHub check
            }
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PhuocHaoSmartPrint", currentVerStr));

        // 2. Check GitHub Releases API (/releases/latest)
        try
        {
            using var ghResp = await http.GetAsync(BrandConstants.GitHubReleasesApiUrl, ct);
            if (ghResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await ghResp.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                var tagName = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "").TrimStart('v', 'V') : "";
                if (ParseSemVer(tagName) > currentVer)
                {
                    var notes = root.TryGetProperty("body", out var b) ? (b.GetString() ?? "") : "";
                    var htmlUrl = root.TryGetProperty("html_url", out var h) ? (h.GetString() ?? BrandConstants.GitHubReleasesPageUrl) : BrandConstants.GitHubReleasesPageUrl;
                    string expectedAssetName = isServerRole ? "PhuocHao-PrintServer-Setup.exe" : "PhuocHao-PrintClient-Setup.exe";
                    string? assetUrl = null;

                    if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var asset in assets.EnumerateArray())
                        {
                            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                            if (string.Equals(name, expectedAssetName, StringComparison.OrdinalIgnoreCase) &&
                                asset.TryGetProperty("browser_download_url", out var dl))
                            {
                                assetUrl = dl.GetString();
                                break;
                            }
                        }
                    }

                    return new UpdateCheckResultDto(
                        true,
                        currentVerStr,
                        tagName,
                        string.IsNullOrWhiteSpace(notes) ? $"Phiên bản mới v{tagName} đã sẵn sàng trên GitHub." : notes,
                        assetUrl,
                        null,
                        htmlUrl,
                        "GitHub Releases");
                }
            }
        }
        catch
        {
            // Fallback to raw release-manifest.json
        }

        // 3. Check raw release-manifest.json on GitHub main branch
        try
        {
            var rawManifest = await http.GetFromJsonAsync<ReleaseManifestDto>(
                $"{BrandConstants.GitHubRawManifestUrl}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}", ct);

            if (rawManifest is not null && ParseSemVer(rawManifest.Version) > currentVer)
            {
                var directUrl = isServerRole ? rawManifest.ServerInstallerUrl : rawManifest.ClientInstallerUrl;
                var sha = isServerRole ? rawManifest.ServerInstallerSha256 : rawManifest.ClientInstallerSha256;
                return new UpdateCheckResultDto(
                    true,
                    currentVerStr,
                    rawManifest.Version,
                    rawManifest.ReleaseNotesVi,
                    string.IsNullOrWhiteSpace(directUrl) ? null : directUrl,
                    sha,
                    string.IsNullOrWhiteSpace(rawManifest.ReleasePageUrl) ? BrandConstants.GitHubReleasesPageUrl : rawManifest.ReleasePageUrl,
                    "GitHub Manifest");
            }
        }
        catch
        {
            // Offline LAN without Internet — normal operation, no error noise
        }

        return new UpdateCheckResultDto(
            false,
            currentVerStr,
            currentVerStr,
            "Bạn đang sử dụng phiên bản mới nhất.",
            null,
            null,
            BrandConstants.GitHubReleasesPageUrl,
            "Current");
    }

    public static async Task<(bool LaunchedInstaller, string MessageVi)> DownloadAndLaunchUpdateAsync(
        UpdateCheckResultDto update,
        HttpClient? lanServerClient = null,
        IProgress<int>? percentProgress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.DirectInstallerDownloadUrl))
        {
            SupportContactHelper.OpenUrlSafely(update.ReleasePageUrl);
            return (false, "Đã mở trang tải bản cập nhật chính thức trên trình duyệt.");
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "PhuocHaoSmartPrint_Updates");
        Directory.CreateDirectory(tempDir);

        var fileName = update.DirectInstallerDownloadUrl.Contains("Server", StringComparison.OrdinalIgnoreCase)
            ? $"PhuocHao-PrintServer-Setup-{update.LatestVersion}.exe"
            : $"PhuocHao-PrintClient-Setup-{update.LatestVersion}.exe";
        var targetFile = AppPaths.EnsureSafeChildPath(tempDir, fileName);

        HttpClient? ownedHttp = null;
        try
        {
            HttpClient clientToUse;
            if (lanServerClient is not null && !update.DirectInstallerDownloadUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                clientToUse = lanServerClient;
            }
            else
            {
                ownedHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
                ownedHttp.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("PhuocHaoSmartPrint", BrandConstants.CurrentVersion));
                clientToUse = ownedHttp;
            }

            using var resp = await clientToUse.GetAsync(update.DirectInstallerDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                SupportContactHelper.OpenUrlSafely(update.ReleasePageUrl);
                return (false, "Không tải trực tiếp được tệp cài đặt — đã mở trang phát hành trên trình duyệt.");
            }

            var totalBytes = resp.Content.Headers.ContentLength ?? -1L;
            await using (var netStream = await resp.Content.ReadAsStreamAsync(ct))
            await using (var fs = new FileStream(targetFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;
                    if (totalBytes > 0)
                    {
                        percentProgress?.Report((int)Math.Clamp(downloaded * 100 / totalBytes, 0, 100));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(update.ExpectedSha256))
            {
                var actualSha = await Sha256Helper.ComputeFileSha256Async(targetFile, ct);
                if (!string.Equals(actualSha, update.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(targetFile);
                    return (false, "Mã kiểm tra toàn vẹn SHA-256 của bản cập nhật không khớp — đã hủy để bảo đảm an toàn.");
                }
            }

            // Launch Inno Setup installer in streamlined silent upgrade mode (/SILENT /CLOSEAPPLICATIONS)
            Process.Start(new ProcessStartInfo(targetFile)
            {
                Arguments = "/SILENT /CLOSEAPPLICATIONS",
                UseShellExecute = true
            });

            return (true, $"Đã tải xong bản v{update.LatestVersion} và khởi chạy trình nâng cấp!");
        }
        catch (Exception ex)
        {
            return (false, $"Lỗi khi tải bản cập nhật: {ex.Message}");
        }
        finally
        {
            ownedHttp?.Dispose();
        }
    }

    public static Version ParseSemVer(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new Version(0, 0, 0);

        var clean = raw.Trim().TrimStart('v', 'V').Split('-', '+')[0];
        return Version.TryParse(clean, out var v) ? v : new Version(0, 0, 0);
    }
}
