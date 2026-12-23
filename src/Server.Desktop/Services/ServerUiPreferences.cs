using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using Shared.Core;

namespace Server.Desktop.Services;

public sealed class ServerUiPreferences
{
    public bool StartWithWindows { get; set; } = true;
    public bool HideToTrayOnClose { get; set; } = true;
    public bool HasCompletedFirstInstall { get; set; } = false;

    private static string GetPrefsPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PhuocHaoSmartPrint",
            "ServerDesktop");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "ui-preferences.json");
    }

    public static ServerUiPreferences Load()
    {
        try
        {
            var path = GetPrefsPath();
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<ServerUiPreferences>(File.ReadAllText(path)) ?? new ServerUiPreferences();
            }
        }
        catch { }
        return new ServerUiPreferences();
    }

    public void Save()
    {
        try
        {
            var path = GetPrefsPath();
            File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            ApplyStartupRegistry(StartWithWindows);
        }
        catch { }
    }

    public static void ApplyStartupRegistry(bool enable)
    {
        if (!OperatingSystem.IsWindows()) return;
        const string subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        const string valName = "PhuocHaoSmartPrintServer";
        try
        {
            bool hklmExists = false;
            try
            {
                using var hklmRead = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
                hklmExists = hklmRead?.GetValue(valName) is not null;
            }
            catch { }

            using var hkcu = Registry.CurrentUser.OpenSubKey(subKey, writable: true);
            if (enable)
            {
                if (hklmExists)
                {
                    // Avoid duplicate HKLM + HKCU autostart launches at Windows logon!
                    hkcu?.DeleteValue(valName, throwOnMissingValue: false);
                }
                else if (hkcu is not null)
                {
                    var exe = Path.Combine(AppContext.BaseDirectory, "PhuocHao.PrintServer.Desktop.exe");
                    if (File.Exists(exe))
                        hkcu.SetValue(valName, $"\"{exe}\" --autostart");
                }
            }
            else
            {
                hkcu?.DeleteValue(valName, throwOnMissingValue: false);
                try
                {
                    using var hklmWrite = Registry.LocalMachine.OpenSubKey(subKey, writable: true);
                    hklmWrite?.DeleteValue(valName, throwOnMissingValue: false);
                }
                catch { }
            }
        }
        catch { }
    }
}
