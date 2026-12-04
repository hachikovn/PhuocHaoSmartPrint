using System.Diagnostics;
using System.IO;
using System.Windows;
using Client.Service;
using Client.Service.Data;
using Microsoft.EntityFrameworkCore;
using Shared.Core;

namespace Client.Desktop;

public partial class App : Application
{
    private ClientRuntimeEngine? _engine;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            MessageBox.Show(
                $"Đã xảy ra lỗi giao diện:\n{args.Exception.Message}",
                "Phước Hào Smart Print Client",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        };

        // Delegate to Client.Tray.exe when colocated so clicking [X] always hides cleanly to the System Tray!
        var trayExe = Path.Combine(AppContext.BaseDirectory, "PhuocHao.PrintClient.Tray.exe");
        if (File.Exists(trayExe))
        {
            Process.Start(new ProcessStartInfo(trayExe)
            {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false
            });
            Shutdown();
            return;
        }

        var dataRoot = AppPaths.GetClientDataRoot();
        var logger = LoggingConfigurator.CreateLogger(dataRoot, "client-desktop");
        var options = new DbContextOptionsBuilder<ClientDbContext>()
            .UseSqlite($"Data Source={Path.Combine(dataRoot, "client.db")};Cache=Shared")
            .Options;

        _engine = new ClientRuntimeEngine(new SimpleClientDbFactory(options), logger, dataRoot);
        await _engine.StartAsync(hostVirtualPrinterListeners: false, hostNamedPipeServer: false);

        var win = new ClientSettingsAndQueueWindow(_engine) { HideOnCloseInsteadOfDestroy = false };
        win.Closed += (_, _) => Shutdown();
        win.Show();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_engine is not null) await _engine.DisposeAsync();
        base.OnExit(e);
    }

    private sealed class SimpleClientDbFactory(DbContextOptions<ClientDbContext> options) : IDbContextFactory<ClientDbContext>
    {
        public ClientDbContext CreateDbContext() => new(options);
    }
}
