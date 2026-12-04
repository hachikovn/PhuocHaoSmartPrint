using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using Shared.Core;

namespace Server.Desktop.Services;

public sealed class ServerUiPreferences
{
    public bool StartWithWindows { get; set; } = true;
    public bool HideToTrayOnClose { get; set; } = true;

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
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            const string valName = "PhuocHaoSmartPrintServer";
            if (enable)
            {
                var exe = Path.Combine(AppContext.BaseDirectory, "PhuocHao.PrintServer.Desktop.exe");
                if (File.Exists(exe))
                    key.SetValue(valName, $"\"{exe}\" --autostart");
            }
            else
            {
                key.DeleteValue(valName, throwOnMissingValue: false);
            }
        }
        catch { }
    }
}
