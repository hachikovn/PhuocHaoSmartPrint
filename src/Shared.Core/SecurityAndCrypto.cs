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

    public static string ProtectMachineString(string plainText)
    {
        var raw = Encoding.UTF8.GetBytes(plainText);
        if (OperatingSystem.IsWindows())
        {
            var enc = ProtectedData.Protect(raw, MachineEntropy, DataProtectionScope.LocalMachine);
            return Convert.ToBase64String(enc);
        }
        return Convert.ToBase64String(raw);
    }

    public static string? UnprotectMachineString(string? protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64))
            return null;

        try
        {
            var bytes = Convert.FromBase64String(protectedBase64);
            if (OperatingSystem.IsWindows())
            {
                var raw = ProtectedData.Unprotect(bytes, MachineEntropy, DataProtectionScope.LocalMachine);
                return Encoding.UTF8.GetString(raw);
            }
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }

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

public static class HmacRebindProofHelper
{
    public static string ComputeClientProofHex(
        string tokenSha256Hex,
        string deviceId,
        string serverId,
        string certThumbprintSha256,
        string clientNonce) =>
        ComputeDomainHmacHex("PH-REBIND-CLIENT-V1", tokenSha256Hex, deviceId, serverId, certThumbprintSha256, clientNonce);

    public static string ComputeServerProofHex(
        string tokenSha256Hex,
        string deviceId,
        string serverId,
        string certThumbprintSha256,
        string clientNonce) =>
        ComputeDomainHmacHex("PH-REBIND-SERVER-V1", tokenSha256Hex, deviceId, serverId, certThumbprintSha256, clientNonce);

    public static bool FixedTimeHexEquals(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;

        var normA = a.Trim().ToLowerInvariant();
        var normB = b.Trim().ToLowerInvariant();
        if (normA.Length != normB.Length)
            return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(normA),
            Encoding.ASCII.GetBytes(normB));
    }

    private static string ComputeDomainHmacHex(
        string domainTag,
        string tokenSha256Hex,
        string deviceId,
        string serverId,
        string certThumbprintSha256,
        string clientNonce)
    {
        var keyBytes = Encoding.UTF8.GetBytes(tokenSha256Hex.Trim().ToLowerInvariant());
        var normThumb = certThumbprintSha256.Replace(":", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        var msg = $"{domainTag}|{deviceId.Trim().ToUpperInvariant()}|{serverId.Trim().ToUpperInvariant()}|{normThumb}|{clientNonce.Trim()}";
        var hmac = HMACSHA256.HashData(keyBytes, Encoding.UTF8.GetBytes(msg));
        return Convert.ToHexString(hmac).ToLowerInvariant();
    }
}

public static class SelfSignedTlsCertManager
{
    public static (X509Certificate2 Certificate, string ThumbprintSha256) GetOrCreateServerCertificate(string serverDataRoot, string serverId)
    {
        var certDir = AppPaths.EnsureRestrictedDirectory(Path.Combine(serverDataRoot, "Security"));
        var pfxPath = Path.Combine(certDir, "server-tls.pfx");
        var machinePwdPath = Path.Combine(certDir, "server-tls.machine.pwd");
        var legacyPwdPath = Path.Combine(certDir, "server-tls.pwd");

        var pwd = DpapiSecretStore.LoadMachineSecret(machinePwdPath);
        if (string.IsNullOrWhiteSpace(pwd))
        {
            pwd = DpapiSecretStore.LoadSecret(legacyPwdPath);
            if (!string.IsNullOrWhiteSpace(pwd))
            {
                // Migrate legacy user-scoped password to LocalMachine DPAPI so Windows Service upgrades never regenerate TLS cert!
                try { DpapiSecretStore.SaveMachineSecret(machinePwdPath, pwd); } catch { }
            }
        }

        if (File.Exists(pfxPath) && !string.IsNullOrWhiteSpace(pwd))
        {
            var existingCert = TryLoadPersistentPkcs12FromFile(pfxPath, pwd);
            if (existingCert is not null)
            {
                if (existingCert.NotAfter > DateTime.UtcNow.AddDays(7))
                {
                    return (existingCert, GetSha256Thumbprint(existingCert));
                }
                existingCert.Dispose();
            }
        }

        pwd = Sha256Helper.GenerateSecureToken(24);
        DpapiSecretStore.SaveMachineSecret(machinePwdPath, pwd);
        try { DpapiSecretStore.SaveSecret(legacyPwdPath, pwd); } catch { }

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

        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(10));
        var pfxBytes = ephemeral.Export(X509ContentType.Pfx, pwd);
        File.WriteAllBytes(pfxPath, pfxBytes);

        var cert = TryLoadPersistentPkcs12FromBytes(pfxBytes, pwd);
        return (cert, GetSha256Thumbprint(cert));
    }

    private static X509Certificate2? TryLoadPersistentPkcs12FromFile(string pfxPath, string pwd)
    {
        X509KeyStorageFlags[] candidates =
        {
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.MachineKeySet,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.DefaultKeySet,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet
        };

        foreach (var flags in candidates)
        {
            try
            {
                return X509CertificateLoader.LoadPkcs12FromFile(pfxPath, pwd, flags);
            }
            catch
            {
                // Try next key storage scope
            }
        }

        return null;
    }

    private static X509Certificate2 TryLoadPersistentPkcs12FromBytes(byte[] pfxBytes, string pwd)
    {
        X509KeyStorageFlags[] candidates =
        {
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.MachineKeySet,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.DefaultKeySet,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet
        };

        foreach (var flags in candidates)
        {
            try
            {
                return X509CertificateLoader.LoadPkcs12(pfxBytes, pwd, flags);
            }
            catch
            {
                // Try next key storage scope
            }
        }

        return X509CertificateLoader.LoadPkcs12(pfxBytes, pwd, X509KeyStorageFlags.Exportable);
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
    private static readonly string[] VirtualAdapterKeywords =
    {
        "vmware", "virtualbox", "vbox", "vethernet", "wsl", "hyper-v",
        "docker", "loopback", "tailscale", "zerotier", "radmin", "hamachi", "npcap"
    };

    public static IReadOnlyList<string> GetLocalIPv4Addresses()
    {
        var scored = new List<(string Ip, int Priority)>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                var ipProps = ni.GetIPProperties();
                bool hasIpv4Gateway = ipProps.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g.Address));

                string meta = $"{ni.Name} {ni.Description}";
                bool isVirtualAdapter = VirtualAdapterKeywords.Any(k =>
                    meta.Contains(k, StringComparison.OrdinalIgnoreCase));

                foreach (var ua in ipProps.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ua.Address))
                    {
                        var ipStr = ua.Address.ToString();
                        if (ipStr.StartsWith("169.254.", StringComparison.Ordinal))
                            continue;

                        // Priority 0: Real physical LAN/Wi-Fi with gateway (e.g. 192.168.100.139)
                        // Priority 1: Real physical LAN/Wi-Fi without gateway
                        // Priority 2: Virtual / Secondary adapters (VMware VMnet, WSL 172.x, Hyper-V)
                        int priority = !isVirtualAdapter && hasIpv4Gateway ? 0
                            : !isVirtualAdapter ? 1
                            : 2;
                        scored.Add((ipStr, priority));
                    }
                }
            }
        }
        catch
        {
            // Ignore interface enumeration errors
        }

        if (scored.Count == 0)
            return new[] { "127.0.0.1" };

        return scored
            .OrderBy(x => x.Priority)
            .Select(x => x.Ip)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
