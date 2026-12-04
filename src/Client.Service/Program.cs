using Client.Service;
using Client.Service.Data;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Shared.Contracts;
using Shared.Core;

var builder = Host.CreateApplicationBuilder(args);

var dataRoot = AppPaths.GetClientDataRoot();
var logger = LoggingConfigurator.CreateLogger(dataRoot, "client-service");
Log.Logger = logger;

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = BrandConstants.ClientServiceName;
});
builder.Services.AddSerilog(logger);

var dbPath = Path.Combine(dataRoot, "client.db");
builder.Services.AddDbContextFactory<ClientDbContext>(opt =>
    opt.UseSqlite($"Data Source={dbPath};Cache=Shared"));

builder.Services.AddSingleton<Serilog.ILogger>(logger);
builder.Services.AddSingleton(sp => new ClientRuntimeEngine(
    sp.GetRequiredService<IDbContextFactory<ClientDbContext>>(),
    logger,
    dataRoot));

builder.Services.AddHostedService<ClientBackgroundServiceHost>();

var host = builder.Build();
host.Run();

public sealed class ClientBackgroundServiceHost : BackgroundService
{
    private readonly ClientRuntimeEngine _engine;

    public ClientBackgroundServiceHost(ClientRuntimeEngine engine)
    {
        _engine = engine;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _engine.StartAsync(hostVirtualPrinterListeners: true, hostNamedPipeServer: true, ct: stoppingToken);
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        finally
        {
            await _engine.DisposeAsync();
        }
    }
}
