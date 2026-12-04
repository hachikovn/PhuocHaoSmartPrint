using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Shared.Core;

public static class Sha256Helper
{
    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string ComputeBytesSha256(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string GenerateSecureToken(int byteCount = 32)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    public static (bool IsValid, string? ErrorVi) ValidatePdfFile(string filePath, long maxAllowedBytes = 100L * 1024 * 1024)
    {
        if (!File.Exists(filePath))
            return (false, "Không tìm thấy tệp tài liệu in.");

        var fi = new FileInfo(filePath);
        if (fi.Length < 16)
            return (false, "Tệp tài liệu rỗng hoặc chưa hoàn tất kết xuất.");

        if (fi.Length > maxAllowedBytes)
            return (false, $"Dung lượng tài liệu ({fi.Length / (1024 * 1024)} MB) vượt quá giới hạn cho phép ({maxAllowedBytes / (1024 * 1024)} MB).");

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[8];
        var read = fs.Read(header);
        if (read < 5 || !header[..5].SequenceEqual("%PDF-"u8))
            return (false, "Định dạng tài liệu không hợp lệ (chỉ chấp nhận dữ liệu PDF chuẩn từ máy in ảo).");

        var tailLen = (int)Math.Min(1024, fs.Length);
        fs.Seek(-tailLen, SeekOrigin.End);
        Span<byte> tail = stackalloc byte[tailLen];
        var tailRead = fs.Read(tail);
        var tailText = Encoding.ASCII.GetString(tail[..tailRead]);
        if (!tailText.Contains("%%EOF", StringComparison.Ordinal))
            return (false, "Dữ liệu tài liệu PDF bị cắt cụt hoặc hỏng trong quá trình truyền tải (thiếu %%EOF).");

        return (true, null);
    }
}

public static class DpapiSecretStore
{
    private static readonly byte[] Entropy = "PhuocHaoSmartPrint.DPAPI.v1"u8.ToArray();
    private static readonly byte[] MachineEntropy = "PhuocHaoSmartPrint.MachineDPAPI.v1"u8.ToArray();

    public static void SaveSecret(string filePath, string plainText) =>
        SaveSecretCore(filePath, plainText, DataProtectionScope.CurrentUser, Entropy);

    public static string? LoadSecret(string filePath) =>
        LoadSecretCore(filePath, DataProtectionScope.CurrentUser, Entropy);

    /// <summary>
    /// Encrypts a secret using LocalMachine DPAPI scope so a LocalSystem Windows Service
    /// and a local interactive Desktop Administrator console on the same host can share it safely.
    /// </summary>
    public static void SaveMachineSecret(string filePath, string plainText)
    {
        SaveSecretCore(filePath, plainText, DataProtectionScope.LocalMachine, MachineEntropy);
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var fi = new FileInfo(filePath);
                var fs = fi.GetAccessControl();
                fs.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.AuthenticatedUserSid, null),
                    System.Security.AccessControl.FileSystemRights.Read,
                    System.Security.AccessControl.AccessControlType.Allow));
                fi.SetAccessControl(fs);
            }
            catch
            {
                // Best-effort read ACL for local desktop console
            }
        }
    }

    public static string? LoadMachineSecret(string filePath) =>
        LoadSecretCore(filePath, DataProtectionScope.LocalMachine, MachineEntropy);

    private static void SaveSecretCore(string filePath, string plainText, DataProtectionScope scope, byte[] entropy)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var raw = Encoding.UTF8.GetBytes(plainText);
        if (OperatingSystem.IsWindows())
        {
            var encrypted = ProtectedData.Protect(raw, entropy, scope);
            File.WriteAllBytes(filePath, encrypted);
        }
        else
        {
            File.WriteAllBytes(filePath, raw);
        }
    }

    private static string? LoadSecretCore(string filePath, DataProtectionScope scope, byte[] entropy)
    {
        if (!File.Exists(filePath))
            return null;

        try
        {
            var encrypted = File.ReadAllBytes(filePath);
            if (OperatingSystem.IsWindows())
            {
                var raw = ProtectedData.Unprotect(encrypted, entropy, scope);
                return Encoding.UTF8.GetString(raw);
            }
            return Encoding.UTF8.GetString(encrypted);
        }
        catch
        {
            return null;
        }
    }
}

public static class DeviceIdentityProvider
{
    public static string GetOrCreateDeviceId(string dataRoot)
    {
        var idFile = Path.Combine(dataRoot, "device_identity.txt");
        if (File.Exists(idFile))
        {
            var existing = File.ReadAllText(idFile).Trim();
            if (!string.IsNullOrWhiteSpace(existing))
                return existing;
        }

        Directory.CreateDirectory(dataRoot);
        var machineHash = Sha256Helper.ComputeBytesSha256(Encoding.UTF8.GetBytes($"{Environment.MachineName}|{Environment.OSVersion}"))[..12];
        var deviceId = $"PH-{Environment.MachineName.ToUpperInvariant()}-{machineHash}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        File.WriteAllText(idFile, deviceId);
        return deviceId;
    }
}

public static class SelfSignedTlsCertManager
{
    public static (X509Certificate2 Certificate, string ThumbprintSha256) GetOrCreateServerCertificate(string serverDataRoot, string serverId)
    {
        var certDir = AppPaths.EnsureRestrictedDirectory(Path.Combine(serverDataRoot, "Security"));
        var pfxPath = Path.Combine(certDir, "server-tls.pfx");
        var pwdPath = Path.Combine(certDir, "server-tls.pwd");

        var pwd = DpapiSecretStore.LoadSecret(pwdPath);
        if (File.Exists(pfxPath) && !string.IsNullOrWhiteSpace(pwd))
        {
            try
            {
                var loaded = X509CertificateLoader.LoadPkcs12FromFile(
                    pfxPath,
                    pwd,
                    X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.UserKeySet);

                if (loaded.NotAfter > DateTime.UtcNow.AddDays(15))
                {
                    return (loaded, GetSha256Thumbprint(loaded));
                }
                loaded.Dispose();
            }
            catch
            {
                // Regenerate if corrupted or unreadable under new user account
            }
        }

        pwd = Sha256Helper.GenerateSecureToken(24);
        DpapiSecretStore.SaveSecret(pwdPath, pwd);

        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(
            $"CN=PhuocHaoSmartPrintServer, OU={serverId}, O=Phuoc Hao Co. Ltd",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, // Server Authentication
            critical: false));

        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName("localhost");
        sanBuilder.AddDnsName(Environment.MachineName);
        sanBuilder.AddIpAddress(IPAddress.Loopback);
        sanBuilder.AddIpAddress(IPAddress.IPv6Loopback);
        foreach (var ip in NetworkAddressHelper.GetLocalIPv4Addresses())
        {
            if (IPAddress.TryParse(ip, out var parsed))
                sanBuilder.AddIpAddress(parsed);
        }
        req.CertificateExtensions.Add(sanBuilder.Build());

        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(5));
        var pfxBytes = ephemeral.Export(X509ContentType.Pfx, pwd);
        File.WriteAllBytes(pfxPath, pfxBytes);

        var cert = X509CertificateLoader.LoadPkcs12(
            pfxBytes,
            pwd,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.UserKeySet);

        return (cert, GetSha256Thumbprint(cert));
    }

    public static string GetSha256Thumbprint(X509Certificate2 cert)
    {
        Span<byte> hash = stackalloc byte[32];
        cert.TryGetCertHash(HashAlgorithmName.SHA256, hash, out _);
        return Convert.ToHexString(hash).ToUpperInvariant();
    }
}

public static class NetworkAddressHelper
{
    public static IReadOnlyList<string> GetLocalIPv4Addresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ua.Address))
                    {
                        var ipStr = ua.Address.ToString();
                        // Exclude link-local APIPA 169.254.x.x addresses
                        if (!ipStr.StartsWith("169.254.", StringComparison.Ordinal))
                        {
                            list.Add(ipStr);
                        }
                    }
                }
            }
        }
        catch
        {
            // Ignore interface enumeration errors
        }

        if (list.Count == 0)
            list.Add("127.0.0.1");

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
