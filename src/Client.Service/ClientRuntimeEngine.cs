using System.Net.Http.Json;
using System.Text.Json;
using Client.Service.Data;
using Client.VirtualPrinter;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using Shared.Contracts;
using Shared.Core;
using Shared.Networking;

namespace Client.Service;

public sealed record PrintersFetchResult(
    IReadOnlyList<PrinterInfoDto> Printers,
    bool IsFromOfflineCache,
    DateTimeOffset? CacheTimestampUtc,
    string? WarningMessageVi);

public sealed record ClientQueueRowDto(
    Guid JobId,
    DateTimeOffset CreatedAtUtc,
    string DocumentName,
    string TargetPrinterName,
    int SourcePageCount,
    PrintJobStatus Status,
    string StatusTextVi,
    string? ErrorMessageVi,
    bool IsOnServer);

public sealed class ClientRuntimeEngine : IAsyncDisposable
{
    private readonly IDbContextFactory<ClientDbContext> _dbFactory;
    private readonly Serilog.ILogger _logger;
    private readonly SemaphoreSlim _uploadSignal = new(0, int.MaxValue);
    private readonly string _tokenSecretPath;

    private TcpPdfVirtualPrinterProvider? _tcpCapture;
    private IppLoopbackCaptureProvider? _ippCapture;
    private NamedPipeIpcServer? _ipcServer;
    private PinnedServerHttpClient? _apiClient;
    private HubConnection? _hubConnection;
    private CancellationTokenSource? _cts;
    private Task? _heartbeatLoopTask;
    private Task? _uploadLoopTask;

    public string DataRoot { get; }
    public string SpoolDirectory { get; }
    public string DeviceId { get; private set; } = "";
    public bool IsConnectedToServer { get; private set; }
    public TrayStatusState CurrentTrayState { get; private set; } = TrayStatusState.DisconnectedOrError;
    public string ConnectionSummaryVi { get; private set; } = "Chưa kết nối máy chủ";
    public UpdateCheckResultDto? LatestUpdateResult { get; private set; }

    public event Action<CapturedJobMetadataDto>? JobCapturedForInteractiveUi;
    public event Action<TrayStatusState, string>? ConnectionStateChanged;
    public event Action<string, string, DiagnosticSeverity>? ToastNotificationRequested;
    public event Action<PrintJobDto>? ServerJobUpdated;
    public event Action? QueueChanged;
    public event Action<UpdateCheckResultDto>? UpdateAvailableDetected;

    public ClientRuntimeEngine(IDbContextFactory<ClientDbContext> dbFactory, Serilog.ILogger logger, string dataRoot)
    {
        _dbFactory = dbFactory;
        _logger = logger;
        DataRoot = dataRoot;
        SpoolDirectory = AppPaths.EnsureRestrictedDirectory(Path.Combine(dataRoot, "Spool"));
        var secDir = AppPaths.EnsureRestrictedDirectory(Path.Combine(dataRoot, "Security"));
        _tokenSecretPath = Path.Combine(secDir, "client-bearer.token");
    }

    public async Task StartAsync(
        bool hostVirtualPrinterListeners = true,
        bool hostNamedPipeServer = true,
        int tcpCapturePort = BrandConstants.VirtualPrinterTcpPort,
        int ippCapturePort = BrandConstants.VirtualPrinterIppPort,
        CancellationToken ct = default)
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();

        await using (var db = await _dbFactory.CreateDbContextAsync(ct))
        {
            await db.Database.EnsureCreatedAsync(ct);
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
            try
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE Settings ADD COLUMN PairedServerHostName TEXT;", ct);
            }
            catch { }
            try
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE Settings ADD COLUMN EnableSmartDocumentMemory INTEGER NOT NULL DEFAULT 1;", ct);
            }
            catch { }
            try
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE Settings ADD COLUMN DocumentSmartProfilesJson TEXT NOT NULL DEFAULT '[]';", ct);
            }
            catch { }

            var settings = await db.Settings.FirstOrDefaultAsync(ct);
            if (settings is null)
            {
                DeviceId = DeviceIdentityProvider.GetOrCreateDeviceId(DataRoot);
                settings = new ClientSettingsEntity
                {
                    Id = 1,
                    DeviceId = DeviceId,
                    AutoDiscoverLan = true,
                    EnableToastNotifications = true,
                    StartWithWindows = true,
                    EnableFastPrintMode = false
                };
                db.Settings.Add(settings);
                await db.SaveChangesAsync(ct);
            }
            else
            {
                DeviceId = settings.DeviceId;
            }

            // Recover any interrupted Uploading jobs back to PendingUpload (Idempotent retry safe!)
            var stuckUploads = await db.LocalJobs.Where(j => j.Status == PrintJobStatus.Uploading).ToListAsync(ct);
            foreach (var su in stuckUploads)
                su.Status = PrintJobStatus.PendingUpload;
            if (stuckUploads.Count > 0)
                await db.SaveChangesAsync(ct);
        }

        if (hostVirtualPrinterListeners)
        {
            await VirtualPrinterRegistrationManager.EnsureRegisteredAsync(
                BrandConstants.VirtualPrinterName,
                BrandConstants.VirtualPrinterTcpPortName,
                tcpCapturePort,
                ct);

            _tcpCapture = new TcpPdfVirtualPrinterProvider(SpoolDirectory, DeviceId, _logger, tcpCapturePort);
            _tcpCapture.JobCaptured += OnVirtualPrinterJobCapturedAsync;
            try
            {
                await _tcpCapture.StartAsync(ct);
            }
            catch (Exception ex)
            {
                _logger.Warning(ex, "Cổng máy in ảo TCP {Port} đang được tiến trình Client khác nắm giữ.", tcpCapturePort);
            }

            _ippCapture = new IppLoopbackCaptureProvider(SpoolDirectory, DeviceId, _logger, ippCapturePort);
            _ippCapture.JobCaptured += OnVirtualPrinterJobCapturedAsync;
            try
            {
                await _ippCapture.StartAsync(ct);
            }
            catch
            {
                // Optional IPP fallback port
            }
        }

        if (hostNamedPipeServer)
        {
            _ipcServer = new NamedPipeIpcServer(BrandConstants.ClientNamedPipeName, HandleIpcRequestAsync);
            _ipcServer.Start();
        }

        await RebuildApiClientIfPairedAsync(ct);

        _heartbeatLoopTask = Task.Run(() => ConnectionAndHeartbeatLoopAsync(_cts.Token), CancellationToken.None);
        _uploadLoopTask = Task.Run(() => OfflineQueueUploadLoopAsync(_cts.Token), CancellationToken.None);

        _uploadSignal.Release();
    }

    private async Task OnVirtualPrinterJobCapturedAsync(CapturedJobMetadataDto captured)
    {
        await using var db = await _dbFactory.CreateDbContextAsync();
        var settings = await db.Settings.AsNoTracking().FirstAsync();

        var entity = new LocalClientJobEntity
        {
            JobId = captured.JobId,
            UserName = captured.UserName,
            SessionId = captured.SessionId,
            MachineName = captured.MachineName,
            DocumentName = captured.DocumentName,
            LocalPdfPath = captured.LocalPdfPath,
            FileSizeBytes = captured.FileSizeBytes,
            Sha256Checksum = captured.Sha256Checksum,
            SourcePageCount = captured.SourcePageCount,
            SourceWidthMm = captured.SourceWidthMm,
            SourceHeightMm = captured.SourceHeightMm,
            SourceOrientation = captured.SourceOrientation,
            Status = PrintJobStatus.AwaitingUserConfirmation,
            CreatedAtUtc = captured.CapturedAtUtc,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        db.LocalJobs.Add(entity);
        await db.SaveChangesAsync();

        // Optional Fast Print mode if user explicitly enabled it and has a saved preferred printer (or smart remembered document printer!)
        if (settings.EnableFastPrintMode)
        {
            var printersRes = await FetchAvailablePrintersAsync();
            if (!printersRes.IsFromOfflineCache && printersRes.Printers.Count > 0)
            {
                var smartMatch = settings.EnableSmartDocumentMemory
                    ? SmartPrintMemoryService.FindBestMatch(
                        settings.DocumentSmartProfilesJson,
                        captured.DocumentName,
                        captured.Sha256Checksum,
                        captured.SourceWidthMm,
                        captured.SourceHeightMm)
                    : null;

                var targetPrinter = (smartMatch is not null
                                        ? (printersRes.Printers.FirstOrDefault(p => p.Id == smartMatch.Profile.Ticket.TargetPrinterId)
                                           ?? printersRes.Printers.FirstOrDefault(p => string.Equals(p.FriendlyName, smartMatch.Profile.Ticket.TargetPrinterName, StringComparison.OrdinalIgnoreCase)))
                                        : null)
                                    ?? (!string.IsNullOrWhiteSpace(settings.PreferredPrinterId)
                                        ? printersRes.Printers.FirstOrDefault(p => p.Id == settings.PreferredPrinterId)
                                        : null);

                if (targetPrinter is not null)
                {
                    var normalRes = SmartPrintMemoryService.SelectNormalDefaultResolution(targetPrinter.Capabilities.Resolutions);
                    int maxCapDpiY = targetPrinter.Capabilities.Resolutions.Count > 0
                        ? targetPrinter.Capabilities.Resolutions.Max(r => r.DpiY)
                        : 600;
                    bool isDotMatrix = PdfDocumentService.IsLikelyDotMatrixOrImpactPrinter(
                        $"{targetPrinter.FriendlyName} {targetPrinter.SystemName} {targetPrinter.DriverName}",
                        targetPrinter.Capabilities.SupportsColor,
                        maxCapDpiY);

                    var defaultTicket = new PrintTicketDto(
                        targetPrinter.Id,
                        targetPrinter.FriendlyName,
                        Orientation: captured.SourceOrientation,
                        ColorMode: targetPrinter.Capabilities.SupportsColor ? ColorOutputMode.Color : ColorOutputMode.Monochrome,
                        DpiX: normalRes?.DpiX ?? 600,
                        DpiY: normalRes?.DpiY ?? 600,
                        FitMode: PageFitMode.PhysicalSheetMatch,
                        EnhanceDotMatrixCrispness: isDotMatrix,
                        HasExplicitFitModeChoice: true,
                        InkDensityMode: isDotMatrix ? DotMatrixInkDensityMode.BoldClear : DotMatrixInkDensityMode.NormalOriginal);

                    var chosenTicket = smartMatch?.Profile.Ticket
                                       ?? LoadLastTicketForPrinter(settings, targetPrinter.Id)
                                       ?? defaultTicket;

                    if (!chosenTicket.HasExplicitFitModeChoice)
                    {
                        chosenTicket = chosenTicket with
                        {
                            FitMode = chosenTicket.FitMode == PageFitMode.FitToPrintableArea
                                ? PageFitMode.PhysicalSheetMatch
                                : chosenTicket.FitMode,
                            EnhanceDotMatrixCrispness = chosenTicket.EnhanceDotMatrixCrispness || isDotMatrix,
                            InkDensityMode = chosenTicket.InkDensityMode != DotMatrixInkDensityMode.NormalOriginal
                                ? chosenTicket.InkDensityMode
                                : (isDotMatrix ? DotMatrixInkDensityMode.BoldClear : DotMatrixInkDensityMode.NormalOriginal),
                            HasExplicitFitModeChoice = true
                        };
                    }

                    await ConfirmAndEnqueueJobAsync(captured.JobId, chosenTicket with
                    {
                        TargetPrinterId = targetPrinter.Id,
                        TargetPrinterName = targetPrinter.FriendlyName
                    });
                    RaiseToast("In nhanh Thông minh", $"Đang gửi '{captured.DocumentName}' đến '{targetPrinter.FriendlyName}'...", DiagnosticSeverity.Info);
                    return;
                }
            }
        }

        // Broadcast over Named Pipe IPC for user-session Tray agent AND invoke in-process UI callback
        if (_ipcServer is not null)
        {
            await _ipcServer.BroadcastAsync(new IpcEnvelopeDto(
                "JobCaptured",
                JsonSerializer.Serialize(captured),
                captured.UserName,
                captured.SessionId));
        }

        JobCapturedForInteractiveUi?.Invoke(captured);
    }

    private async Task<IpcEnvelopeDto?> HandleIpcRequestAsync(IpcEnvelopeDto req)
    {
        switch (req.MessageType)
        {
            case "Ping":
                return new IpcEnvelopeDto("Pong", JsonSerializer.Serialize(new
                {
                    IsConnectedToServer,
                    State = CurrentTrayState,
                    SummaryVi = ConnectionSummaryVi
                }));

            case "ReconnectRequested":
            case "PairingUpdated":
                _ = Task.Run(async () =>
                {
                    await RebuildApiClientIfPairedAsync(CancellationToken.None);
                    await TryConnectOrRediscoverAsync(CancellationToken.None);
                    _uploadSignal.Release();
                });
                return new IpcEnvelopeDto("Ack", "{}");

            case "RepairVirtualPrinter":
                var (ok, msg) = await VirtualPrinterRegistrationManager.EnsureRegisteredAsync();
                return new IpcEnvelopeDto("RepairResult", JsonSerializer.Serialize(new { ok, msg }));

            default:
                return new IpcEnvelopeDto("Ack", "{}");
        }
    }

    public async Task<ClientSettingsEntity> GetSettingsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        return await db.Settings.AsNoTracking().FirstAsync(ct);
    }

    public async Task SaveSettingsAsync(
        bool autoDiscoverLan,
        string? manualServerHostOrUrl,
        string? preferredPrinterId,
        bool enableToast,
        bool startWithWindows,
        bool enableFastPrint,
        bool enableSmartDocumentMemory = true,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var s = await db.Settings.FirstAsync(ct);
        s.AutoDiscoverLan = autoDiscoverLan;
        if (!string.IsNullOrWhiteSpace(manualServerHostOrUrl))
        {
            s.ServerBaseUrl = NormalizeBaseUrl(manualServerHostOrUrl);
        }
        s.PreferredPrinterId = preferredPrinterId;
        s.EnableToastNotifications = enableToast;
        s.StartWithWindows = startWithWindows;
        s.EnableFastPrintMode = enableFastPrint;
        s.EnableSmartDocumentMemory = enableSmartDocumentMemory;
        s.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        ApplyWindowsStartupShortcut(startWithWindows);
        await RebuildApiClientIfPairedAsync(ct);
    }

    public async Task<int> ClearSmartDocumentMemoryAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var s = await db.Settings.FirstAsync(ct);
        int count = SmartPrintMemoryService.CountSavedProfiles(s.DocumentSmartProfilesJson);
        s.DocumentSmartProfilesJson = "[]";
        s.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return count;
    }

    public async Task<PairClientResponse> PairWithServerAsync(
        string serverHostOrUrl,
        string pairingCode,
        CancellationToken ct = default)
    {
        var baseUrl = NormalizeBaseUrl(serverHostOrUrl);
        var (reachable, certThumbprint, info, probeErr) = await PinnedServerHttpClient.ProbeServerForPairingAsync(baseUrl, ct);
        if (!reachable || string.IsNullOrWhiteSpace(certThumbprint) || info is null)
        {
            return new PairClientResponse(false, probeErr ?? "Không thể kết nối tới máy chủ.", null, null, null, null, null);
        }

        using var pinnedTemp = new PinnedServerHttpClient(baseUrl, certThumbprint);
        var localIp = NetworkAddressHelper.GetLocalIPv4Addresses().FirstOrDefault() ?? "127.0.0.1";
        var pairReq = new PairClientRequest(
            DeviceId,
            Environment.MachineName,
            Environment.UserName,
            Environment.OSVersion.VersionString,
            BrandConstants.CurrentVersion,
            localIp,
            pairingCode.Trim());

        using var httpResp = await pinnedTemp.RawClient.PostAsJsonAsync("api/v1/clients/pair", pairReq, ct);
        var pairRes = await httpResp.Content.ReadFromJsonAsync<PairClientResponse>(cancellationToken: ct);
        if (pairRes is null || !pairRes.Success || string.IsNullOrWhiteSpace(pairRes.AccessToken))
        {
            return pairRes ?? new PairClientResponse(false, "Ghép nối thất bại.", null, null, null, null, null);
        }

        DpapiSecretStore.SaveMachineSecret(_tokenSecretPath, pairRes.AccessToken);

        await using (var db = await _dbFactory.CreateDbContextAsync(ct))
        {
            var s = await db.Settings.FirstAsync(ct);
            s.PairedClientId = pairRes.ClientId;
            s.PairedServerId = pairRes.ServerId ?? info.ServerId;
            s.PairedServerName = pairRes.ServerName ?? info.ServerName;
            if (!string.IsNullOrWhiteSpace(info.ServerHostName))
                s.PairedServerHostName = info.ServerHostName;
            s.ServerBaseUrl = baseUrl;
            s.ServerCertThumbprintSha256 = pairRes.ServerCertThumbprintSha256 ?? certThumbprint;
            s.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        await RebuildApiClientIfPairedAsync(ct);
        await TryConnectOrRediscoverAsync(ct);
        await FetchAvailablePrintersAsync(ct);
        _uploadSignal.Release();

        // Notify background Client.Service (if running) to reload newly paired credentials immediately
        try
        {
            await NamedPipeIpcClient.SendRequestAsync(
                BrandConstants.ClientNamedPipeName,
                new IpcEnvelopeDto("PairingUpdated", "{}"),
                timeoutMs: 500,
                ct: ct);
        }
        catch { }

        return pairRes;
    }

    private async Task RebuildApiClientIfPairedAsync(CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var s = await db.Settings.AsNoTracking().FirstAsync(ct);
        var token = DpapiSecretStore.LoadMachineSecret(_tokenSecretPath)
                    ?? DpapiSecretStore.LoadSecret(_tokenSecretPath);

        _apiClient?.Dispose();
        _apiClient = null;

        if (_hubConnection is not null)
        {
            try { await _hubConnection.DisposeAsync(); } catch { }
            _hubConnection = null;
        }

        if (string.IsNullOrWhiteSpace(s.ServerBaseUrl) ||
            string.IsNullOrWhiteSpace(s.ServerCertThumbprintSha256) ||
            string.IsNullOrWhiteSpace(token))
        {
            UpdateConnectionState(false, TrayStatusState.DisconnectedOrError, "Chưa ghép nối với máy chủ Print Server");
            return;
        }

        _apiClient = new PinnedServerHttpClient(s.ServerBaseUrl, s.ServerCertThumbprintSha256, token);
        _hubConnection = _apiClient.BuildSignalRConnection(token);

        _hubConnection.On<PrintJobDto>("JobUpdated", job =>
        {
            if (string.Equals(job.DeviceId, DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                _ = SyncLocalJobFromServerAsync(job);
                ServerJobUpdated?.Invoke(job);
                QueueChanged?.Invoke();
                if (job.Status == PrintJobStatus.Completed)
                {
                    RaiseToast("Đã in hoàn tất", $"Tài liệu '{job.DocumentName}' đã in xong trên '{job.TargetPrinterName}'.", DiagnosticSeverity.Ok);
                }
                else if (job.Status == PrintJobStatus.Failed)
                {
                    RaiseToast("Lỗi lệnh in", $"'{job.DocumentName}': {job.ErrorMessageVi}", DiagnosticSeverity.Critical);
                }
            }
        });

        _hubConnection.On<ClearQueueResponse>("QueueCleared", res =>
        {
            _ = MarkLocalJobsCancelledAsync(res.ClearedJobIds, res.MessageVi);
            QueueChanged?.Invoke();
            if (res.ClearedCount > 0)
            {
                RaiseToast("Đã dọn hàng chờ in", res.MessageVi, DiagnosticSeverity.Info);
            }
        });

        _hubConnection.On<string>("AccessRevoked", reason =>
        {
            UpdateConnectionState(false, TrayStatusState.DisconnectedOrError, reason);
            RaiseToast("Thu hồi quyền kết nối", reason, DiagnosticSeverity.Warning);
        });
    }

    private async Task ConnectionAndHeartbeatLoopAsync(CancellationToken ct)
    {
        int consecutiveFailures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                bool ok = await TryConnectOrRediscoverAsync(ct);
                if (ok)
                {
                    consecutiveFailures = 0;
                    await Task.Delay(TimeSpan.FromSeconds(20), ct);
                }
                else
                {
                    consecutiveFailures++;
                    var delay = ExponentialBackoff.ComputeDelay(consecutiveFailures, baseMs: 1500, maxMs: 30_000);
                    await Task.Delay(delay, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                consecutiveFailures++;
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    public async Task<bool> TryConnectOrRediscoverAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var s = await db.Settings.FirstAsync(ct);
        var token = DpapiSecretStore.LoadMachineSecret(_tokenSecretPath)
                    ?? DpapiSecretStore.LoadSecret(_tokenSecretPath);

        if (string.IsNullOrWhiteSpace(s.PairedServerId) || string.IsNullOrWhiteSpace(token))
        {
            UpdateConnectionState(false, TrayStatusState.DisconnectedOrError, "Chưa ghép nối với máy chủ");
            return false;
        }

        int pendingOffline = await db.LocalJobs.CountAsync(j => j.Status == PrintJobStatus.PendingUpload, ct);

        if (_apiClient is not null)
        {
            try
            {
                var hbReq = new ClientHeartbeatRequest(
                    DeviceId,
                    Environment.MachineName,
                    Environment.UserName,
                    Environment.OSVersion.VersionString,
                    BrandConstants.CurrentVersion,
                    NetworkAddressHelper.GetLocalIPv4Addresses().FirstOrDefault() ?? "127.0.0.1",
                    pendingOffline);

                using var resp = await _apiClient.RawClient.PostAsJsonAsync("api/v1/clients/heartbeat", hbReq, ct);
                if (resp.IsSuccessStatusCode)
                {
                    var hb = await resp.Content.ReadFromJsonAsync<ClientHeartbeatResponse>(cancellationToken: ct);
                    if (hb is { Accepted: true, IsAuthorized: true })
                    {
                        if (_hubConnection is { State: HubConnectionState.Disconnected })
                        {
                            try { await _hubConnection.StartAsync(ct); } catch { }
                        }

                        var hostLabel = new Uri(s.ServerBaseUrl!).Host;
                        UpdateConnectionState(true, TrayStatusState.Connected, $"Đã kết nối máy chủ ({hostLabel})");

                        if (pendingOffline > 0)
                            _uploadSignal.Release();

                        return true;
                    }
                }
                else if ((int)resp.StatusCode is 401 or 403)
                {
                    UpdateConnectionState(false, TrayStatusState.DisconnectedOrError, "Token không hợp lệ hoặc đã bị thu hồi quyền");
                    return false;
                }
            }
            catch
            {
                // Server might be offline or changed IP -> attempt UDP LAN re-discovery if enabled!
            }
        }

        UpdateConnectionState(false, TrayStatusState.WarningOrConnecting, "Mất kết nối máy chủ — đang tự động tìm lại qua LAN...");

        if (s.AutoDiscoverLan && !string.IsNullOrWhiteSpace(s.PairedServerId) && !string.IsNullOrWhiteSpace(s.ServerCertThumbprintSha256))
        {
            string? newVerifiedUrl = null;
            string? newHostLabel = null;

            // Layer 1: Resolve by Windows Hostname / mDNS / NetBIOS (immune to DHCP IP changes!)
            if (!string.IsNullOrWhiteSpace(s.PairedServerHostName))
            {
                int port = BrandConstants.DefaultServerHttpsPort;
                if (Uri.TryCreate(s.ServerBaseUrl, UriKind.Absolute, out var oldUri) && oldUri.Port > 0)
                    port = oldUri.Port;

                var hostUrl = $"https://{s.PairedServerHostName}:{port}";
                var (okHost, hostThumb, hostInfo, _) = await PinnedServerHttpClient.ProbeServerForPairingAsync(hostUrl, ct);
                if (okHost &&
                    hostInfo is not null &&
                    string.Equals(hostInfo.ServerId, s.PairedServerId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(hostThumb, s.ServerCertThumbprintSha256, StringComparison.OrdinalIgnoreCase))
                {
                    newVerifiedUrl = hostInfo.LocalIpAddresses.Count > 0
                        ? $"https://{hostInfo.LocalIpAddresses[0]}:{hostInfo.HttpsPort}"
                        : hostUrl;
                    newHostLabel = hostInfo.LocalIpAddresses.FirstOrDefault() ?? s.PairedServerHostName;
                }
            }

            // Layer 2 & Layer 3: UDP Broadcast Discovery + Parallel /24 TCP 5443 Scan with strict ServerId + Cert Thumbprint verification!
            if (string.IsNullOrWhiteSpace(newVerifiedUrl))
            {
                var found = await UdpDiscoveryLocator.DiscoverServersAsync(
                    DeviceId,
                    expectedServerId: s.PairedServerId,
                    expectedCertThumbprint: s.ServerCertThumbprintSha256,
                    timeout: TimeSpan.FromMilliseconds(1800),
                    ct: ct);

                var matched = found.FirstOrDefault();
                if (matched is not null)
                {
                    newVerifiedUrl = matched.BaseHttpsUrl;
                    newHostLabel = matched.HostOrIp;
                }
            }

            if (!string.IsNullOrWhiteSpace(newVerifiedUrl) &&
                !string.Equals(newVerifiedUrl, s.ServerBaseUrl, StringComparison.OrdinalIgnoreCase))
            {
                _logger.Information("Phát hiện máy chủ đã đổi sang địa chỉ IP mới: {NewUrl}. Tự động cập nhật & kết nối lại!", newVerifiedUrl);
                s.ServerBaseUrl = newVerifiedUrl;
                s.UpdatedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);

                await RebuildApiClientIfPairedAsync(ct);
                RaiseToast("Đã tự động cập nhật IP mới của Máy chủ", $"Kết nối thành công tới địa chỉ mới: {newHostLabel}", DiagnosticSeverity.Info);
                _uploadSignal.Release();
                return true;
            }
        }

        UpdateConnectionState(
            false,
            pendingOffline > 0 ? TrayStatusState.WarningOrConnecting : TrayStatusState.DisconnectedOrError,
            pendingOffline > 0 ? $"Máy chủ Offline (Đang giữ {pendingOffline} lệnh chờ gửi)" : "Mất kết nối máy chủ Print Server");

        return false;
    }

    public async Task<PrintersFetchResult> FetchAvailablePrintersAsync(CancellationToken ct = default)
    {
        if (_apiClient is not null)
        {
            try
            {
                var fresh = await _apiClient.RawClient.GetFromJsonAsync<List<PrinterInfoDto>>("api/v1/printers", ct);
                if (fresh is not null)
                {
                    await using var db = await _dbFactory.CreateDbContextAsync(ct);
                    db.CachedPrinters.RemoveRange(db.CachedPrinters);
                    var now = DateTimeOffset.UtcNow;
                    foreach (var p in fresh)
                    {
                        db.CachedPrinters.Add(new CachedPrinterSnapshotEntity
                        {
                            PrinterId = p.Id,
                            PrinterDtoJson = JsonSerializer.Serialize(p),
                            CachedAtUtc = now
                        });
                    }
                    await db.SaveChangesAsync(ct);
                    UpdateConnectionState(true, TrayStatusState.Connected, ConnectionSummaryVi.StartsWith("Đã kết nối") ? ConnectionSummaryVi : "Đã kết nối máy chủ");
                    return new PrintersFetchResult(fresh, false, now, null);
                }
            }
            catch
            {
                // Fallback to cached printers in Offline Mode
            }
        }

        await using var dbCache = await _dbFactory.CreateDbContextAsync(ct);
        var cachedRows = await dbCache.CachedPrinters.AsNoTracking().ToListAsync(ct);
        var cachedList = new List<PrinterInfoDto>();
        DateTimeOffset? lastCachedAt = null;
        foreach (var row in cachedRows)
        {
            lastCachedAt ??= row.CachedAtUtc;
            var dto = JsonSerializer.Deserialize<PrinterInfoDto>(row.PrinterDtoJson);
            if (dto is not null) cachedList.Add(dto);
        }

        string warn = lastCachedAt.HasValue
            ? $"Chế độ Offline: Đang hiển thị thông số máy in lưu đệm lúc {lastCachedAt.Value.ToLocalTime():HH:mm dd/MM}. Lệnh in sẽ được giữ an toàn trên máy bạn và tự động gửi khi có mạng lại."
            : "Chưa kết nối được máy chủ và chưa có dữ liệu máy in lưu đệm.";

        return new PrintersFetchResult(cachedList, true, lastCachedAt, warn);
    }

    public async Task<(bool Ok, string MessageVi)> ConfirmAndEnqueueJobAsync(
        Guid jobId,
        PrintTicketDto confirmedTicket,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var job = await db.LocalJobs.FindAsync(new object[] { jobId }, ct);
        if (job is null)
            return (false, "Không tìm thấy lệnh in cục bộ.");

        if (string.IsNullOrWhiteSpace(job.LocalPdfPath) || !File.Exists(job.LocalPdfPath))
            return (false, "Tệp dữ liệu in tạm thời không còn tồn tại.");

        var (rangeOk, rangeErr, _) = PageRangeParser.Parse(confirmedTicket.PageRangeExpression, job.SourcePageCount, confirmedTicket.PageSubset);
        if (!rangeOk)
            return (false, rangeErr ?? "Phạm vi trang không hợp lệ.");

        job.TargetPrinterId = confirmedTicket.TargetPrinterId;
        job.TargetPrinterName = confirmedTicket.TargetPrinterName;
        job.TicketJson = JsonSerializer.Serialize(confirmedTicket);
        job.Status = PrintJobStatus.PendingUpload;
        job.RequiresUserReconfirmOfflineMismatch = false;
        job.ErrorMessageVi = null;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;

        // Remember last ticket per printer AND smart per-document profile in Client settings
        var settings = await db.Settings.FirstAsync(ct);
        SaveLastTicketForPrinter(settings, confirmedTicket.TargetPrinterId, confirmedTicket);
        if (settings.EnableSmartDocumentMemory)
        {
            settings.DocumentSmartProfilesJson = SmartPrintMemoryService.UpsertProfile(
                settings.DocumentSmartProfilesJson,
                job.DocumentName,
                job.Sha256Checksum,
                job.SourceWidthMm,
                job.SourceHeightMm,
                confirmedTicket);
        }
        await db.SaveChangesAsync(ct);

        _uploadSignal.Release();

        return IsConnectedToServer
            ? (true, $"Đang gửi tài liệu '{job.DocumentName}' đến máy in '{confirmedTicket.TargetPrinterName}'...")
            : (true, $"Máy chủ tạm thời Offline — đã lưu '{job.DocumentName}' vào hàng đợi cục bộ để tự động gửi khi kết nối lại.");
    }

    public async Task CancelCapturedOrOfflineJobAsync(Guid jobId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var job = await db.LocalJobs.FindAsync(new object[] { jobId }, ct);
        if (job is null) return;

        job.Status = PrintJobStatus.Cancelled;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(job.LocalPdfPath) && File.Exists(job.LocalPdfPath))
        {
            try { File.Delete(job.LocalPdfPath); } catch { }
            job.LocalPdfPath = null;
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task OfflineQueueUploadLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _uploadSignal.WaitAsync(TimeSpan.FromSeconds(5), ct);
                await DrainPendingUploadsAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Warning(ex, "Lỗi tạm thời trong tiến trình đẩy hàng đợi Client.");
                await Task.Delay(2000, ct);
            }
        }
    }

    public async Task DrainPendingUploadsAsync(CancellationToken ct = default)
    {
        if (_apiClient is null)
        {
            await RebuildApiClientIfPairedAsync(ct);
            if (_apiClient is null)
                return;
        }

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var pendingJobs = (await db.LocalJobs
                .Where(j => j.Status == PrintJobStatus.PendingUpload && !j.RequiresUserReconfirmOfflineMismatch)
                .ToListAsync(ct))
            .OrderBy(j => j.CreatedAtUtc)
            .ToList();

        if (pendingJobs.Count == 0)
            return;

        // Pre-flight verification of current printer availability & capabilities (Section 16!)
        List<PrinterInfoDto>? livePrinters = null;
        try
        {
            livePrinters = await _apiClient.RawClient.GetFromJsonAsync<List<PrinterInfoDto>>("api/v1/printers", ct);
        }
        catch
        {
            // Still offline -> keep in PendingUpload
            return;
        }

        if (livePrinters is null)
            return;

        foreach (var job in pendingJobs)
        {
            if (string.IsNullOrWhiteSpace(job.LocalPdfPath) || !File.Exists(job.LocalPdfPath) || string.IsNullOrWhiteSpace(job.TicketJson))
            {
                job.Status = PrintJobStatus.Failed;
                job.ErrorMessageVi = "Tệp spool cục bộ bị thiếu hoặc hỏng.";
                await db.SaveChangesAsync(ct);
                continue;
            }

            var ticket = JsonSerializer.Deserialize<PrintTicketDto>(job.TicketJson)!;
            var targetPrinter = livePrinters.FirstOrDefault(p => p.Id == ticket.TargetPrinterId);

            // Section 16: NEVER auto-switch to a different printer if target printer is gone/unauthorized!
            if (targetPrinter is null)
            {
                job.RequiresUserReconfirmOfflineMismatch = true;
                job.ErrorMessageVi = $"Máy in đích '{ticket.TargetPrinterName}' hiện không còn khả dụng hoặc bạn không còn quyền sử dụng. Hệ thống KHÔNG tự ý chuyển sang máy in khác — vui lòng mở 'Hàng đợi của tôi' để xác nhận lại.";
                job.UpdatedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
                RaiseToast("Cần xác nhận lại lệnh in Offline", job.ErrorMessageVi, DiagnosticSeverity.Warning);
                continue;
            }

            // Section 16: Verify requested options are still supported by target printer's live capabilities!
            if ((ticket.Duplex != DuplexMode.Simplex && !targetPrinter.Capabilities.SupportsDuplex) ||
                (ticket.ColorMode == ColorOutputMode.Color && !targetPrinter.Capabilities.SupportsColor))
            {
                job.RequiresUserReconfirmOfflineMismatch = true;
                job.ErrorMessageVi = $"Tùy chọn in hai mặt/in màu đã chọn khi Offline không còn được máy in '{targetPrinter.FriendlyName}' hỗ trợ. Vui lòng xác nhận lại tùy chọn.";
                job.UpdatedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
                RaiseToast("Tùy chọn in cần xác nhận lại", job.ErrorMessageVi, DiagnosticSeverity.Warning);
                continue;
            }

            try
            {
                // Atomically claim PendingUpload -> Uploading so Tray and Service never race on the same file
                var claimed = await db.LocalJobs
                    .Where(x => x.JobId == job.JobId && x.Status == PrintJobStatus.PendingUpload)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.Status, PrintJobStatus.Uploading)
                        .SetProperty(x => x.UploadAttemptCount, x => x.UploadAttemptCount + 1)
                        .SetProperty(x => x.UpdatedAtUtc, DateTimeOffset.UtcNow), ct);
                if (claimed == 0)
                    continue;

                await db.Entry(job).ReloadAsync(ct);
                UpdateConnectionState(true, TrayStatusState.SendingPrintJob, $"Đang gửi '{job.DocumentName}'...");

                var (_, _, pagesToRender) = PageRangeParser.Parse(ticket.PageRangeExpression, job.SourcePageCount, ticket.PageSubset);
                var submitMeta = new SubmitPrintJobMetadataDto(
                    job.JobId,
                    DeviceId,
                    job.UserName,
                    job.MachineName,
                    "Văn phòng",
                    job.DocumentName,
                    job.FileSizeBytes,
                    job.Sha256Checksum,
                    job.SourcePageCount,
                    pagesToRender.Count * Math.Max(1, ticket.Copies),
                    ticket,
                    job.CreatedAtUtc);

                var submitResp = await _apiClient.SubmitPrintJobAsync(submitMeta, job.LocalPdfPath, ct);

                // Server confirmed receipt (either fresh 201 or idempotent 200) -> safe to delete local spool file!
                job.Status = submitResp.Status;
                job.ErrorMessageVi = null;
                job.UpdatedAtUtc = DateTimeOffset.UtcNow;
                try { File.Delete(job.LocalPdfPath); } catch { }
                job.LocalPdfPath = null;
                await db.SaveChangesAsync(ct);

                UpdateConnectionState(true, TrayStatusState.Connected, "Đã kết nối máy chủ");
                RaiseToast("Đã gửi lệnh in", submitResp.MessageVi, DiagnosticSeverity.Info);
            }
            catch (HttpRequestException httpEx) when ((int?)httpEx.StatusCode is >= 400 and < 500)
            {
                job.Status = PrintJobStatus.Failed;
                job.ErrorMessageVi = httpEx.Message;
                job.UpdatedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
                UpdateConnectionState(true, TrayStatusState.Connected, "Đã kết nối máy chủ");
                RaiseToast("Máy chủ từ chối lệnh in", httpEx.Message, DiagnosticSeverity.Critical);
            }
            catch (Exception ex)
            {
                // Transient network drop mid-upload -> revert to PendingUpload so idempotent retry succeeds later!
                job.Status = PrintJobStatus.PendingUpload;
                job.ErrorMessageVi = $"Tạm gián đoạn đường truyền (sẽ tự gửi lại): {ex.Message}";
                job.UpdatedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
                UpdateConnectionState(false, TrayStatusState.WarningOrConnecting, "Gián đoạn mạng khi đang gửi — chờ tự động thử lại");
                break;
            }
        }
    }

    public HttpClient? ActivePinnedHttpClient => _apiClient?.RawClient;

    public async Task<IReadOnlyList<LocalClientJobEntity>> GetLocalJobsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var list = await db.LocalJobs.AsNoTracking().ToListAsync(ct);
        return list
            .Where(j => j.Status != PrintJobStatus.Completed && j.Status != PrintJobStatus.Cancelled)
            .OrderByDescending(j => j.CreatedAtUtc)
            .Take(100)
            .ToList();
    }

    public async Task<IReadOnlyList<ClientQueueRowDto>> GetMyActiveQueueRowsAsync(CancellationToken ct = default)
    {
        var merged = new Dictionary<Guid, ClientQueueRowDto>();

        // 1. Fetch live active/hanging jobs for THIS Client from Server (strictly isolated by Bearer token on Server)
        if (_apiClient is not null)
        {
            try
            {
                var serverActive = await _apiClient.RawClient.GetFromJsonAsync<List<PrintJobDto>>("api/v1/jobs", ct);
                if (serverActive is not null)
                {
                    foreach (var sj in serverActive)
                    {
                        if (sj.Status is PrintJobStatus.Completed or PrintJobStatus.Cancelled)
                            continue;

                        merged[sj.JobId] = new ClientQueueRowDto(
                            sj.JobId,
                            sj.CreatedAtUtc,
                            sj.DocumentName,
                            sj.TargetPrinterName,
                            sj.SourcePageCount,
                            sj.Status,
                            sj.StatusTextVi,
                            sj.ErrorMessageVi,
                            IsOnServer: true);
                    }
                }
            }
            catch
            {
                // Offline fallback uses local DB rows below
            }
        }

        // 2. Merge local pending/offline/awaiting confirmation jobs not yet on Server (or while offline)
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var localList = await db.LocalJobs.AsNoTracking().ToListAsync(ct);
        foreach (var lj in localList)
        {
            if (lj.Status is PrintJobStatus.Completed or PrintJobStatus.Cancelled)
                continue;

            // If job was already uploaded (LocalPdfPath is null) and we are online, only show if Server still lists it in active queue
            bool alreadyUploadedToServer = string.IsNullOrWhiteSpace(lj.LocalPdfPath);
            if (alreadyUploadedToServer && IsConnectedToServer && !merged.ContainsKey(lj.JobId))
                continue;

            if (!merged.ContainsKey(lj.JobId))
            {
                merged[lj.JobId] = new ClientQueueRowDto(
                    lj.JobId,
                    lj.CreatedAtUtc,
                    lj.DocumentName,
                    lj.TargetPrinterName ?? "(Chưa chọn máy in)",
                    lj.SourcePageCount,
                    lj.Status,
                    lj.Status.ToVi(),
                    lj.ErrorMessageVi,
                    IsOnServer: alreadyUploadedToServer);
            }
        }

        return merged.Values
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(150)
            .ToList();
    }

    public async Task<(bool Ok, string MessageVi)> CancelMyJobEverywhereAsync(Guid jobId, CancellationToken ct = default)
    {
        await CancelCapturedOrOfflineJobAsync(jobId, ct);
        if (_apiClient is not null)
        {
            await CancelMyServerJobAsync(jobId, ct);
        }
        QueueChanged?.Invoke();
        return (true, "Đã hủy lệnh in.");
    }

    public async Task<(bool Ok, int ClearedTotal, string MessageVi)> ClearMyQueueEverywhereAsync(CancellationToken ct = default)
    {
        int localCleared = 0;
        var clearedSet = new HashSet<Guid>();

        // 1. Cancel all local pending/offline/awaiting jobs of this Client
        await using (var db = await _dbFactory.CreateDbContextAsync(ct))
        {
            var localActive = await db.LocalJobs
                .Where(j => j.Status != PrintJobStatus.Completed && j.Status != PrintJobStatus.Cancelled)
                .ToListAsync(ct);

            foreach (var job in localActive)
            {
                bool hadLocalSpool = !string.IsNullOrWhiteSpace(job.LocalPdfPath);
                if (hadLocalSpool && File.Exists(job.LocalPdfPath!))
                {
                    try { File.Delete(job.LocalPdfPath!); } catch { }
                }
                job.LocalPdfPath = null;
                job.Status = PrintJobStatus.Cancelled;
                job.ErrorMessageVi = "Đã xóa hàng chờ từ máy Client.";
                job.UpdatedAtUtc = DateTimeOffset.UtcNow;
                if (hadLocalSpool)
                {
                    localCleared++;
                    clearedSet.Add(job.JobId);
                }
            }

            if (localActive.Count > 0)
                await db.SaveChangesAsync(ct);
        }

        // 2. Notify paired Server to cancel ALL hanging/queued/printing jobs belonging strictly to THIS Client!
        if (_apiClient is null)
            await RebuildApiClientIfPairedAsync(ct);

        int serverCleared = 0;
        bool serverReached = false;
        string serverMsg = "";

        if (_apiClient is not null)
        {
            try
            {
                using var resp = await _apiClient.RawClient.PostAsJsonAsync(
                    "api/v1/jobs/clear-queue",
                    new ClearQueueRequest(TargetClientId: null, ReasonVi: "Người dùng bấm Clear hàng chờ từ Client"),
                    ct);

                if (resp.IsSuccessStatusCode)
                {
                    serverReached = true;
                    var dto = await resp.Content.ReadFromJsonAsync<ClearQueueResponse>(cancellationToken: ct);
                    if (dto is not null)
                    {
                        serverCleared = dto.ClearedCount;
                        serverMsg = dto.MessageVi;
                        foreach (var id in dto.ClearedJobIds)
                            clearedSet.Add(id);
                    }
                }
            }
            catch (Exception ex)
            {
                serverMsg = $"Chưa gửi được lệnh lên Máy chủ ({ex.Message})";
            }
        }

        QueueChanged?.Invoke();

        int totalUnique = clearedSet.Count;
        if (serverReached)
        {
            var msg = totalUnique > 0
                ? $"Đã Clear thành công! Đã hủy {serverCleared} lệnh đang treo trên Máy chủ và {localCleared} lệnh cục bộ của máy bạn (không ảnh hưởng máy khác)."
                : "Hàng chờ in của máy bạn hiện đã trống (0 lệnh treo trên Máy chủ và cục bộ).";
            return (true, totalUnique, msg);
        }

        var offlineMsg = localCleared > 0
            ? $"Đã xóa {localCleared} lệnh chờ cục bộ trên máy này. (Máy chủ hiện chưa kết nối: {serverMsg})"
            : $"Không có lệnh cục bộ nào đang chờ. ({(string.IsNullOrWhiteSpace(serverMsg) ? "Chưa kết nối Máy chủ" : serverMsg)})";
        return (localCleared > 0, localCleared, offlineMsg);
    }

    private async Task SyncLocalJobFromServerAsync(PrintJobDto serverJob)
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var local = await db.LocalJobs.FindAsync(serverJob.JobId);
            if (local is not null && local.Status != serverJob.Status)
            {
                local.Status = serverJob.Status;
                local.ErrorMessageVi = serverJob.ErrorMessageVi;
                local.UpdatedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync();
            }
        }
        catch { }
    }

    private async Task MarkLocalJobsCancelledAsync(IReadOnlyList<Guid> jobIds, string reasonVi)
    {
        if (jobIds.Count == 0) return;
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            var matching = await db.LocalJobs.Where(j => jobIds.Contains(j.JobId)).ToListAsync();
            foreach (var j in matching)
            {
                j.Status = PrintJobStatus.Cancelled;
                j.ErrorMessageVi = reasonVi;
                j.UpdatedAtUtc = DateTimeOffset.UtcNow;
            }
            if (matching.Count > 0)
                await db.SaveChangesAsync();
        }
        catch { }
    }

    public async Task<IReadOnlyList<PrintJobDto>> FetchMyServerHistoryAsync(CancellationToken ct = default)
    {
        if (_apiClient is null) return Array.Empty<PrintJobDto>();
        try
        {
            return await _apiClient.RawClient.GetFromJsonAsync<List<PrintJobDto>>("api/v1/jobs/history?limit=100", ct)
                   ?? (IReadOnlyList<PrintJobDto>)Array.Empty<PrintJobDto>();
        }
        catch
        {
            return Array.Empty<PrintJobDto>();
        }
    }

    public async Task<(bool Ok, string MessageVi)> CancelMyServerJobAsync(Guid jobId, CancellationToken ct = default)
    {
        if (_apiClient is null) return (false, "Chưa kết nối máy chủ.");
        try
        {
            using var resp = await _apiClient.RawClient.PostAsync($"api/v1/jobs/{jobId}/cancel", null, ct);
            return resp.IsSuccessStatusCode
                ? (true, "Đã hủy lệnh in trên máy chủ.")
                : (false, await resp.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<UpdateCheckResultDto> CheckForUpdatesAsync(bool notifyIfAvailable = false, CancellationToken ct = default)
    {
        var result = await AppUpdateService.CheckForUpdatesAsync(
            isServerRole: false,
            lanServerClient: _apiClient?.RawClient,
            ct: ct);

        LatestUpdateResult = result;
        if (result.HasUpdate)
        {
            UpdateAvailableDetected?.Invoke(result);
            if (notifyIfAvailable)
            {
                RaiseToast(
                    $"Có bản cập nhật mới v{result.LatestVersion}",
                    $"Phước Hào Print Client đã có bản v{result.LatestVersion} ({result.SourceChannel}). Mở ứng dụng và bấm 'Cập nhật ngay'.",
                    DiagnosticSeverity.Ok);
            }
        }
        return result;
    }

    public Task<(bool LaunchedInstaller, string MessageVi)> DownloadAndLaunchUpdateAsync(
        UpdateCheckResultDto update,
        IProgress<int>? percentProgress = null,
        CancellationToken ct = default) =>
        AppUpdateService.DownloadAndLaunchUpdateAsync(
            update,
            lanServerClient: _apiClient?.RawClient,
            percentProgress: percentProgress,
            ct: ct);

    public PrintTicketDto? GetSavedTicketForPrinter(ClientSettingsEntity settings, string printerId) =>
        LoadLastTicketForPrinter(settings, printerId);

    private static PrintTicketDto? LoadLastTicketForPrinter(ClientSettingsEntity settings, string printerId)
    {
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, PrintTicketDto>>(settings.PerPrinterLastTicketsJson);
            return dict is not null && dict.TryGetValue(printerId, out var t) ? t : null;
        }
        catch
        {
            return null;
        }
    }

    private static void SaveLastTicketForPrinter(ClientSettingsEntity settings, string printerId, PrintTicketDto ticket)
    {
        Dictionary<string, PrintTicketDto> dict;
        try
        {
            dict = JsonSerializer.Deserialize<Dictionary<string, PrintTicketDto>>(settings.PerPrinterLastTicketsJson)
                   ?? new Dictionary<string, PrintTicketDto>();
        }
        catch
        {
            dict = new Dictionary<string, PrintTicketDto>();
        }

        dict[printerId] = ticket with { PageRangeExpression = "", PageSubset = PageSubsetMode.AllPages, Copies = 1 };
        settings.PerPrinterLastTicketsJson = JsonSerializer.Serialize(dict);
    }

    private static void ApplyWindowsStartupShortcut(bool enable)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            const string valName = "PhuocHaoSmartPrintClient";
            if (enable)
            {
                var trayExe = Path.Combine(AppContext.BaseDirectory, "PhuocHao.PrintClient.Tray.exe");
                if (File.Exists(trayExe))
                    key.SetValue(valName, $"\"{trayExe}\" --autostart");
            }
            else
            {
                key.DeleteValue(valName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Non-critical if registry Run key is locked by GPO
        }
    }

    public static string NormalizeBaseUrl(string raw)
    {
        var trimmed = raw.Trim().TrimEnd('/');
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!trimmed.Contains(':'))
                trimmed = $"https://{trimmed}:{BrandConstants.DefaultServerHttpsPort}";
            else
                trimmed = $"https://{trimmed}";
        }
        return trimmed;
    }

    private void UpdateConnectionState(bool connected, TrayStatusState state, string summaryVi)
    {
        IsConnectedToServer = connected;
        CurrentTrayState = state;
        ConnectionSummaryVi = summaryVi;
        ConnectionStateChanged?.Invoke(state, summaryVi);
    }

    private void RaiseToast(string titleVi, string bodyVi, DiagnosticSeverity severity) =>
        ToastNotificationRequested?.Invoke(titleVi, bodyVi, severity);

    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
            _cts.Dispose();
            _cts = null;
        }

        if (_tcpCapture is not null) await _tcpCapture.DisposeAsync();
        if (_ippCapture is not null) await _ippCapture.DisposeAsync();
        _ipcServer?.Dispose();
        if (_hubConnection is not null) await _hubConnection.DisposeAsync();
        _apiClient?.Dispose();
    }
}
