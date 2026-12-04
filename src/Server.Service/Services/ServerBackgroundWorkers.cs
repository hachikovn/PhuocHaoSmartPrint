using Shared.Contracts;
using Shared.Core;
using Shared.Networking;

namespace Server.Service.Services;

public sealed class PrintQueueWorkerService : BackgroundService
{
    private readonly ServerCoreOrchestrator _orchestrator;
    private readonly Serilog.ILogger _logger;

    public PrintQueueWorkerService(ServerCoreOrchestrator orchestrator, Serilog.ILogger logger)
    {
        _orchestrator = orchestrator;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.Information("PrintQueueWorkerService đã khởi chạy.");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _orchestrator.ProcessNextQueuedJobAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Lỗi vòng lặp xử lý hàng đợi in trên Server.");
                await Task.Delay(1000, stoppingToken);
            }
        }
    }
}

public sealed class ServerHealthAndDiscoveryWorkerService : BackgroundService
{
    private readonly ServerCoreOrchestrator _orchestrator;
    private readonly Serilog.ILogger _logger;
    private readonly int _httpsPort;
    private readonly int _udpPort;
    private readonly bool _enableUdpListener;

    public ServerHealthAndDiscoveryWorkerService(
        ServerCoreOrchestrator orchestrator,
        Serilog.ILogger logger,
        int httpsPort,
        int udpPort,
        bool enableUdpListener)
    {
        _orchestrator = orchestrator;
        _logger = logger;
        _httpsPort = httpsPort;
        _udpPort = udpPort;
        _enableUdpListener = enableUdpListener;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        UdpDiscoveryResponder? responder = null;
        if (_enableUdpListener)
        {
            try
            {
                responder = new UdpDiscoveryResponder(_udpPort, () => new LanDiscoveryBeaconDto(
                    DiscoveryProtocol.ResponseMagic,
                    _orchestrator.ServerId,
                    $"{Environment.MachineName} - Phước Hào Print Server",
                    BrandConstants.CompanyName,
                    "1.0.0",
                    _httpsPort,
                    _orchestrator.CertThumbprintSha256,
                    NetworkAddressHelper.GetLocalIPv4Addresses(),
                    0,
                    DateTimeOffset.UtcNow));
                responder.Start();
                _logger.Information("UDP LAN Discovery Responder đang hoạt động trên cổng {Port}", _udpPort);
            }
            catch (Exception ex)
            {
                _logger.Warning(ex, "Không thể mở cổng UDP Discovery {Port} (có thể đang chạy phiên bản khác).", _udpPort);
            }
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
                    await _orchestrator.RunDiagnosticsAndAutoHealAsync(allowAutoHeal: true, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Warning(ex, "Lỗi tạm thời trong Health Monitor định kỳ.");
                }
            }
        }
        finally
        {
            responder?.Dispose();
        }
    }
}
