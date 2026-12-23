using System.Collections.Concurrent;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Server.PrintEngine;
using Server.Service.Data;
using Server.Service.Security;
using Shared.Contracts;
using Shared.Core;

namespace Server.Service.Services;

public sealed class ServerCoreOrchestrator
{
    private readonly IDbContextFactory<ServerDbContext> _dbFactory;
    private readonly IPrintEngine _printEngine;
    private readonly IHubContext<PrintRealtimeHub> _hub;
    private readonly Serilog.ILogger _logger;
    private readonly SemaphoreSlim _queueSignal = new(0, int.MaxValue);
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeJobTokens = new();
    private DateTimeOffset _lastSpoolerRestartUtc = DateTimeOffset.MinValue;

    public string DataRoot { get; }
    public string SpoolDirectory { get; }
    public string ServerId { get; private set; } = "";
    public string CertThumbprintSha256 { get; set; } = "";
    public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;

    // Optional hook used only by automated tests to route physical print output into verified temp files without wasting physical paper
    public string? TestOutputDirectoryOverride { get; set; }

    public ServerCoreOrchestrator(
        IDbContextFactory<ServerDbContext> dbFactory,
        IPrintEngine printEngine,
        IHubContext<PrintRealtimeHub> hub,
        Serilog.ILogger logger,
        string dataRoot)
    {
        _dbFactory = dbFactory;
        _printEngine = printEngine;
        _hub = hub;
        _logger = logger;
        DataRoot = dataRoot;
        SpoolDirectory = AppPaths.EnsureRestrictedDirectory(Path.Combine(dataRoot, "Spool"));
    }

    public async Task InitializeAsync(int configuredHttpsPort, int configuredUdpPort, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        await db.Database.EnsureCreatedAsync(ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous=NORMAL;", ct);

        var settings = await db.ServerSettings.FirstOrDefaultAsync(ct);
        var secDir = AppPaths.EnsureRestrictedDirectory(Path.Combine(DataRoot, "Security"));
        var bridgeDir = AppPaths.GetServerMachineBridgeDirectory();
        var adminMachineTokenPath = Path.Combine(bridgeDir, "admin-local.machine.token");
        var adminLegacyTokenPath = Path.Combine(secDir, "admin-local.token");

        if (settings is null)
        {
            var rawAdminToken = Sha256Helper.GenerateSecureToken(32);
            DpapiSecretStore.SaveMachineSecret(adminMachineTokenPath, rawAdminToken);
            DpapiSecretStore.SaveSecret(adminLegacyTokenPath, rawAdminToken);

            settings = new ServerSettingsEntity
            {
                Id = 1,
                ServerId = $"SRV-{Environment.MachineName.ToUpperInvariant()}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
                ServerName = $"{Environment.MachineName} - Phước Hào Print Server",
                HttpsPort = configuredHttpsPort,
                DiscoveryPort = configuredUdpPort,
                MaxUploadSizeMb = 100,
                RetainSpoolFilesMinutes = 0,
                IsAcceptingJobs = true,
                AdminTokenSha256 = Sha256Helper.ComputeBytesSha256(Encoding.UTF8.GetBytes(rawAdminToken)),
                CreatedAtUtc = DateTimeOffset.UtcNow
            };
            db.ServerSettings.Add(settings);

            var initCode = Random.Shared.Next(100000, 999999).ToString();
            db.PairingCodes.Add(new PairingCodeEntity
            {
                Code = initCode,
                AllowedDepartment = "Văn phòng",
                CreatedAtUtc = DateTimeOffset.UtcNow,
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7)
            });
            await File.WriteAllTextAsync(Path.Combine(secDir, "initial-pairing-code.txt"), initCode, ct);
            await db.SaveChangesAsync(ct);
        }
        else
        {
            // Ensure LocalMachine-scoped admin token exists in AdminBridge so Server.Desktop in user session can connect to LocalSystem service!
            var existingMachineToken = DpapiSecretStore.LoadMachineSecret(adminMachineTokenPath);
            if (string.IsNullOrWhiteSpace(existingMachineToken))
            {
                var rawAdminToken = DpapiSecretStore.LoadSecret(adminLegacyTokenPath) ?? Sha256Helper.GenerateSecureToken(32);
                DpapiSecretStore.SaveMachineSecret(adminMachineTokenPath, rawAdminToken);
                DpapiSecretStore.SaveSecret(adminLegacyTokenPath, rawAdminToken);
                settings.AdminTokenSha256 = Sha256Helper.ComputeBytesSha256(Encoding.UTF8.GetBytes(rawAdminToken));
                await db.SaveChangesAsync(ct);
            }
            else
            {
                var expectedHash = Sha256Helper.ComputeBytesSha256(Encoding.UTF8.GetBytes(existingMachineToken));
                if (!string.Equals(settings.AdminTokenSha256, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    settings.AdminTokenSha256 = expectedHash;
                    await db.SaveChangesAsync(ct);
                }
            }
        }

        ServerId = settings.ServerId;

        // Recover interrupted jobs safely (Section 15: Never blindly reprint jobs whose physical state is uncertain!)
        await RecoverInterruptedQueueOnStartupAsync(db, ct);

        // Synchronize local hardware printers
        await RefreshPrintersAsync(ct);

        // Signal queue worker for any surviving Queued jobs
        var queuedCount = await db.PrintJobs.CountAsync(j => j.Status == PrintJobStatus.Queued, ct);
        for (int i = 0; i < queuedCount; i++)
            _queueSignal.Release();
    }

    private async Task RecoverInterruptedQueueOnStartupAsync(ServerDbContext db, CancellationToken ct)
    {
        var inFlightJobs = await db.PrintJobs
            .Where(j => j.Status == PrintJobStatus.SubmittedToSpooler ||
                        j.Status == PrintJobStatus.Printing ||
                        j.Status == PrintJobStatus.Received ||
                        j.Status == PrintJobStatus.Uploading)
            .ToListAsync(ct);

        foreach (var job in inFlightJobs)
        {
            if (job.Status is PrintJobStatus.SubmittedToSpooler or PrintJobStatus.Printing)
            {
                // Reconcile against Windows Print Spooler if WindowsJobId was recorded
                var printer = await db.ManagedPrinters.FindAsync(new object[] { job.TargetPrinterId }, ct);
                if (job.WindowsJobId.HasValue && printer is not null)
                {
                    var snap = _printEngine.QueryWindowsJob(printer.SystemName, job.WindowsJobId.Value);
                    if (snap.FoundInSpooler && !snap.IsError)
                    {
                        job.Status = PrintJobStatus.Printing;
                        job.UpdatedAtUtc = DateTimeOffset.UtcNow;
                        continue;
                    }
                }

                // Uncertain physical state: move to Unknown and require human confirmation!
                job.Status = PrintJobStatus.Unknown;
                job.ErrorCode = "ERR_CRASH_UNCERTAIN_PRINT_STATE";
                job.ErrorMessageVi = "Máy chủ bị gián đoạn khi lệnh đã chuyển xuống Windows Spooler. Hệ thống tạm khóa tự động in lại để chống in trùng tài liệu.";
                job.RemediationHintVi = "Kiểm tra khay giấy đầu ra của máy in. Nhấn 'Đánh dấu đã in' nếu giấy đã ra, hoặc 'Xác nhận in lại' nếu chưa in.";
                job.UpdatedAtUtc = DateTimeOffset.UtcNow;
            }
            else if (job.Status == PrintJobStatus.Received)
            {
                if (!string.IsNullOrWhiteSpace(job.SpoolFilePath) && File.Exists(job.SpoolFilePath))
                {
                    job.Status = PrintJobStatus.Queued;
                }
                else
                {
                    job.Status = PrintJobStatus.Failed;
                    job.ErrorCode = "ERR_SPOOL_MISSING";
                    job.ErrorMessageVi = "Tệp dữ liệu spool bị thiếu sau khi khởi động lại máy chủ.";
                }
                job.UpdatedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        if (inFlightJobs.Count > 0)
            await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<PrinterInfoDto>> RefreshPrintersAsync(CancellationToken ct = default, bool broadcastAlways = true)
    {
        var discovered = _printEngine.DiscoverInstalledPrinters(includeExcludedVirtualPrinters: true);
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var existingMap = await db.ManagedPrinters.ToDictionaryAsync(p => p.PrinterId, ct);

        bool anyDefaultExists = existingMap.Values.Any(p => p.IsDefault && !p.IsVirtualOrExcluded && p.IsSharedToClients);
        bool anyMeaningfulChange = false;

        foreach (var hw in discovered)
        {
            var capsJson = JsonSerializer.Serialize(hw.Capabilities);
            if (!existingMap.TryGetValue(hw.StableId, out var entity))
            {
                anyMeaningfulChange = true;
                bool autoShare = !hw.IsVirtualOrExcluded;
                bool makeDefault = autoShare && !anyDefaultExists;
                if (makeDefault) anyDefaultExists = true;

                entity = new ManagedPrinterEntity
                {
                    PrinterId = hw.StableId,
                    SystemName = hw.SystemName,
                    FriendlyName = hw.SystemName,
                    DriverName = hw.DriverName,
                    PortName = hw.PortName,
                    Department = "Dùng chung",
                    IsSharedToClients = autoShare,
                    IsDefault = makeDefault,
                    IsVirtualOrExcluded = hw.IsVirtualOrExcluded,
                    ExclusionReason = hw.ExclusionReason,
                    Priority = 10,
                    CachedCapabilitiesJson = capsJson,
                    LastHealthState = hw.HealthState,
                    LastStatusTextVi = hw.StatusTextVi,
                    ActiveQueueCount = hw.ActiveSpoolerJobCount,
                    LastUpdatedUtc = DateTimeOffset.UtcNow
                };
                db.ManagedPrinters.Add(entity);
            }
            else
            {
                if (entity.LastHealthState != hw.HealthState ||
                    entity.ActiveQueueCount != hw.ActiveSpoolerJobCount ||
                    entity.PortName != hw.PortName ||
                    entity.DriverName != hw.DriverName)
                {
                    anyMeaningfulChange = true;
                }

                entity.SystemName = hw.SystemName;
                entity.DriverName = hw.DriverName;
                entity.PortName = hw.PortName;
                entity.IsVirtualOrExcluded = hw.IsVirtualOrExcluded;
                entity.ExclusionReason = hw.ExclusionReason;
                if (string.Equals(hw.SystemName, BrandConstants.VirtualPrinterName, StringComparison.OrdinalIgnoreCase))
                {
                    entity.IsSharedToClients = false;
                    entity.IsDefault = false;
                }
                entity.CachedCapabilitiesJson = capsJson;
                entity.LastHealthState = hw.HealthState;
                entity.LastStatusTextVi = hw.StatusTextVi;
                entity.ActiveQueueCount = hw.ActiveSpoolerJobCount;
                entity.LastUpdatedUtc = DateTimeOffset.UtcNow;
            }
        }

        await db.SaveChangesAsync(ct);
        var dtos = await GetPrintersAsync(clientIdFilter: null, includeUnsharedForAdmin: true, ct);
        if (broadcastAlways || anyMeaningfulChange)
        {
            await _hub.Clients.All.SendAsync("PrintersUpdated", dtos, ct);
        }
        return dtos;
    }

    public async Task<IReadOnlyList<PrinterInfoDto>> GetPrintersAsync(
        string? clientIdFilter,
        bool includeUnsharedForAdmin,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var todayStartUtc = DateTimeOffset.Now.Date.ToUniversalTime();

        var pagesByPrinter = await db.PrintJobs
            .AsNoTracking()
            .Where(j => j.CreatedAtUtc >= todayStartUtc && j.Status == PrintJobStatus.Completed)
            .GroupBy(j => j.TargetPrinterId)
            .Select(g => new { PrinterId = g.Key, Pages = g.Sum(x => x.ExpectedRenderedPages) })
            .ToDictionaryAsync(x => x.PrinterId, x => x.Pages, ct);

        var activeQueueByPrinter = await db.PrintJobs
            .AsNoTracking()
            .Where(j => j.Status == PrintJobStatus.Queued || j.Status == PrintJobStatus.Printing || j.Status == PrintJobStatus.SubmittedToSpooler || j.Status == PrintJobStatus.Paused)
            .GroupBy(j => j.TargetPrinterId)
            .Select(g => new { PrinterId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PrinterId, x => x.Count, ct);

        var entities = await db.ManagedPrinters
            .AsNoTracking()
            .OrderByDescending(p => p.IsDefault)
            .ThenByDescending(p => p.Priority)
            .ThenBy(p => p.FriendlyName)
            .ToListAsync(ct);

        var list = new List<PrinterInfoDto>();
        foreach (var e in entities)
        {
            if (!includeUnsharedForAdmin && !e.IsSharedToClients)
                continue;

            var allowedIds = DeserializeStringList(e.AllowedClientIdsJson);
            if (!includeUnsharedForAdmin && e.RestrictToAllowedClients && !string.IsNullOrWhiteSpace(clientIdFilter))
            {
                if (!allowedIds.Contains(clientIdFilter, StringComparer.OrdinalIgnoreCase))
                    continue;
            }

            var caps = JsonSerializer.Deserialize<PrinterCapabilitiesDto>(e.CachedCapabilitiesJson)
                       ?? _printEngine.ReadPrinterCapabilities(e.SystemName, e.PortName);

            int qCount = activeQueueByPrinter.GetValueOrDefault(e.PrinterId, 0) + e.ActiveQueueCount;
            int pagesToday = pagesByPrinter.GetValueOrDefault(e.PrinterId, 0);

            list.Add(new PrinterInfoDto(
                e.PrinterId,
                e.SystemName,
                e.FriendlyName,
                e.DriverName,
                e.PortName,
                e.Department,
                e.IsSharedToClients,
                e.IsDefault,
                e.IsVirtualOrExcluded,
                e.ExclusionReason,
                e.Priority,
                e.LastHealthState,
                e.LastStatusTextVi,
                qCount,
                pagesToday,
                caps,
                allowedIds,
                e.RestrictToAllowedClients,
                e.LastUpdatedUtc));
        }

        return list;
    }

    public async Task<(bool Ok, string MessageVi, PrinterInfoDto? Updated)> UpdatePrinterConfigAsync(
        string printerId,
        UpdatePrinterConfigRequest req,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var entity = await db.ManagedPrinters.FindAsync(new object[] { printerId }, ct);
        if (entity is null)
            return (false, "Không tìm thấy máy in cần cấu hình.", null);

        if (string.Equals(entity.SystemName, BrandConstants.VirtualPrinterName, StringComparison.OrdinalIgnoreCase) && req.IsSharedToClients)
        {
            return (false, "Không được phép bật chia sẻ chính máy in ảo Phước Hào Smart Print để chống vòng lặp in vô tận.", null);
        }

        entity.FriendlyName = string.IsNullOrWhiteSpace(req.FriendlyName) ? entity.SystemName : req.FriendlyName.Trim();
        entity.Department = string.IsNullOrWhiteSpace(req.Department) ? "Dùng chung" : req.Department.Trim();
        entity.IsSharedToClients = req.IsSharedToClients;
        entity.Priority = Math.Clamp(req.Priority, 1, 100);
        entity.RestrictToAllowedClients = req.RestrictToAllowedClients;
        if (req.AllowedClientIds is not null)
            entity.AllowedClientIdsJson = JsonSerializer.Serialize(req.AllowedClientIds);

        if (req.IsDefault && req.IsSharedToClients)
        {
            var others = await db.ManagedPrinters.Where(p => p.PrinterId != printerId && p.IsDefault).ToListAsync(ct);
            foreach (var o in others) o.IsDefault = false;
            entity.IsDefault = true;
        }
        else if (!req.IsDefault)
        {
            entity.IsDefault = false;
        }

        entity.LastUpdatedUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        var all = await GetPrintersAsync(null, includeUnsharedForAdmin: true, ct);
        await _hub.Clients.All.SendAsync("PrintersUpdated", all, ct);
        return (true, "Đã lưu cấu hình máy in thành công.", all.FirstOrDefault(p => p.Id == printerId));
    }

    public async Task<ServerInfoDto> BuildServerInfoAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var settings = await db.ServerSettings.AsNoTracking().FirstAsync(ct);
        var todayStartUtc = DateTimeOffset.Now.Date.ToUniversalTime();
        var onlineThreshold = DateTimeOffset.UtcNow.AddSeconds(-75);

        var printers = await db.ManagedPrinters.AsNoTracking().Where(p => p.IsSharedToClients).ToListAsync(ct);
        int totalPrinters = printers.Count;
        int readyPrinters = printers.Count(p => p.LastHealthState is PrinterHealthState.Ready or PrinterHealthState.Busy or PrinterHealthState.TonerLow);

        int totalClients = await db.PairedClients.CountAsync(ct);
        int onlineClients = await db.PairedClients.CountAsync(c => c.IsAuthorized && c.LastSeenUtc >= onlineThreshold, ct);

        int queuedJobs = await db.PrintJobs.CountAsync(j =>
            j.Status == PrintJobStatus.Queued ||
            j.Status == PrintJobStatus.Printing ||
            j.Status == PrintJobStatus.SubmittedToSpooler ||
            j.Status == PrintJobStatus.Paused, ct);

        int jobsToday = await db.PrintJobs.CountAsync(j => j.CreatedAtUtc >= todayStartUtc, ct);
        int completedToday = await db.PrintJobs.CountAsync(j => j.CreatedAtUtc >= todayStartUtc && j.Status == PrintJobStatus.Completed, ct);
        int failedToday = await db.PrintJobs.CountAsync(j => j.CreatedAtUtc >= todayStartUtc && j.Status == PrintJobStatus.Failed, ct);

        bool spoolerRunning = IsWindowsSpoolerRunning();

        return new ServerInfoDto(
            settings.ServerId,
            settings.ServerName,
            BrandConstants.CompanyName,
            BrandConstants.CurrentVersion,
            settings.HttpsPort,
            settings.DiscoveryPort,
            CertThumbprintSha256,
            NetworkAddressHelper.GetLocalIPv4Addresses(),
            StartedAtUtc,
            (long)(DateTimeOffset.UtcNow - StartedAtUtc).TotalSeconds,
            totalPrinters,
            readyPrinters,
            onlineClients,
            totalClients,
            queuedJobs,
            jobsToday,
            completedToday,
            failedToday,
            spoolerRunning,
            settings.IsAcceptingJobs,
            Environment.MachineName);
    }

    public async Task<PairingCodeDto> GeneratePairingCodeAsync(CreatePairingCodeRequest req, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        string code = Random.Shared.Next(100000, 999999).ToString();
        var entity = new PairingCodeEntity
        {
            Code = code,
            AllowedDepartment = string.IsNullOrWhiteSpace(req.AllowedDepartment) ? "Văn phòng" : req.AllowedDepartment.Trim(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(Math.Clamp(req.ValidMinutes, 5, 10080))
        };
        db.PairingCodes.Add(entity);
        await db.SaveChangesAsync(ct);
        return new PairingCodeDto(entity.Code, entity.AllowedDepartment, entity.CreatedAtUtc, entity.ExpiresAtUtc);
    }

    public async Task<IReadOnlyList<PairingCodeDto>> GetActivePairingCodesAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var items = await db.PairingCodes.AsNoTracking().ToListAsync(ct);
        return items
            .Where(c => !c.IsRevoked && c.ExpiresAtUtc > now)
            .OrderByDescending(c => c.CreatedAtUtc)
            .Select(c => new PairingCodeDto(c.Code, c.AllowedDepartment, c.CreatedAtUtc, c.ExpiresAtUtc))
            .ToList();
    }

    public async Task<PairClientResponse> PairClientAsync(PairClientRequest req, string remoteIp, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.DeviceId) || string.IsNullOrWhiteSpace(req.PairingCode))
            return new PairClientResponse(false, "Thiếu thông tin Device ID hoặc mã ghép nối.", null, null, null, null, null);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var codeEntity = await db.PairingCodes.FindAsync(new object[] { req.PairingCode.Trim() }, ct);
        if (codeEntity is null || codeEntity.IsRevoked || codeEntity.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            return new PairClientResponse(false, "Mã ghép nối không đúng hoặc đã hết hạn. Vui lòng lấy mã mới từ Quản trị viên.", null, null, null, null, null);
        }

        var settings = await db.ServerSettings.AsNoTracking().FirstAsync(ct);
        var rawToken = Sha256Helper.GenerateSecureToken(32);
        var tokenHash = Sha256Helper.ComputeBytesSha256(Encoding.UTF8.GetBytes(rawToken));

        var existing = await db.PairedClients.FirstOrDefaultAsync(c => c.DeviceId == req.DeviceId, ct);
        if (existing is null)
        {
            existing = new PairedClientEntity
            {
                ClientId = "cli_" + Guid.NewGuid().ToString("N")[..12],
                DeviceId = req.DeviceId.Trim(),
                DisplayName = string.IsNullOrWhiteSpace(req.MachineName) ? req.DeviceId : req.MachineName.Trim(),
                MachineName = req.MachineName.Trim(),
                LastUserName = req.UserName.Trim(),
                Department = codeEntity.AllowedDepartment,
                IpAddress = string.IsNullOrWhiteSpace(remoteIp) ? req.IpAddress : remoteIp,
                OsVersion = req.OsVersion,
                ClientVersion = req.ClientVersion,
                TokenSha256 = tokenHash,
                IsAuthorized = true,
                PairedAtUtc = DateTimeOffset.UtcNow,
                LastSeenUtc = DateTimeOffset.UtcNow
            };
            db.PairedClients.Add(existing);
        }
        else
        {
            existing.MachineName = req.MachineName.Trim();
            existing.LastUserName = req.UserName.Trim();
            existing.IpAddress = string.IsNullOrWhiteSpace(remoteIp) ? req.IpAddress : remoteIp;
            existing.OsVersion = req.OsVersion;
            existing.ClientVersion = req.ClientVersion;
            existing.TokenSha256 = tokenHash;
            existing.IsAuthorized = true;
            existing.LastSeenUtc = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        _logger.Information("Đã ghép nối thành công Client '{Machine}' (DeviceId={DeviceId}, IP={Ip})", existing.MachineName, existing.DeviceId, existing.IpAddress);

        await BroadcastClientsUpdatedAsync(ct);

        return new PairClientResponse(
            true,
            "Ghép nối với máy chủ Phước Hào thành công!",
            existing.ClientId,
            rawToken,
            settings.ServerId,
            settings.ServerName,
            CertThumbprintSha256);
    }

    public async Task<VerifyClientRebindResponse> VerifyClientCertRebindAsync(
        VerifyClientRebindRequest req,
        string remoteIp,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.DeviceId) ||
            string.IsNullOrWhiteSpace(req.ClientNonce) ||
            req.ClientNonce.Trim().Length < 16 ||
            string.IsNullOrWhiteSpace(req.ObservedCertThumbprintSha256) ||
            string.IsNullOrWhiteSpace(req.ClientHmacProofHex))
        {
            return new VerifyClientRebindResponse(false, null, null, null, null, null, "Yêu cầu xác thực lại chứng chỉ không hợp lệ.");
        }

        var observedClean = req.ObservedCertThumbprintSha256.Replace(":", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        if (!string.Equals(observedClean, CertThumbprintSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new VerifyClientRebindResponse(false, null, null, null, null, null, "Vân tay chứng chỉ TLS quan sát không khớp với Máy chủ.");
        }

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var settings = await db.ServerSettings.AsNoTracking().FirstOrDefaultAsync(ct);
        if (settings is null)
            return new VerifyClientRebindResponse(false, null, null, null, null, null, "Máy chủ chưa hoàn tất khởi tạo.");

        var client = await db.PairedClients.FirstOrDefaultAsync(c => c.DeviceId == req.DeviceId.Trim(), ct);
        if (client is null || !client.IsAuthorized || string.IsNullOrWhiteSpace(client.TokenSha256))
        {
            return new VerifyClientRebindResponse(false, null, null, null, null, null, "Thiết bị chưa ghép nối hoặc đã bị thu hồi quyền.");
        }

        var expectedClientProof = HmacRebindProofHelper.ComputeClientProofHex(
            client.TokenSha256,
            client.DeviceId,
            settings.ServerId,
            CertThumbprintSha256,
            req.ClientNonce);

        if (!HmacRebindProofHelper.FixedTimeHexEquals(expectedClientProof, req.ClientHmacProofHex))
        {
            return new VerifyClientRebindResponse(false, null, null, null, null, null, "Chữ ký xác thực Token không khớp.");
        }

        if (!string.IsNullOrWhiteSpace(remoteIp))
            client.IpAddress = remoteIp;
        client.LastSeenUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        var serverProof = HmacRebindProofHelper.ComputeServerProofHex(
            client.TokenSha256,
            client.DeviceId,
            settings.ServerId,
            CertThumbprintSha256,
            req.ClientNonce);

        _logger.Information(
            "Đã tự động đồng bộ lại vân tay chứng chỉ TLS cho Client '{Machine}' (DeviceId={DeviceId}, IP={Ip}) không cần ghép nối lại.",
            client.MachineName, client.DeviceId, client.IpAddress);

        return new VerifyClientRebindResponse(
            true,
            settings.ServerId,
            settings.ServerName,
            Environment.MachineName,
            CertThumbprintSha256,
            serverProof,
            null);
    }

    public async Task<ClientHeartbeatResponse> RecordHeartbeatAsync(
        string clientId,
        ClientHeartbeatRequest req,
        string remoteIp,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var client = await db.PairedClients.FindAsync(new object[] { clientId }, ct);
        if (client is null)
            return new ClientHeartbeatResponse(false, false, ServerId, DateTimeOffset.UtcNow, 0);

        client.LastSeenUtc = DateTimeOffset.UtcNow;
        client.LastUserName = req.UserName;
        client.MachineName = req.MachineName;
        client.OsVersion = req.OsVersion;
        client.ClientVersion = req.ClientVersion;
        if (!string.IsNullOrWhiteSpace(remoteIp))
            client.IpAddress = remoteIp;

        await db.SaveChangesAsync(ct);

        int readyPrinters = await db.ManagedPrinters.CountAsync(
            p => p.IsSharedToClients &&
                 (p.LastHealthState == PrinterHealthState.Ready || p.LastHealthState == PrinterHealthState.Busy || p.LastHealthState == PrinterHealthState.TonerLow), ct);

        return new ClientHeartbeatResponse(true, client.IsAuthorized, ServerId, DateTimeOffset.UtcNow, readyPrinters);
    }

    public async Task<IReadOnlyList<ClientNodeDto>> GetClientsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var onlineThreshold = DateTimeOffset.UtcNow.AddSeconds(-75);
        var list = await db.PairedClients.AsNoTracking().ToListAsync(ct);
        return list
            .OrderByDescending(c => c.LastSeenUtc)
            .Select(c => new ClientNodeDto(
                c.ClientId,
                c.DeviceId,
                c.DisplayName,
                c.MachineName,
                c.LastUserName,
                c.Department,
                c.IpAddress,
                c.OsVersion,
                c.ClientVersion,
                c.IsAuthorized && c.LastSeenUtc >= onlineThreshold,
                c.IsAuthorized,
                c.PreferredPrinterId,
                c.TotalJobsSubmitted,
                c.LastSeenUtc,
                c.PairedAtUtc))
            .ToList();
    }

    public async Task<(bool Ok, string MessageVi)> UpdateClientAsync(string clientId, UpdateClientNodeRequest req, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var client = await db.PairedClients.FindAsync(new object[] { clientId }, ct);
        if (client is null) return (false, "Không tìm thấy máy trạm Client.");

        client.DisplayName = string.IsNullOrWhiteSpace(req.DisplayName) ? client.MachineName : req.DisplayName.Trim();
        client.Department = string.IsNullOrWhiteSpace(req.Department) ? "Văn phòng" : req.Department.Trim();
        client.IsAuthorized = req.IsAuthorized;
        client.PreferredPrinterId = req.PreferredPrinterId;
        await db.SaveChangesAsync(ct);
        await BroadcastClientsUpdatedAsync(ct);
        return (true, "Đã cập nhật thông tin máy Client.");
    }

    public async Task<(bool Ok, string MessageVi)> RevokeOrDisconnectClientAsync(string clientId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var client = await db.PairedClients.FindAsync(new object[] { clientId }, ct);
        if (client is null) return (false, "Không tìm thấy máy trạm Client.");

        client.IsAuthorized = false;
        client.TokenSha256 = "REVOKED_" + Guid.NewGuid().ToString("N");
        await db.SaveChangesAsync(ct);
        await BroadcastClientsUpdatedAsync(ct);
        await _hub.Clients.Group($"Client:{clientId}").SendAsync("AccessRevoked", "Quyền kết nối đã bị Quản trị viên thu hồi.", ct);
        return (true, $"Đã thu hồi quyền và ngắt kết nối máy '{client.DisplayName}'.");
    }

    public async Task<(int HttpStatus, SubmitPrintJobResponse? Response, string? ErrorVi)> AcceptPrintJobAsync(
        string authenticatedClientId,
        bool isAdminCaller,
        SubmitPrintJobMetadataDto meta,
        Stream uploadedPdfStream,
        CancellationToken ct = default)
    {
        if (meta.JobId == Guid.Empty)
            return (400, null, "JobId không hợp lệ.");

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var settings = await db.ServerSettings.AsNoTracking().FirstAsync(ct);

        // 1. Idempotency & Anti-Duplicate check BEFORE writing new job!
        var existingJob = await db.PrintJobs.AsNoTracking().FirstOrDefaultAsync(j => j.JobId == meta.JobId, ct);
        if (existingJob is not null)
        {
            if (!string.Equals(existingJob.Sha256Checksum, meta.Sha256Checksum, StringComparison.OrdinalIgnoreCase))
            {
                return (409, null, "Xung đột JobId với mã kiểm tra SHA-256 khác nhau.");
            }

            var dto = MapJobDto(existingJob);
            return (200, new SubmitPrintJobResponse(
                existingJob.JobId,
                WasDuplicateIdempotent: true,
                existingJob.Status,
                "Lệnh in này đã được máy chủ tiếp nhận trước đó (Chống in trùng Idempotent).",
                dto), null);
        }

        if (!settings.IsAcceptingJobs)
            return (503, null, "Máy chủ hiện đang tạm dừng tiếp nhận lệnh in mới theo cấu hình của Quản trị viên.");

        // 2. Check target printer existence & Client RBAC permission
        var printer = await db.ManagedPrinters.AsNoTracking().FirstOrDefaultAsync(p => p.PrinterId == meta.Ticket.TargetPrinterId, ct);
        if (printer is null)
            return (404, null, "Không tìm thấy máy in đích trên máy chủ.");

        if (!isAdminCaller)
        {
            if (!printer.IsSharedToClients ||
                string.Equals(printer.SystemName, BrandConstants.VirtualPrinterName, StringComparison.OrdinalIgnoreCase))
            {
                return (403, null, $"Máy in '{printer.FriendlyName}' hiện không mở chia sẻ cho nhân viên.");
            }

            if (printer.RestrictToAllowedClients)
            {
                var allowed = DeserializeStringList(printer.AllowedClientIdsJson);
                if (!allowed.Contains(authenticatedClientId, StringComparer.OrdinalIgnoreCase))
                    return (403, null, $"Máy tính của bạn chưa được cấp quyền sử dụng máy in '{printer.FriendlyName}'.");
            }
        }

        // 3. Check available disk space in Spool directory (minimum 150 MB free safety margin)
        var rootDrive = Path.GetPathRoot(SpoolDirectory);
        if (!string.IsNullOrWhiteSpace(rootDrive))
        {
            var di = new DriveInfo(rootDrive);
            if (di.AvailableFreeSpace < 150L * 1024 * 1024)
            {
                return (507, null, "Ổ cứng lưu hàng đợi trên máy chủ gần đầy (< 150 MB trống). Vui lòng báo Quản trị viên.");
            }
        }

        // 4. Stream uploaded document to temp file, verify size, %PDF- magic header, %%EOF, and SHA-256!
        var maxBytes = settings.MaxUploadSizeMb * 1024L * 1024L;
        var spoolPath = AppPaths.EnsureSafeChildPath(SpoolDirectory, $"{meta.JobId:N}.pdf");
        var tempUploadPath = spoolPath + ".part";

        try
        {
            await using (var fs = new FileStream(tempUploadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                while ((read = await uploadedPdfStream.ReadAsync(buffer, ct)) > 0)
                {
                    totalRead += read;
                    if (totalRead > maxBytes)
                    {
                        fs.Close();
                        TryDeleteFile(tempUploadPath);
                        return (413, null, $"Tài liệu vượt quá dung lượng tối đa cho phép ({settings.MaxUploadSizeMb} MB).");
                    }
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                await fs.FlushAsync(ct);
            }

            var (validPdf, pdfErr) = Sha256Helper.ValidatePdfFile(tempUploadPath, maxBytes);
            if (!validPdf)
            {
                TryDeleteFile(tempUploadPath);
                return (400, null, pdfErr);
            }

            var computedSha = await Sha256Helper.ComputeFileSha256Async(tempUploadPath, ct);
            if (!string.Equals(computedSha, meta.Sha256Checksum, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(tempUploadPath);
                return (400, null, "Mã kiểm tra toàn vẹn SHA-256 không khớp. Tệp bị lỗi trên đường truyền mạng.");
            }

            File.Move(tempUploadPath, spoolPath, overwrite: true);
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempUploadPath);
            _logger.Error(ex, "Lỗi khi lưu tệp Spool cho lệnh in {JobId}", meta.JobId);
            return (500, null, $"Lỗi ghi tệp hàng đợi trên máy chủ: {ex.Message}");
        }

        var inspection = PdfDocumentService.InspectPdf(spoolPath);
        var (rangeOk, rangeErr, pagesToPrint) = PageRangeParser.Parse(meta.Ticket.PageRangeExpression, inspection.PageCount, meta.Ticket.PageSubset);
        if (!rangeOk)
        {
            TryDeleteFile(spoolPath);
            return (400, null, rangeErr);
        }

        int copies = Math.Clamp(meta.Ticket.Copies, 1, 999);
        int expectedPages = pagesToPrint.Count * copies;

        var clientEntity = await db.PairedClients.FindAsync(new object[] { authenticatedClientId }, ct);
        if (clientEntity is not null)
        {
            clientEntity.TotalJobsSubmitted += 1;
            clientEntity.LastSeenUtc = DateTimeOffset.UtcNow;
        }

        var jobEntity = new PrintJobEntity
        {
            JobId = meta.JobId,
            ClientId = authenticatedClientId,
            DeviceId = meta.DeviceId,
            MachineName = string.IsNullOrWhiteSpace(meta.MachineName) ? (clientEntity?.MachineName ?? "Client") : meta.MachineName,
            UserName = string.IsNullOrWhiteSpace(meta.UserName) ? "User" : meta.UserName,
            Department = clientEntity?.Department ?? (string.IsNullOrWhiteSpace(meta.Department) ? "Văn phòng" : meta.Department),
            TargetPrinterId = printer.PrinterId,
            TargetPrinterName = printer.FriendlyName,
            DocumentName = AppPaths.SanitizeFileName(meta.DocumentName),
            SourcePageCount = inspection.PageCount,
            ExpectedRenderedPages = expectedPages,
            Copies = copies,
            PaperName = meta.Ticket.PaperName,
            Orientation = meta.Ticket.Orientation,
            Duplex = meta.Ticket.Duplex,
            ColorMode = meta.Ticket.ColorMode,
            FileSizeBytes = new FileInfo(spoolPath).Length,
            Sha256Checksum = meta.Sha256Checksum.ToLowerInvariant(),
            SpoolFilePath = spoolPath,
            TicketJson = JsonSerializer.Serialize(meta.Ticket),
            Priority = printer.Priority,
            Status = PrintJobStatus.Queued,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        db.PrintJobs.Add(jobEntity);
        await db.SaveChangesAsync(ct);

        var createdDto = MapJobDto(jobEntity);
        await NotifyJobChangedAsync(createdDto, ct);

        _queueSignal.Release();

        return (201, new SubmitPrintJobResponse(
            createdDto.JobId,
            WasDuplicateIdempotent: false,
            createdDto.Status,
            $"Máy chủ đã tiếp nhận lệnh in '{createdDto.DocumentName}' vào hàng đợi '{printer.FriendlyName}'.",
            createdDto), null);
    }

    public async Task ProcessNextQueuedJobAsync(CancellationToken serviceStopToken)
    {
        await _queueSignal.WaitAsync(TimeSpan.FromSeconds(3), serviceStopToken);

        Guid? pickedJobId = null;
        string? systemPrinterName = null;
        string? spoolPath = null;
        string docTitle = "";
        PrintTicketDto? ticket = null;
        int retainMinutes = 0;

        await using (var db = await _dbFactory.CreateDbContextAsync(serviceStopToken))
        {
            var settings = await db.ServerSettings.AsNoTracking().FirstOrDefaultAsync(serviceStopToken);
            retainMinutes = settings?.RetainSpoolFilesMinutes ?? 0;

            var candidates = await db.PrintJobs
                .Where(j => j.Status == PrintJobStatus.Queued)
                .ToListAsync(serviceStopToken);

            var nextJob = candidates
                .OrderByDescending(j => j.Priority)
                .ThenBy(j => j.CreatedAtUtc)
                .FirstOrDefault();

            if (nextJob is null)
                return;

            var printer = await db.ManagedPrinters.FindAsync(new object[] { nextJob.TargetPrinterId }, serviceStopToken);
            if (printer is null)
            {
                nextJob.Status = PrintJobStatus.Failed;
                nextJob.ErrorCode = "ERR_PRINTER_REMOVED";
                nextJob.ErrorMessageVi = "Máy in đích không còn tồn tại trên máy chủ.";
                nextJob.UpdatedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(serviceStopToken);
                await NotifyJobChangedAsync(MapJobDto(nextJob), serviceStopToken);
                return;
            }

            nextJob.Status = PrintJobStatus.SubmittedToSpooler;
            nextJob.ErrorCode = null;
            nextJob.ErrorMessageVi = null;
            nextJob.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(serviceStopToken);

            pickedJobId = nextJob.JobId;
            systemPrinterName = printer.SystemName;
            spoolPath = nextJob.SpoolFilePath;
            docTitle = $"{nextJob.DocumentName} ({nextJob.UserName})";
            ticket = JsonSerializer.Deserialize<PrintTicketDto>(nextJob.TicketJson)
                     ?? new PrintTicketDto(printer.PrinterId, printer.FriendlyName);

            await NotifyJobChangedAsync(MapJobDto(nextJob), serviceStopToken);
        }

        if (pickedJobId is null || string.IsNullOrWhiteSpace(spoolPath) || ticket is null || systemPrinterName is null)
            return;

        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(serviceStopToken);
        _activeJobTokens[pickedJobId.Value] = jobCts;

        try
        {
            string? overridePath = null;
            if (!string.IsNullOrWhiteSpace(TestOutputDirectoryOverride))
            {
                Directory.CreateDirectory(TestOutputDirectoryOverride);
                overridePath = Path.Combine(TestOutputDirectoryOverride, $"{pickedJobId.Value:N}.pdf");
            }

            var execResult = await _printEngine.ExecutePrintJobAsync(
                systemPrinterName,
                docTitle,
                spoolPath,
                ticket,
                onWindowsJobStarted: async winJobId =>
                {
                    await using var dbInner = await _dbFactory.CreateDbContextAsync(CancellationToken.None);
                    var j = await dbInner.PrintJobs.FindAsync(pickedJobId.Value);
                    if (j is not null)
                    {
                        j.WindowsJobId = winJobId;
                        if (j.Status == PrintJobStatus.Cancelled || jobCts.IsCancellationRequested)
                        {
                            _printEngine.ControlWindowsJob(systemPrinterName, winJobId, 3);
                            return;
                        }
                        j.Status = PrintJobStatus.Printing;
                        j.UpdatedAtUtc = DateTimeOffset.UtcNow;
                        await dbInner.SaveChangesAsync();
                        await NotifyJobChangedAsync(MapJobDto(j), CancellationToken.None);
                    }
                },
                overrideOutputFilePath: overridePath,
                ct: jobCts.Token);

            await using var dbFinal = await _dbFactory.CreateDbContextAsync(CancellationToken.None);
            var finalJob = await dbFinal.PrintJobs.FindAsync(pickedJobId.Value);
            if (finalJob is null) return;

            if (finalJob.Status == PrintJobStatus.Cancelled)
            {
                CleanupSpoolIfEligible(finalJob, forceNow: true);
                await dbFinal.SaveChangesAsync();
                await NotifyJobChangedAsync(MapJobDto(finalJob), CancellationToken.None);
                return;
            }

            if (execResult.Succeeded)
            {
                finalJob.Status = PrintJobStatus.Completed;
                finalJob.ActualPagesPrinted = execResult.ActualPagesReportedBySpooler;
                finalJob.CompletedAtUtc = DateTimeOffset.UtcNow;
                finalJob.UpdatedAtUtc = DateTimeOffset.UtcNow;
                if (retainMinutes <= 0)
                {
                    CleanupSpoolIfEligible(finalJob, forceNow: true);
                }
            }
            else
            {
                finalJob.Status = execResult.ErrorCode == "ERR_CANCELLED" ? PrintJobStatus.Cancelled : PrintJobStatus.Failed;
                finalJob.ErrorCode = execResult.ErrorCode;
                finalJob.ErrorMessageVi = execResult.ErrorMessageVi;
                finalJob.RemediationHintVi = execResult.RemediationHintVi;
                finalJob.UpdatedAtUtc = DateTimeOffset.UtcNow;
            }

            await dbFinal.SaveChangesAsync();
            await NotifyJobChangedAsync(MapJobDto(finalJob), CancellationToken.None);
        }
        finally
        {
            _activeJobTokens.TryRemove(pickedJobId.Value, out _);
        }
    }

    public async Task<PrintJobDto?> GetJobByIdAsync(Guid jobId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var j = await db.PrintJobs.AsNoTracking().FirstOrDefaultAsync(x => x.JobId == jobId, ct);
        return j is null ? null : MapJobDto(j);
    }

    public async Task<IReadOnlyList<PrintJobDto>> GetActiveQueueAsync(string? restrictToClientId, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var q = db.PrintJobs.AsNoTracking().Where(j =>
            j.Status == PrintJobStatus.Queued ||
            j.Status == PrintJobStatus.Paused ||
            j.Status == PrintJobStatus.SubmittedToSpooler ||
            j.Status == PrintJobStatus.Printing ||
            j.Status == PrintJobStatus.Unknown ||
            j.Status == PrintJobStatus.Failed);

        if (!string.IsNullOrWhiteSpace(restrictToClientId))
            q = q.Where(j => j.ClientId == restrictToClientId);

        var list = await q.ToListAsync(ct);
        return list
            .OrderByDescending(j => j.Status == PrintJobStatus.Printing)
            .ThenByDescending(j => j.Priority)
            .ThenBy(j => j.CreatedAtUtc)
            .Take(200)
            .Select(MapJobDto)
            .ToList();
    }

    public async Task<IReadOnlyList<PrintJobDto>> GetJobHistoryAsync(
        string? restrictToClientId,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        string? printerId,
        string? department,
        string? search,
        PrintJobStatus? status,
        int limit = 500,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var q = db.PrintJobs.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(restrictToClientId))
            q = q.Where(j => j.ClientId == restrictToClientId);
        if (!string.IsNullOrWhiteSpace(printerId))
            q = q.Where(j => j.TargetPrinterId == printerId);
        if (!string.IsNullOrWhiteSpace(department))
            q = q.Where(j => j.Department == department);
        if (status.HasValue)
            q = q.Where(j => j.Status == status.Value);

        var items = await q.ToListAsync(ct);
        IEnumerable<PrintJobEntity> filtered = items;

        if (fromUtc.HasValue)
            filtered = filtered.Where(j => j.CreatedAtUtc >= fromUtc.Value);
        if (toUtc.HasValue)
            filtered = filtered.Where(j => j.CreatedAtUtc <= toUtc.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            filtered = filtered.Where(j =>
                j.DocumentName.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                j.UserName.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                j.MachineName.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                j.TargetPrinterName.Contains(s, StringComparison.OrdinalIgnoreCase));
        }

        return filtered
            .OrderByDescending(j => j.CreatedAtUtc)
            .Take(Math.Clamp(limit, 1, 5000))
            .Select(MapJobDto)
            .ToList();
    }

    public async Task<(bool Ok, string MessageVi, PrintJobDto? Job)> CancelJobAsync(
        Guid jobId,
        string callerClientId,
        bool isAdmin,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var job = await db.PrintJobs.FindAsync(new object[] { jobId }, ct);
        if (job is null) return (false, "Không tìm thấy lệnh in.", null);

        if (!isAdmin && !string.Equals(job.ClientId, callerClientId, StringComparison.OrdinalIgnoreCase))
            return (false, "Bạn không có quyền hủy lệnh in của người khác.", null);

        if (job.Status is PrintJobStatus.Completed or PrintJobStatus.Cancelled)
            return (false, $"Lệnh in đã ở trạng thái '{job.Status.ToVi()}', không thể hủy.", MapJobDto(job));

        if (_activeJobTokens.TryGetValue(jobId, out var runningCts))
            await runningCts.CancelAsync();

        if (job.WindowsJobId.HasValue)
        {
            var prt = await db.ManagedPrinters.FindAsync(new object[] { job.TargetPrinterId }, ct);
            if (prt is not null)
                _printEngine.ControlWindowsJob(prt.SystemName, job.WindowsJobId.Value, 3); // JOB_CONTROL_CANCEL
        }

        job.Status = PrintJobStatus.Cancelled;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;
        CleanupSpoolIfEligible(job, forceNow: true);
        await db.SaveChangesAsync(ct);

        var dto = MapJobDto(job);
        await NotifyJobChangedAsync(dto, ct);
        return (true, "Đã hủy lệnh in thành công.", dto);
    }

    public async Task<(int StatusCode, ClearQueueResponse Response)> ClearQueueAsync(
        string callerClientId,
        string callerName,
        bool isAdmin,
        ClearQueueRequest? req,
        CancellationToken ct = default)
    {
        string? effectiveClientId;
        if (!isAdmin)
        {
            if (string.IsNullOrWhiteSpace(callerClientId))
            {
                return (401, new ClearQueueResponse(
                    false, 0, null, "", "Không xác định được định danh máy Client.", Array.Empty<Guid>()));
            }

            // Strict isolation: Client A can NEVER clear Client B's queue or pass null/ALL
            if (!string.IsNullOrWhiteSpace(req?.TargetClientId) &&
                !string.Equals(req.TargetClientId, callerClientId, StringComparison.OrdinalIgnoreCase))
            {
                return (403, new ClearQueueResponse(
                    false, 0, callerClientId, callerName,
                    "Từ chối truy cập: Máy Client chỉ được phép xóa hàng chờ của chính máy mình.",
                    Array.Empty<Guid>()));
            }

            effectiveClientId = callerClientId;
        }
        else
        {
            effectiveClientId = string.IsNullOrWhiteSpace(req?.TargetClientId)
                ? null
                : req.TargetClientId.Trim();
        }

        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        string scopeDisplayVi = "Tất cả máy Client";
        if (!string.IsNullOrWhiteSpace(effectiveClientId))
        {
            var clientEntity = await db.PairedClients.AsNoTracking()
                .FirstOrDefaultAsync(c => c.ClientId == effectiveClientId, ct);
            scopeDisplayVi = clientEntity is not null
                ? $"{clientEntity.DisplayName} ({clientEntity.LastUserName})"
                : callerName;
        }

        var query = db.PrintJobs.Where(j =>
            j.Status != PrintJobStatus.Completed &&
            j.Status != PrintJobStatus.Cancelled);

        if (!string.IsNullOrWhiteSpace(effectiveClientId))
        {
            query = query.Where(j => j.ClientId == effectiveClientId);
        }

        var jobsToClear = await query.ToListAsync(ct);
        if (jobsToClear.Count == 0)
        {
            var emptyMsg = string.IsNullOrWhiteSpace(effectiveClientId)
                ? "Hiện không có lệnh in nào đang chờ hoặc bị treo trên Máy chủ."
                : $"Không có lệnh in nào đang treo của '{scopeDisplayVi}' trên Máy chủ.";

            return (200, new ClearQueueResponse(
                true, 0, effectiveClientId, scopeDisplayVi, emptyMsg, Array.Empty<Guid>()));
        }

        var printersById = await db.ManagedPrinters.AsNoTracking()
            .ToDictionaryAsync(p => p.PrinterId, p => p, StringComparer.OrdinalIgnoreCase, ct);

        var clearedIds = new List<Guid>(jobsToClear.Count);
        var affectedClientIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cancelNote = isAdmin
            ? (string.IsNullOrWhiteSpace(effectiveClientId)
                ? "Đã dọn toàn bộ hàng chờ từ Quản trị viên Server."
                : $"Đã dọn hàng chờ của máy '{scopeDisplayVi}' từ Quản trị viên Server.")
            : $"Đã hủy theo yêu cầu dọn hàng chờ từ máy Client '{scopeDisplayVi}'.";

        foreach (var job in jobsToClear)
        {
            if (_activeJobTokens.TryGetValue(job.JobId, out var runningCts))
            {
                try { await runningCts.CancelAsync(); } catch { }
            }

            if (job.WindowsJobId.HasValue && printersById.TryGetValue(job.TargetPrinterId, out var prt))
            {
                try { _printEngine.ControlWindowsJob(prt.SystemName, job.WindowsJobId.Value, 3); } catch { }
            }

            job.Status = PrintJobStatus.Cancelled;
            job.ErrorMessageVi = cancelNote;
            job.RemediationHintVi = null;
            job.UpdatedAtUtc = DateTimeOffset.UtcNow;
            CleanupSpoolIfEligible(job, forceNow: true);

            clearedIds.Add(job.JobId);
            if (!string.IsNullOrWhiteSpace(job.ClientId))
                affectedClientIds.Add(job.ClientId);
        }

        await db.SaveChangesAsync(ct);

        var summaryVi = isAdmin
            ? (string.IsNullOrWhiteSpace(effectiveClientId)
                ? $"Quản trị viên đã dọn sạch toàn bộ {clearedIds.Count} lệnh in trong hàng chờ Máy chủ."
                : $"Quản trị viên đã dọn sạch {clearedIds.Count} lệnh in của máy '{scopeDisplayVi}'.")
            : $"Máy Client '{scopeDisplayVi}' đã gửi yêu cầu dọn sạch {clearedIds.Count} lệnh in đang treo của máy đó.";

        _logger.Information("[CLEAR-QUEUE] {Summary}", summaryVi);

        var response = new ClearQueueResponse(
            true,
            clearedIds.Count,
            effectiveClientId,
            scopeDisplayVi,
            summaryVi,
            clearedIds);

        // Notify Admins and strictly the affected Client(s) in real time
        foreach (var job in jobsToClear)
        {
            var dto = MapJobDto(job);
            await _hub.Clients.Group("Admins").SendAsync("JobUpdated", dto, ct);
            if (!string.IsNullOrWhiteSpace(job.ClientId))
            {
                await _hub.Clients.Group($"Client:{job.ClientId}").SendAsync("JobUpdated", dto, ct);
            }
        }

        await _hub.Clients.Group("Admins").SendAsync("QueueCleared", response, ct);
        foreach (var cid in affectedClientIds)
        {
            await _hub.Clients.Group($"Client:{cid}").SendAsync("QueueCleared", response, ct);
        }

        var health = await BuildServerInfoAsync(ct);
        await _hub.Clients.All.SendAsync("ServerHealthUpdated", health, ct);

        return (200, response);
    }

    public async Task<(bool Ok, string MessageVi, PrintJobDto? Job)> PauseOrResumeJobAsync(Guid jobId, bool pause, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var job = await db.PrintJobs.FindAsync(new object[] { jobId }, ct);
        if (job is null) return (false, "Không tìm thấy lệnh in.", null);

        if (pause && job.Status == PrintJobStatus.Queued)
        {
            job.Status = PrintJobStatus.Paused;
            job.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            var dto = MapJobDto(job);
            await NotifyJobChangedAsync(dto, ct);
            return (true, "Đã tạm dừng lệnh in.", dto);
        }

        if (!pause && job.Status == PrintJobStatus.Paused)
        {
            job.Status = PrintJobStatus.Queued;
            job.UpdatedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            _queueSignal.Release();
            var dto = MapJobDto(job);
            await NotifyJobChangedAsync(dto, ct);
            return (true, "Đã tiếp tục đưa lệnh vào hàng đợi in.", dto);
        }

        return (false, $"Không thể thực hiện thao tác trên trạng thái '{job.Status.ToVi()}'.", MapJobDto(job));
    }

    public async Task<(bool Ok, string MessageVi, PrintJobDto? Job)> ChangeJobPriorityAsync(Guid jobId, int newPriority, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var job = await db.PrintJobs.FindAsync(new object[] { jobId }, ct);
        if (job is null) return (false, "Không tìm thấy lệnh in.", null);

        job.Priority = Math.Clamp(newPriority, 1, 100);
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        var dto = MapJobDto(job);
        await NotifyJobChangedAsync(dto, ct);
        return (true, $"Đã đổi độ ưu tiên lệnh in thành {job.Priority}.", dto);
    }

    public async Task<(bool Ok, string MessageVi, PrintJobDto? Job)> RetryFailedJobAsync(
        Guid jobId,
        string callerClientId,
        bool isAdmin,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var job = await db.PrintJobs.FindAsync(new object[] { jobId }, ct);
        if (job is null) return (false, "Không tìm thấy lệnh in.", null);

        if (!isAdmin && !string.Equals(job.ClientId, callerClientId, StringComparison.OrdinalIgnoreCase))
            return (false, "Bạn không có quyền thao tác lệnh in này.", null);

        if (job.Status == PrintJobStatus.Unknown)
            return (false, "Lệnh có trạng thái vật lý Chưa xác định — vui lòng dùng chức năng Xác nhận trạng thái Unknown để tránh in trùng.", MapJobDto(job));

        if (job.Status != PrintJobStatus.Failed)
            return (false, "Chỉ có thể thử lại các lệnh đang ở trạng thái Lỗi.", MapJobDto(job));

        if (string.IsNullOrWhiteSpace(job.SpoolFilePath) || !File.Exists(job.SpoolFilePath))
            return (false, "Tệp dữ liệu spool không còn trên máy chủ. Vui lòng thực hiện in lại từ Client.", MapJobDto(job));

        job.Status = PrintJobStatus.Queued;
        job.ErrorCode = null;
        job.ErrorMessageVi = null;
        job.RemediationHintVi = null;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        _queueSignal.Release();
        var dto = MapJobDto(job);
        await NotifyJobChangedAsync(dto, ct);
        return (true, "Đã đưa lệnh lỗi quay lại hàng đợi để in lại.", dto);
    }

    public async Task<(bool Ok, string MessageVi, PrintJobDto? Job)> RedirectJobPrinterAsync(
        Guid jobId,
        RedirectJobRequest req,
        CancellationToken ct = default)
    {
        if (!req.ConfirmedByAdmin)
            return (false, "Cần xác nhận của Quản trị viên trước khi chuyển lệnh sang máy in khác.", null);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var job = await db.PrintJobs.FindAsync(new object[] { jobId }, ct);
        if (job is null) return (false, "Không tìm thấy lệnh in.", null);

        if (job.Status is not (PrintJobStatus.Queued or PrintJobStatus.Paused or PrintJobStatus.Failed))
            return (false, "Chỉ được chuyển máy in đối với lệnh chưa in (Đang chờ, Tạm dừng hoặc Lỗi).", MapJobDto(job));

        var newPrinter = await db.ManagedPrinters.FindAsync(new object[] { req.TargetPrinterId }, ct);
        if (newPrinter is null || newPrinter.IsVirtualOrExcluded)
            return (false, "Máy in đích mới không hợp lệ hoặc là máy in ảo.", null);

        if (string.IsNullOrWhiteSpace(job.SpoolFilePath) || !File.Exists(job.SpoolFilePath))
            return (false, "Tệp dữ liệu spool không còn trên máy chủ.", null);

        var oldTicket = JsonSerializer.Deserialize<PrintTicketDto>(job.TicketJson)
                        ?? new PrintTicketDto(newPrinter.PrinterId, newPrinter.FriendlyName);
        var updatedTicket = oldTicket with
        {
            TargetPrinterId = newPrinter.PrinterId,
            TargetPrinterName = newPrinter.FriendlyName
        };

        job.TargetPrinterId = newPrinter.PrinterId;
        job.TargetPrinterName = newPrinter.FriendlyName;
        job.TicketJson = JsonSerializer.Serialize(updatedTicket);
        job.Status = PrintJobStatus.Queued;
        job.ErrorCode = null;
        job.ErrorMessageVi = null;
        job.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        _queueSignal.Release();
        var dto = MapJobDto(job);
        await NotifyJobChangedAsync(dto, ct);
        return (true, $"Đã chuyển lệnh in sang máy in '{newPrinter.FriendlyName}'.", dto);
    }

    public async Task<(bool Ok, string MessageVi, PrintJobDto? Job)> ResolveUnknownJobAsync(
        Guid jobId,
        ResolveUnknownJobRequest req,
        CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var job = await db.PrintJobs.FindAsync(new object[] { jobId }, ct);
        if (job is null) return (false, "Không tìm thấy lệnh in.", null);
        if (job.Status != PrintJobStatus.Unknown)
            return (false, "Lệnh in không ở trạng thái Chưa xác định.", MapJobDto(job));

        switch (req.Resolution)
        {
            case "MarkCompleted":
                job.Status = PrintJobStatus.Completed;
                job.CompletedAtUtc = DateTimeOffset.UtcNow;
                job.ErrorMessageVi = null;
                CleanupSpoolIfEligible(job, forceNow: true);
                break;

            case "ReprintConfirmed":
                if (string.IsNullOrWhiteSpace(job.SpoolFilePath) || !File.Exists(job.SpoolFilePath))
                    return (false, "Tệp dữ liệu gốc đã hết hạn lưu trữ, vui lòng gửi lại lệnh từ Client.", MapJobDto(job));
                job.Status = PrintJobStatus.Queued;
                job.WindowsJobId = null;
                job.ErrorCode = null;
                job.ErrorMessageVi = null;
                _queueSignal.Release();
                break;

            default:
                job.Status = PrintJobStatus.Cancelled;
                CleanupSpoolIfEligible(job, forceNow: true);
                break;
        }

        job.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        var dto = MapJobDto(job);
        await NotifyJobChangedAsync(dto, ct);
        return (true, $"Đã xác nhận xử lý lệnh in ({req.Resolution}).", dto);
    }

    public async Task<StatisticsSummaryDto> ComputeStatisticsAsync(
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        CancellationToken ct = default)
    {
        var end = toUtc ?? DateTimeOffset.UtcNow;
        var start = fromUtc ?? end.AddDays(-30);

        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var allJobs = await db.PrintJobs.AsNoTracking().ToListAsync(ct);
        var inWindow = allJobs.Where(j => j.CreatedAtUtc >= start && j.CreatedAtUtc <= end).ToList();

        var localToday = DateOnly.FromDateTime(DateTime.Now);
        var last7Days = new List<DailyActivityPointDto>();
        for (int offset = 6; offset >= 0; offset--)
        {
            var d = localToday.AddDays(-offset);
            var dayJobs = allJobs.Where(j => DateOnly.FromDateTime(j.CreatedAtUtc.ToLocalTime().DateTime) == d).ToList();
            last7Days.Add(new DailyActivityPointDto(
                d.ToString("dd/MM"),
                d,
                dayJobs.Count,
                dayJobs.Count(x => x.Status == PrintJobStatus.Completed),
                dayJobs.Count(x => x.Status == PrintJobStatus.Failed),
                dayJobs.Where(x => x.Status == PrintJobStatus.Completed).Sum(x => x.ExpectedRenderedPages)));
        }

        static List<BreakdownStatItemDto> BuildBreakdown(IEnumerable<PrintJobEntity> src, Func<PrintJobEntity, (string Key, string Name)> selector)
        {
            return src
                .GroupBy(selector)
                .Select(g => new BreakdownStatItemDto(
                    g.Key.Key,
                    g.Key.Name,
                    g.Count(),
                    g.Count(x => x.Status == PrintJobStatus.Completed),
                    g.Count(x => x.Status == PrintJobStatus.Failed),
                    g.Count(x => x.Status == PrintJobStatus.Cancelled),
                    g.Where(x => x.Status == PrintJobStatus.Completed).Sum(x => x.ExpectedRenderedPages),
                    g.Where(x => x.Status == PrintJobStatus.Completed).Sum(x => x.ActualPagesPrinted ?? 0),
                    g.Sum(x => x.Copies)))
                .OrderByDescending(x => x.ExpectedPages)
                .ThenByDescending(x => x.JobCount)
                .ToList();
        }

        return new StatisticsSummaryDto(
            start,
            end,
            inWindow.Count,
            inWindow.Count(x => x.Status == PrintJobStatus.Completed),
            inWindow.Count(x => x.Status == PrintJobStatus.Failed),
            inWindow.Count(x => x.Status == PrintJobStatus.Cancelled),
            inWindow.Where(x => x.Status == PrintJobStatus.Completed).Sum(x => x.ExpectedRenderedPages),
            inWindow.Where(x => x.Status == PrintJobStatus.Completed).Sum(x => x.ActualPagesPrinted ?? 0),
            inWindow.Sum(x => x.Copies),
            last7Days,
            BuildBreakdown(inWindow, j => (j.TargetPrinterId, j.TargetPrinterName)),
            BuildBreakdown(inWindow, j => (j.ClientId, j.MachineName)),
            BuildBreakdown(inWindow, j => (j.UserName, j.UserName)),
            BuildBreakdown(inWindow, j => (j.Department, j.Department)));
    }

    public async Task<DiagnosticReportDto> RunDiagnosticsAndAutoHealAsync(bool allowAutoHeal, CancellationToken ct = default)
    {
        var checks = new List<DiagnosticCheckItemDto>();
        await using var db = await _dbFactory.CreateDbContextAsync(ct);

        // 1. Windows Print Spooler Check
        bool spoolerOk = IsWindowsSpoolerRunning();
        if (!spoolerOk && allowAutoHeal)
        {
            var (restarted, msg) = await TrySafeRestartSpoolerAsync(db, "Tự động khôi phục khi phát hiện Spooler dừng", ct);
            spoolerOk = restarted;
        }

        checks.Add(spoolerOk
            ? new DiagnosticCheckItemDto(
                "SPOOLER", "Dịch vụ Windows Print Spooler", DiagnosticSeverity.Ok,
                "Dịch vụ Print Spooler đang hoạt động bình thường.",
                "", "Không cần thao tác.", false)
            : new DiagnosticCheckItemDto(
                "SPOOLER", "Dịch vụ Windows Print Spooler", DiagnosticSeverity.Critical,
                "Dịch vụ Windows Print Spooler đang bị dừng!",
                "Dịch vụ Spooler gặp lỗi hoặc bị tắt thủ công sau khi cập nhật Windows.",
                "Nhấn nút 'Khởi động lại Print Spooler' bằng quyền Quản trị viên (Administrator).", true));

        // 2. SQLite Database Integrity
        bool dbHealthy = true;
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT 1;", ct);
        }
        catch
        {
            dbHealthy = false;
        }
        checks.Add(new DiagnosticCheckItemDto(
            "SQLITE_DB", "Cơ sở dữ liệu hàng đợi SQLite (WAL)",
            dbHealthy ? DiagnosticSeverity.Ok : DiagnosticSeverity.Critical,
            dbHealthy ? "Cơ sở dữ liệu phản hồi nhanh và toàn vẹn." : "Lỗi truy xuất cơ sở dữ liệu SQLite.",
            dbHealthy ? "" : "Tệp server.db bị khóa hoặc ổ cứng lỗi.",
            dbHealthy ? "Không cần thao tác." : "Kiểm tra quyền ghi thư mục dữ liệu Server và dung lượng ổ đĩa.",
            false));

        // 3. Disk Free Space Check
        var driveRoot = Path.GetPathRoot(SpoolDirectory) ?? "C:\\";
        var drive = new DriveInfo(driveRoot);
        long freeMb = drive.AvailableFreeSpace / (1024 * 1024);
        var diskSev = freeMb < 300 ? DiagnosticSeverity.Critical : freeMb < 1500 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok;
        checks.Add(new DiagnosticCheckItemDto(
            "DISK_SPACE", $"Dung lượng trống ổ đĩa Spool ({driveRoot})",
            diskSev,
            $"Còn trống {freeMb:N0} MB trên ổ đĩa lưu hàng đợi.",
            diskSev == DiagnosticSeverity.Ok ? "" : "Ổ cứng chứa nhiều tệp rác hoặc dữ liệu lớn.",
            diskSev == DiagnosticSeverity.Ok ? "Đủ dung lượng vận hành an toàn." : "Giải phóng ít nhất 2 GB dung lượng ổ cứng để đảm bảo in tài liệu lớn.",
            false));

        // 4. Physical Printers Offline / Hardware Issues (only broadcast SignalR if state actually changed!)
        await RefreshPrintersAsync(ct, broadcastAlways: false);
        var sharedPrinters = await db.ManagedPrinters.AsNoTracking().Where(p => p.IsSharedToClients).ToListAsync(ct);
        var offlinePrinters = sharedPrinters.Where(p => p.LastHealthState is PrinterHealthState.Offline or PrinterHealthState.PaperOut or PrinterHealthState.PaperJam or PrinterHealthState.Error).ToList();

        if (sharedPrinters.Count == 0)
        {
            checks.Add(new DiagnosticCheckItemDto(
                "PRINTERS", "Máy in vật lý chia sẻ", DiagnosticSeverity.Warning,
                "Chưa có máy in vật lý nào được bật chia sẻ cho nhân viên.",
                "Máy in chưa cắm cáp USB, chưa cài driver hoặc đang tắt chia sẻ trong mục Quản lý máy in.",
                "Mở trang 'Máy in', cắm máy in USB và gạt bật chia sẻ máy in mong muốn.", false));
        }
        else if (offlinePrinters.Count > 0)
        {
            var names = string.Join(", ", offlinePrinters.Select(p => $"{p.FriendlyName} ({p.LastStatusTextVi})"));
            checks.Add(new DiagnosticCheckItemDto(
                "PRINTERS", "Trạng thái máy in vật lý", DiagnosticSeverity.Warning,
                $"Phát hiện {offlinePrinters.Count} máy in cần kiểm tra: {names}",
                "Cáp USB bị lỏng/rút ra, máy in tắt nguồn hoặc hết giấy.",
                "Kiểm tra nguồn điện, nạp giấy và cắm chặt cáp USB trực tiếp vào máy chủ.", false));
        }
        else
        {
            checks.Add(new DiagnosticCheckItemDto(
                "PRINTERS", "Trạng thái máy in vật lý", DiagnosticSeverity.Ok,
                $"Tất cả {sharedPrinters.Count} máy in chia sẻ đều đang sẵn sàng.", "", "Hoạt động tốt.", false));
        }

        // 5. Stuck Queue Check (> 10 minutes in SubmittedToSpooler / Printing)
        var stuckThreshold = DateTimeOffset.UtcNow.AddMinutes(-10);
        var stuckCount = await db.PrintJobs.CountAsync(
            j => (j.Status == PrintJobStatus.SubmittedToSpooler || j.Status == PrintJobStatus.Printing) && j.UpdatedAtUtc < stuckThreshold, ct);

        checks.Add(new DiagnosticCheckItemDto(
            "QUEUE_HEALTH", "Kiểm tra hàng đợi bị treo",
            stuckCount > 0 ? DiagnosticSeverity.Warning : DiagnosticSeverity.Ok,
            stuckCount > 0 ? $"Có {stuckCount} lệnh in đang dừng ở Spooler quá 10 phút." : "Không có lệnh in nào bị treo trong hàng đợi.",
            stuckCount > 0 ? "Máy in hết giấy hoặc kẹt giấy khiến Spooler chờ can thiệp." : "",
            stuckCount > 0 ? "Mở trang 'Hàng đợi in' để kiểm tra chi tiết, hủy hoặc chuyển sang máy in khác." : "Bình thường.",
            false));

        // 6. Network & HTTPS Endpoint Check
        var ips = string.Join(", ", NetworkAddressHelper.GetLocalIPv4Addresses());
        var settings = await db.ServerSettings.AsNoTracking().FirstAsync(ct);
        checks.Add(new DiagnosticCheckItemDto(
            "LAN_API", "Kết nối mạng LAN & Server HTTPS API", DiagnosticSeverity.Ok,
            $"Máy chủ đang lắng nghe HTTPS cổng {settings.HttpsPort} và UDP Discovery cổng {settings.DiscoveryPort} (IP: {ips}).",
            "", "Đảm bảo Windows Firewall cho phép kết nối nội bộ Private/Domain tới cổng này.", false));

        var recentHeals = (await db.AutoHealingLogs
                .AsNoTracking()
                .ToListAsync(ct))
            .OrderByDescending(h => h.TimestampUtc)
            .Take(25)
            .Select(h => new AutoHealingEventDto(h.Id, h.TimestampUtc, h.Component, h.IssueDetectedVi, h.ActionTakenVi, h.Succeeded, h.Details))
            .ToList();

        return new DiagnosticReportDto(
            DateTimeOffset.UtcNow,
            Environment.MachineName,
            Environment.OSVersion.VersionString,
            "Phước Hào Print Server",
            BrandConstants.CurrentVersion,
            checks,
            recentHeals);
    }

    public async Task<(bool Ok, string MessageVi)> TrySafeRestartSpoolerAsync(
        ServerDbContext? existingDb,
        string reasonVi,
        CancellationToken ct = default)
    {
        if ((DateTimeOffset.UtcNow - _lastSpoolerRestartUtc).TotalMinutes < 5)
        {
            return (false, "Đang trong thời gian chờ an toàn (Cooldown 5 phút) giữa hai lần khởi động lại Print Spooler để tránh lặp vô hạn.");
        }

        bool ownsDb = existingDb is null;
        var db = existingDb ?? await _dbFactory.CreateDbContextAsync(ct);
        try
        {
            bool hasActivePrinting = await db.PrintJobs.AnyAsync(
                j => j.Status == PrintJobStatus.Printing || j.Status == PrintJobStatus.SubmittedToSpooler, ct);

            if (hasActivePrinting)
            {
                return (false, "Từ chối khởi động lại Print Spooler vì đang có lệnh in đang chạy dở. Vui lòng chờ hoàn tất hoặc hủy lệnh trước.");
            }

            _lastSpoolerRestartUtc = DateTimeOffset.UtcNow;
            try
            {
                using var sc = new ServiceController("Spooler");
                if (sc.Status != ServiceControllerStatus.Stopped && sc.CanStop)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                }
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));

                await LogAutoHealAsync(db, "PrintSpooler", reasonVi, "Khởi động lại dịch vụ Windows Print Spooler an toàn", true, "Spooler đã chuyển sang trạng thái Running.", ct);
                return (true, "Đã khởi động lại dịch vụ Windows Print Spooler thành công.");
            }
            catch (Exception ex)
            {
                await LogAutoHealAsync(db, "PrintSpooler", reasonVi, "Thử khởi động lại Print Spooler", false, ex.Message, ct);
                return (false, $"Không đủ quyền Quản trị viên (Administrator) để khởi động lại Spooler: {ex.Message}");
            }
        }
        finally
        {
            if (ownsDb) await db.DisposeAsync();
        }
    }

    public async Task SetQueueAcceptingAsync(bool accepting, CancellationToken ct = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct);
        var s = await db.ServerSettings.FirstAsync(ct);
        s.IsAcceptingJobs = accepting;
        await db.SaveChangesAsync(ct);
        var info = await BuildServerInfoAsync(ct);
        await _hub.Clients.All.SendAsync("ServerHealthUpdated", info, ct);
    }

    private async Task LogAutoHealAsync(
        ServerDbContext db,
        string component,
        string issueVi,
        string actionVi,
        bool succeeded,
        string details,
        CancellationToken ct)
    {
        var entry = new AutoHealingLogEntity
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Component = component,
            IssueDetectedVi = issueVi,
            ActionTakenVi = actionVi,
            Succeeded = succeeded,
            Details = details
        };
        db.AutoHealingLogs.Add(entry);
        await db.SaveChangesAsync(ct);
        _logger.Information("[AUTO-HEAL] {Component}: {Issue} -> {Action} (Success={Succeeded})", component, issueVi, actionVi, succeeded);
    }

    private async Task NotifyJobChangedAsync(PrintJobDto dto, CancellationToken ct)
    {
        await _hub.Clients.Group("Admins").SendAsync("JobUpdated", dto, ct);
        if (!string.IsNullOrWhiteSpace(dto.DeviceId))
        {
            await _hub.Clients.All.SendAsync("JobUpdated", dto, ct);
        }
    }

    private async Task BroadcastClientsUpdatedAsync(CancellationToken ct)
    {
        var clients = await GetClientsAsync(ct);
        await _hub.Clients.Group("Admins").SendAsync("ClientsUpdated", clients, ct);
    }

    private static PrintJobDto MapJobDto(PrintJobEntity j)
    {
        var ticket = JsonSerializer.Deserialize<PrintTicketDto>(j.TicketJson)
                     ?? new PrintTicketDto(j.TargetPrinterId, j.TargetPrinterName);

        bool canCancel = j.Status is PrintJobStatus.Queued or PrintJobStatus.Paused or PrintJobStatus.SubmittedToSpooler or PrintJobStatus.Printing or PrintJobStatus.Unknown;
        bool canRetry = j.Status == PrintJobStatus.Failed;
        bool canPauseResume = j.Status is PrintJobStatus.Queued or PrintJobStatus.Paused;
        bool canRedirect = j.Status is PrintJobStatus.Queued or PrintJobStatus.Paused or PrintJobStatus.Failed;

        return new PrintJobDto(
            j.JobId,
            j.DeviceId,
            j.MachineName,
            j.UserName,
            j.Department,
            j.TargetPrinterId,
            j.TargetPrinterName,
            j.DocumentName,
            j.SourcePageCount,
            j.ExpectedRenderedPages,
            j.ActualPagesPrinted,
            j.Copies,
            j.PaperName,
            j.Orientation,
            j.Duplex,
            j.ColorMode,
            j.FileSizeBytes,
            j.Sha256Checksum,
            j.Priority,
            j.WindowsJobId,
            j.Status,
            j.Status.ToVi(),
            j.ErrorCode,
            j.ErrorMessageVi,
            j.RemediationHintVi,
            ticket,
            j.CreatedAtUtc,
            j.UpdatedAtUtc,
            j.CompletedAtUtc,
            canCancel,
            canRetry,
            canPauseResume,
            canRedirect);
    }

    private static void CleanupSpoolIfEligible(PrintJobEntity job, bool forceNow)
    {
        if (!forceNow || string.IsNullOrWhiteSpace(job.SpoolFilePath))
            return;

        TryDeleteFile(job.SpoolFilePath);
        job.SpoolFilePath = null;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static List<string> DeserializeStringList(string json)
    {
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>(); }
        catch { return new List<string>(); }
    }

    private static bool IsWindowsSpoolerRunning()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var sc = new ServiceController("Spooler");
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }
}
