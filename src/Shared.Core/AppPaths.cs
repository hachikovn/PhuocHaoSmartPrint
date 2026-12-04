using System.Security.AccessControl;
using System.Security.Principal;

namespace Shared.Core;

public static class AppPaths
{
    public static string GetServerDataRoot()
    {
        var env = Environment.GetEnvironmentVariable("PHUOCHAO_SERVER_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env))
        {
            Directory.CreateDirectory(env);
            return Path.GetFullPath(env);
        }

        return ResolveWritableRoot("Server");
    }

    public static string GetClientDataRoot()
    {
        var env = Environment.GetEnvironmentVariable("PHUOCHAO_CLIENT_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env))
        {
            Directory.CreateDirectory(env);
            return Path.GetFullPath(env);
        }

        return ResolveWritableRoot("Client");
    }

    private static string ResolveWritableRoot(string roleFolder)
    {
        var programData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "PhuocHaoSmartPrint",
            roleFolder);

        try
        {
            Directory.CreateDirectory(programData);
            var probe = Path.Combine(programData, $".probe_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return programData;
        }
        catch
        {
            var localAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PhuocHaoSmartPrint",
                roleFolder);
            Directory.CreateDirectory(localAppData);
            return localAppData;
        }
    }

    public static string GetServerMachineBridgeDirectory()
    {
        var env = Environment.GetEnvironmentVariable("PHUOCHAO_SERVER_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env))
        {
            var bridgeEnv = Path.Combine(Path.GetFullPath(env), "AdminBridge");
            Directory.CreateDirectory(bridgeEnv);
            return bridgeEnv;
        }

        var programDataBridge = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "PhuocHaoSmartPrint",
            "Server",
            "AdminBridge");

        try
        {
            var dirInfo = Directory.CreateDirectory(programDataBridge);
            if (OperatingSystem.IsWindows())
            {
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                var flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

                security.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                    FileSystemRights.ReadAndExecute, flags, PropagationFlags.None, AccessControlType.Allow));

                dirInfo.SetAccessControl(security);
            }
            return programDataBridge;
        }
        catch
        {
            if (Directory.Exists(programDataBridge))
                return programDataBridge;

            var fallback = Path.Combine(GetServerDataRoot(), "AdminBridge");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    public static string EnsureRestrictedDirectory(string path)
    {
        var full = Path.GetFullPath(path);
        var dirInfo = Directory.CreateDirectory(full);

        if (OperatingSystem.IsWindows())
        {
            try
            {
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

                var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var authUsersSid = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
                var currentSid = WindowsIdentity.GetCurrent().User;

                var flags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
                // Allow local interactive users to coordinate with LocalSystem Client/Server services on the same machine
                if (full.Contains(Path.Combine("PhuocHaoSmartPrint", "Client"), StringComparison.OrdinalIgnoreCase))
                {
                    security.AddAccessRule(new FileSystemAccessRule(authUsersSid, FileSystemRights.Modify, flags, PropagationFlags.None, AccessControlType.Allow));
                }
                if (currentSid is not null)
                {
                    security.AddAccessRule(new FileSystemAccessRule(currentSid, FileSystemRights.Modify, flags, PropagationFlags.None, AccessControlType.Allow));
                }

                dirInfo.SetAccessControl(security);
            }
            catch
            {
                // Best-effort ACL restriction when running under constrained user contexts
            }
        }

        return full;
    }

    public static string EnsureSafeChildPath(string baseDirectory, string relativeOrFileName)
    {
        if (string.IsNullOrWhiteSpace(relativeOrFileName))
            throw new ArgumentException("Tên tệp không hợp lệ.", nameof(relativeOrFileName));

        if (relativeOrFileName.Contains("..", StringComparison.Ordinal) ||
            Path.IsPathRooted(relativeOrFileName))
        {
            throw new UnauthorizedAccessException("Phát hiện đường dẫn không an toàn (Path Traversal).");
        }

        var safeName = SanitizeFileName(Path.GetFileName(relativeOrFileName));
        var baseFull = Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var combined = Path.GetFullPath(Path.Combine(baseFull, safeName));

        if (!combined.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Đường dẫn tệp vượt ra ngoài thư mục cho phép.");
        }

        return combined;
    }

    public static string SanitizeFileName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return "Tai_lieu_in.pdf";

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(rawName.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
            return "Tai_lieu_in.pdf";

        return cleaned.Length > 140 ? cleaned[..140] : cleaned;
    }
}
