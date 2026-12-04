using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Serilog;
using Shared.Contracts;
using Shared.Core;

namespace Client.VirtualPrinter;

/// <summary>
/// Primary production Virtual Printer capture provider using Windows's signed inbox "Microsoft Print To PDF" v4 pipeline
/// routed directly to loopback TCP RAW port 127.0.0.1:19100 (zero Save-As prompt, full vector PDF 1.7 + Spooler metadata).
/// </summary>
public sealed class TcpPdfVirtualPrinterProvider : IPrintCaptureProvider
{
    private readonly string _spoolDirectory;
    private readonly string _deviceId;
    private readonly int _port;
    private readonly SpoolerJobMetadataWatcher _metadataWatcher;
    private readonly ILogger _logger;
    private readonly ConcurrentQueue<SpooledJobHint> _recentHints = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private Task? _spoolPollTask;

    public string ProviderName => "TcpSpooledPdfCaptureProvider";
    public bool IsRunning => _cts is not null && !_cts.IsCancellationRequested;
    public int ListeningPort => _port;

    public event Func<CapturedJobMetadataDto, Task>? JobCaptured;

    public TcpPdfVirtualPrinterProvider(
        string spoolDirectory,
        string deviceId,
        ILogger logger,
        int port = BrandConstants.VirtualPrinterTcpPort,
        string virtualPrinterName = BrandConstants.VirtualPrinterName)
    {
        _spoolDirectory = AppPaths.EnsureRestrictedDirectory(spoolDirectory);
        _deviceId = deviceId;
        _port = port;
        _logger = logger;
        _metadataWatcher = new SpoolerJobMetadataWatcher(virtualPrinterName);
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        if (IsRunning) return Task.CompletedTask;

        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, false);
        _listener.Start(backlog: 32);

        _spoolPollTask = Task.Run(() => PollSpoolerHintsLoopAsync(_cts.Token), CancellationToken.None);
        _acceptLoopTask = Task.Run(() => AcceptConnectionsLoopAsync(_cts.Token), CancellationToken.None);

        _logger.Information("Máy in ảo lắng nghe luồng PDF cục bộ tại 127.0.0.1:{Port}", _port);
        return Task.CompletedTask;
    }

    private async Task PollSpoolerHintsLoopAsync(CancellationToken ct)
    {
        int lastJobId = -1;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var hint = _metadataWatcher.TryReadActiveOrRecentJob();
                if (hint is not null && hint.WindowsJobId != lastJobId)
                {
                    lastJobId = hint.WindowsJobId;
                    _recentHints.Enqueue(hint);
                    while (_recentHints.Count > 32)
                        _recentHints.TryDequeue(out _);
                }
            }
            catch
            {
                // Ignore transient spooler busy errors
            }

            await Task.Delay(120, ct).ConfigureAwait(false);
        }
    }

    private async Task AcceptConnectionsLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                var tcpClient = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleIncomingSpooledPdfAsync(tcpClient, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    _logger.Warning(ex, "Lỗi tạm thời khi nhận kết nối từ Windows Spooler.");
                    await Task.Delay(250, ct).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task HandleIncomingSpooledPdfAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            var jobId = Guid.NewGuid();
            var hint = _metadataWatcher.TryReadActiveOrRecentJob();
            if (hint is null && _recentHints.TryDequeue(out var queuedHint) &&
                (DateTimeOffset.UtcNow - queuedHint.ObservedAtUtc).TotalSeconds < 15)
            {
                hint = queuedHint;
            }

            var pdfPath = AppPaths.EnsureSafeChildPath(_spoolDirectory, $"{jobId:N}.pdf");
            try
            {
                await using (var networkStream = client.GetStream())
                await using (var fileStream = new FileStream(pdfPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    await networkStream.CopyToAsync(fileStream, ct);
                    await fileStream.FlushAsync(ct);
                }

                var (isValid, errVi) = Sha256Helper.ValidatePdfFile(pdfPath);
                if (!isValid)
                {
                    _logger.Warning("Từ chối luồng in không phải PDF hợp lệ (JobId={JobId}): {Reason}", jobId, errVi);
                    TryDeleteFile(pdfPath);
                    return;
                }

                var sha256 = await Sha256Helper.ComputeFileSha256Async(pdfPath, ct);
                var inspection = PdfDocumentService.InspectPdf(pdfPath);
                var fileInfo = new FileInfo(pdfPath);

                var userName = hint?.UserName ?? Environment.UserName;
                var sessionId = hint?.SessionId ?? SpoolerJobMetadataWatcher.ResolveUserSessionId(userName);
                var docName = hint?.DocumentName ?? $"Tai_lieu_{DateTime.Now:HHmmss}.pdf";

                var captured = new CapturedJobMetadataDto(
                    jobId,
                    _deviceId,
                    userName,
                    sessionId,
                    Environment.MachineName,
                    docName,
                    pdfPath,
                    fileInfo.Length,
                    sha256,
                    inspection.PageCount,
                    inspection.FirstPageWidthMm,
                    inspection.FirstPageHeightMm,
                    inspection.SourceOrientation,
                    DateTimeOffset.UtcNow);

                _logger.Information(
                    "Đã tiếp nhận lệnh in từ máy in ảo: JobId={JobId}, User={User}, Pages={Pages}, Size={SizeBytes}B",
                    jobId,
                    userName,
                    inspection.PageCount,
                    fileInfo.Length);

                if (JobCaptured is not null)
                {
                    await JobCaptured.Invoke(captured);
                }
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Lỗi khi tiếp nhận luồng dữ liệu từ máy in ảo (JobId={JobId}).", jobId);
                TryDeleteFile(pdfPath);
            }
        }
    }

    public Task<(bool Healthy, string StatusVi)> CheckHealthAsync(CancellationToken ct = default)
    {
        if (!IsRunning)
            return Task.FromResult((false, "Bộ thu nhận máy in ảo đang dừng."));

        var reg = VirtualPrinterRegistrationManager.InspectRegistration();
        if (!reg.IsRegistered)
            return Task.FromResult((false, reg.MessageVi));

        return Task.FromResult((true, $"Máy in ảo '{BrandConstants.VirtualPrinterName}' đang hoạt động bình thường trên cổng {_port}."));
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (_cts is null) return;
        await _cts.CancelAsync();
        _listener?.Stop();
        if (_acceptLoopTask is not null)
        {
            try { await _acceptLoopTask; } catch { }
        }
        _cts.Dispose();
        _cts = null;
        _listener = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
