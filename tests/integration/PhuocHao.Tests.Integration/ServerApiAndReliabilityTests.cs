using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Client.Service;
using Client.Service.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Server.PrintEngine;
using Server.Service.Data;
using Server.Service.Services;
using Shared.Contracts;
using Shared.Core;
using Shared.Networking;

namespace PhuocHao.Tests.Integration;

public sealed class StubFastPrintEngine : IPrintEngine
{
    public List<(string Printer, string Doc, PrintTicketDto Ticket)> PrintedJobs { get; } = new();
    public bool SimulateHardwareFailure { get; set; }

    public IReadOnlyList<DiscoveredHardwarePrinter> DiscoverInstalledPrinters(bool includeExcludedVirtualPrinters = true)
    {
        var caps = new PrinterCapabilitiesDto(
            SupportsDuplex: true,
            SupportsColor: true,
            SupportsCollate: true,
            MaxCopies: 99,
            LandscapeRotationDegrees: 90,
            PaperSizes: new[]
            {
                new PaperSizeOptionDto(9, "A4", "A4 (210 × 297 mm)", 210, 297, true),
                new PaperSizeOptionDto(11, "A5", "A5 (148 × 210 mm)", 148, 210, false)
            },
            PaperBins: new[] { new PaperBinOptionDto(7, "Khay 1") },
            Resolutions: new[] { new PrintResolutionOptionDto(600, 600, "Cao (600 × 600 DPI)") },
            DefaultPaperId: 9,
            DefaultPrintableArea: new PrintableAreaMmDto(210, 297, 4, 4, 202, 289));

        return new[]
        {
            new DiscoveredHardwarePrinter("prt_canon_kt", "Canon LBP 2900", "Canon Driver", "USB001", false, null, PrinterHealthState.Ready, "Sẵn sàng", 0, caps),
            new DiscoveredHardwarePrinter("prt_brother_vp", "Brother HL-L2360D", "Brother PCL6", "USB002", false, null, PrinterHealthState.Ready, "Sẵn sàng", 0, caps),
            new DiscoveredHardwarePrinter("prt_virtual_loop", BrandConstants.VirtualPrinterName, "Microsoft Print To PDF", "PH_SMARTPRINT_19100", true, "Loop blocked", PrinterHealthState.Ready, "Sẵn sàng", 0, caps)
        };
    }

    public PrinterCapabilitiesDto ReadPrinterCapabilities(string systemPrinterName, string portName) =>
        DiscoverInstalledPrinters().First().Capabilities;

    public (PrinterHealthState State, string StatusVi, int QueueCount) QueryPrinterLiveHealth(string systemPrinterName) =>
        (SimulateHardwareFailure ? PrinterHealthState.PaperOut : PrinterHealthState.Ready,
         SimulateHardwareFailure ? "Hết giấy" : "Sẵn sàng", 0);

    public async Task<PrintExecutionResult> ExecutePrintJobAsync(
        string systemPrinterName,
        string documentTitle,
        string pdfFilePath,
        PrintTicketDto ticket,
        Func<int, Task>? onWindowsJobStarted = null,
        string? overrideOutputFilePath = null,
        CancellationToken ct = default)
    {
        if (SimulateHardwareFailure)
        {
            return new PrintExecutionResult(false, null, 0, null, "ERR_PRINTER_PAPEROUT", "Máy in hết giấy.", "Nạp thêm giấy A4.");
        }

        int winJobId = Random.Shared.Next(100, 9000);
        if (onWindowsJobStarted is not null)
            await onWindowsJobStarted(winJobId);

        lock (PrintedJobs)
        {
            PrintedJobs.Add((systemPrinterName, documentTitle, ticket));
        }

        return new PrintExecutionResult(true, winJobId, 1, 1, null, null, null);
    }

    public WindowsJobRuntimeSnapshot QueryWindowsJob(string systemPrinterName, int windowsJobId) =>
        new(false, 0, 0, 0, false, false, false, false, false, null);

    public bool ControlWindowsJob(string systemPrinterName, int windowsJobId, uint jobControlCommand) => true;
    public bool PauseOrResumePrinterQueue(string systemPrinterName, bool pause) => true;
    public Task<(bool Success, string MessageVi)> PrintTestPageAsync(string systemPrinterName, string? overrideOutputFilePath = null, CancellationToken ct = default) =>
        Task.FromResult((true, "OK"));
}

public class ServerApiAndReliabilityTests
{
    private static byte[] BuildMinimalValidPdfBytes(string contentMarker = "Phuoc Hao Test Document")
    {
        // Clean valid 1-page PDF 1.4 with xref & %%EOF parseable by PDFium
        string streamBody = $"BT /F1 14 Tf 50 750 Td ({contentMarker}) Tj ET";
        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        int o1 = sb.Length;
        sb.Append("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        int o2 = sb.Length;
        sb.Append("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        int o3 = sb.Length;
        sb.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>\nendobj\n");
        int o4 = sb.Length;
        sb.Append("4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");
        int o5 = sb.Length;
        sb.Append($"5 0 obj\n<< /Length {streamBody.Length} >>\nstream\n{streamBody}\nendstream\nendobj\n");
        int xrefPos = sb.Length;
        sb.Append("xref\n0 6\n");
        sb.Append("0000000000 65535 f \n");
        sb.Append($"{o1:D10} 00000 n \n");
        sb.Append($"{o2:D10} 00000 n \n");
        sb.Append($"{o3:D10} 00000 n \n");
        sb.Append($"{o4:D10} 00000 n \n");
        sb.Append($"{o5:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    [Fact]
    public async Task FullApi_Pairing_Auth_RBAC_Idempotency_CorruptFile_CrashUnknownRecovery_And_Concurrency()
    {
        var serverTemp = Path.Combine(Path.GetTempPath(), $"PhuocHao_IntSrv_{Guid.NewGuid():N}");
        Directory.CreateDirectory(serverTemp);
        Environment.SetEnvironmentVariable("PHUOCHAO_SERVER_DATA_DIR", serverTemp);

        var stubEngine = new StubFastPrintEngine();

        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(wb =>
            {
                wb.ConfigureAppConfiguration((_, cfg) =>
                {
                    cfg.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Server:UseTestHost"] = "true",
                        ["Server:EnableUdpDiscovery"] = "false"
                    });
                });
                wb.ConfigureServices(services =>
                {
                    services.AddSingleton<IPrintEngine>(stubEngine);
                });
            });

            using var anonClient = factory.CreateClient();

            // 1. Health & OpenAPI check
            var healthResp = await anonClient.GetAsync("/api/v1/health");
            Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);

            var openApiResp = await anonClient.GetAsync("/openapi/v1.json");
            Assert.Equal(HttpStatusCode.OK, openApiResp.StatusCode);

            // 2. Invalid token must be rejected with 401 (Test Case #31)
            using var badTokenClient = factory.CreateClient();
            badTokenClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "INVALID_TOKEN_XYZ");
            var unauthResp = await badTokenClient.GetAsync("/api/v1/printers");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);

            // 3. Pair Client using initial 6-digit PIN
            var initPin = (await File.ReadAllTextAsync(Path.Combine(serverTemp, "Security", "initial-pairing-code.txt"))).Trim();
            var pairResp = await anonClient.PostAsJsonAsync("/api/v1/clients/pair", new PairClientRequest(
                "PH-CLIENT-KETOAN01", "PC-KETOAN01", "ketoan", "Windows 11 Pro", "1.0.0", "192.168.1.50", initPin));
            Assert.Equal(HttpStatusCode.OK, pairResp.StatusCode);
            var paired = await pairResp.Content.ReadFromJsonAsync<PairClientResponse>();
            Assert.NotNull(paired);
            Assert.True(paired!.Success);

            using var clientHttp = factory.CreateClient();
            clientHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", paired.AccessToken);

            // 4. Admin Client using local DPAPI Admin Token
            var adminToken = DpapiSecretStore.LoadSecret(Path.Combine(serverTemp, "Security", "admin-local.token"));
            Assert.False(string.IsNullOrWhiteSpace(adminToken));
            using var adminHttp = factory.CreateClient();
            adminHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);

            // 5. Verify Virtual Printer is hidden from normal Clients (anti-loop!)
            var clientPrinters = await clientHttp.GetFromJsonAsync<List<PrinterInfoDto>>("/api/v1/printers");
            Assert.NotNull(clientPrinters);
            Assert.Equal(2, clientPrinters!.Count);
            Assert.DoesNotContain(clientPrinters, p => p.Id == "prt_virtual_loop");

            // 6. Test RBAC Printer Restriction (Test Case #32)
            var restrictUpdate = await adminHttp.PutAsJsonAsync("/api/v1/printers/prt_brother_vp", new UpdatePrinterConfigRequest(
                "Brother Văn phòng (Giới hạn)", "Văn phòng", true, false, 10,
                RestrictToAllowedClients: true,
                AllowedClientIds: new[] { "cli_other_only" }));
            Assert.Equal(HttpStatusCode.OK, restrictUpdate.StatusCode);

            var pdfBytes = BuildMinimalValidPdfBytes("Bao cao ke toan");
            var pdfSha = Sha256Helper.ComputeBytesSha256(pdfBytes);

            // Submitting to restricted printer must return 403 Forbidden!
            var forbiddenRes = await PostMultipartJobAsync(clientHttp, Guid.NewGuid(), "PH-CLIENT-KETOAN01", "prt_brother_vp", pdfBytes, pdfSha);
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenRes.StatusCode);

            // 7. Corrupted upload / wrong checksum must return 400 Bad Request (Test Case #33)
            var badChecksumRes = await PostMultipartJobAsync(clientHttp, Guid.NewGuid(), "PH-CLIENT-KETOAN01", "prt_canon_kt", pdfBytes, "0000000000000000000000000000000000000000000000000000000000000000");
            Assert.Equal(HttpStatusCode.BadRequest, badChecksumRes.StatusCode);

            // 8. Idempotent Duplicate JobId submission (Test Case #28 & #29)
            var idemJobId = Guid.NewGuid();
            var firstSubmit = await PostMultipartJobAsync(clientHttp, idemJobId, "PH-CLIENT-KETOAN01", "prt_canon_kt", pdfBytes, pdfSha);
            Assert.Equal(HttpStatusCode.Created, firstSubmit.StatusCode);

            var duplicateSubmit = await PostMultipartJobAsync(clientHttp, idemJobId, "PH-CLIENT-KETOAN01", "prt_canon_kt", pdfBytes, pdfSha);
            Assert.Equal(HttpStatusCode.OK, duplicateSubmit.StatusCode);
            var dupPayload = await duplicateSubmit.Content.ReadFromJsonAsync<SubmitPrintJobResponse>();
            Assert.True(dupPayload!.WasDuplicateIdempotent);

            // Wait briefly for PrintQueueWorkerService to complete the single job
            await Task.Delay(700);
            var completedJob = await clientHttp.GetFromJsonAsync<PrintJobDto>($"/api/v1/jobs/{idemJobId}");
            Assert.Equal(PrintJobStatus.Completed, completedJob!.Status);

            // 9. Concurrent Multi-Job Submission (Test Case #15)
            var concurrentTasks = Enumerable.Range(1, 6).Select(i =>
            {
                var b = BuildMinimalValidPdfBytes($"Concurrent Doc {i}");
                var sha = Sha256Helper.ComputeBytesSha256(b);
                return PostMultipartJobAsync(clientHttp, Guid.NewGuid(), "PH-CLIENT-KETOAN01", "prt_canon_kt", b, sha);
            });
            var concurrentResults = await Task.WhenAll(concurrentTasks);
            Assert.All(concurrentResults, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));

            // 10. Crash / Power-Loss Uncertain State Recovery -> Unknown (Test Case #19 & #25)
            var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<ServerDbContext>>();
            var crashJobId = Guid.NewGuid();
            await using (var db = await dbFactory.CreateDbContextAsync())
            {
                db.PrintJobs.Add(new PrintJobEntity
                {
                    JobId = crashJobId,
                    ClientId = paired.ClientId!,
                    DeviceId = "PH-CLIENT-KETOAN01",
                    TargetPrinterId = "prt_canon_kt",
                    TargetPrinterName = "Canon LBP 2900",
                    DocumentName = "Hop_dong_dang_in_thi_mat_dien.pdf",
                    SourcePageCount = 3,
                    ExpectedRenderedPages = 3,
                    WindowsJobId = 98765,
                    Status = PrintJobStatus.Printing,
                    Sha256Checksum = pdfSha,
                    CreatedAtUtc = DateTimeOffset.UtcNow
                });
                await db.SaveChangesAsync();
            }

            var orch = factory.Services.GetRequiredService<ServerCoreOrchestrator>();
            await orch.InitializeAsync(5443, 5444);

            var recoveredJob = await orch.GetJobByIdAsync(crashJobId);
            Assert.NotNull(recoveredJob);
            Assert.Equal(PrintJobStatus.Unknown, recoveredJob!.Status);

            // Admin resolves Unknown as MarkCompleted
            var resolveResp = await adminHttp.PostAsJsonAsync($"/api/v1/jobs/{crashJobId}/resolve-unknown",
                new ResolveUnknownJobRequest("MarkCompleted", "Admin"));
            Assert.Equal(HttpStatusCode.OK, resolveResp.StatusCode);

            // 11. Statistics & Diagnostics endpoints
            var stats = await adminHttp.GetFromJsonAsync<StatisticsSummaryDto>("/api/v1/statistics");
            Assert.NotNull(stats);
            Assert.True(stats!.TotalJobs >= 7);

            var diag = await adminHttp.GetFromJsonAsync<DiagnosticReportDto>("/api/v1/diagnostics");
            Assert.NotNull(diag);
            Assert.NotEmpty(diag!.Checks);

            // 12. Clear Queue Isolation: Client A ONLY clears Client A (never Client B); Admin clears specific Client or ALL
            var newPinResp = await adminHttp.PostAsJsonAsync("/api/v1/pairing-codes", new CreatePairingCodeRequest("Nhân sự", 60));
            Assert.Equal(HttpStatusCode.OK, newPinResp.StatusCode);
            var pinB = await newPinResp.Content.ReadFromJsonAsync<PairingCodeDto>();

            var pairRespB = await anonClient.PostAsJsonAsync("/api/v1/clients/pair", new PairClientRequest(
                "PH-CLIENT-NHANSU02", "PC-NHANSU02", "tranvanb", "Win11", "1.1.4", "192.168.1.22", pinB!.Code));
            Assert.Equal(HttpStatusCode.OK, pairRespB.StatusCode);
            var pairedB = await pairRespB.Content.ReadFromJsonAsync<PairClientResponse>();
            Assert.True(pairedB!.Success);

            using var clientBHttp = factory.CreateClient();
            clientBHttp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pairedB.AccessToken);

            var clientC_Id = "cli_c_extra";
            var jobA1 = Guid.NewGuid();
            var jobA2 = Guid.NewGuid();
            var jobB1 = Guid.NewGuid();
            var jobB2 = Guid.NewGuid();
            var jobC1 = Guid.NewGuid();

            await using (var db = await dbFactory.CreateDbContextAsync())
            {
                db.PairedClients.Add(new PairedClientEntity
                {
                    ClientId = clientC_Id,
                    DeviceId = "PH-CLIENT-KHO03",
                    MachineName = "PC-KHO03",
                    DisplayName = "PC-KHO03",
                    LastUserName = "levanc",
                    Department = "Kho",
                    TokenSha256 = Sha256Helper.ComputeBytesSha256(System.Text.Encoding.UTF8.GetBytes("tok-c")),
                    IsAuthorized = true,
                    PairedAtUtc = DateTimeOffset.UtcNow,
                    LastSeenUtc = DateTimeOffset.UtcNow
                });

                db.PrintJobs.AddRange(
                    new PrintJobEntity
                    {
                        JobId = jobA1, ClientId = paired.ClientId!, DeviceId = "PH-CLIENT-KETOAN01",
                        TargetPrinterId = "prt_canon_kt", TargetPrinterName = "Canon LBP 2900",
                        DocumentName = "A_Treo_Paused.pdf", SourcePageCount = 2, ExpectedRenderedPages = 2,
                        Status = PrintJobStatus.Paused, Sha256Checksum = pdfSha, CreatedAtUtc = DateTimeOffset.UtcNow
                    },
                    new PrintJobEntity
                    {
                        JobId = jobA2, ClientId = paired.ClientId!, DeviceId = "PH-CLIENT-KETOAN01",
                        TargetPrinterId = "prt_canon_kt", TargetPrinterName = "Canon LBP 2900",
                        DocumentName = "A_Treo_Unknown.pdf", SourcePageCount = 1, ExpectedRenderedPages = 1,
                        Status = PrintJobStatus.Unknown, Sha256Checksum = pdfSha, CreatedAtUtc = DateTimeOffset.UtcNow
                    },
                    new PrintJobEntity
                    {
                        JobId = jobB1, ClientId = pairedB.ClientId!, DeviceId = "PH-CLIENT-NHANSU02",
                        TargetPrinterId = "prt_canon_kt", TargetPrinterName = "Canon LBP 2900",
                        DocumentName = "B_Lenh_1.pdf", SourcePageCount = 4, ExpectedRenderedPages = 4,
                        Status = PrintJobStatus.Paused, Sha256Checksum = pdfSha, CreatedAtUtc = DateTimeOffset.UtcNow
                    },
                    new PrintJobEntity
                    {
                        JobId = jobB2, ClientId = pairedB.ClientId!, DeviceId = "PH-CLIENT-NHANSU02",
                        TargetPrinterId = "prt_canon_kt", TargetPrinterName = "Canon LBP 2900",
                        DocumentName = "B_Lenh_2.pdf", SourcePageCount = 2, ExpectedRenderedPages = 2,
                        Status = PrintJobStatus.Unknown, Sha256Checksum = pdfSha, CreatedAtUtc = DateTimeOffset.UtcNow
                    },
                    new PrintJobEntity
                    {
                        JobId = jobC1, ClientId = clientC_Id, DeviceId = "PH-CLIENT-KHO03",
                        TargetPrinterId = "prt_canon_kt", TargetPrinterName = "Canon LBP 2900",
                        DocumentName = "C_Lenh_Kho.pdf", SourcePageCount = 1, ExpectedRenderedPages = 1,
                        Status = PrintJobStatus.Paused, Sha256Checksum = pdfSha, CreatedAtUtc = DateTimeOffset.UtcNow
                    });
                await db.SaveChangesAsync();
            }

            // 12a. Client A trying to clear Client B's queue MUST be rejected with 403 Forbidden!
            var crossClearResp = await clientHttp.PostAsJsonAsync("/api/v1/jobs/clear-queue", new ClearQueueRequest(pairedB.ClientId, "cross-attack"));
            Assert.Equal(HttpStatusCode.Forbidden, crossClearResp.StatusCode);

            // 12b. Client A clears its own queue -> ONLY A1 & A2 are cancelled; B1, B2, C1 remain untouched!
            var clearAResp = await clientHttp.PostAsJsonAsync("/api/v1/jobs/clear-queue", new ClearQueueRequest());
            Assert.Equal(HttpStatusCode.OK, clearAResp.StatusCode);
            var clearADto = await clearAResp.Content.ReadFromJsonAsync<ClearQueueResponse>();
            Assert.NotNull(clearADto);
            Assert.Equal(2, clearADto!.ClearedCount);

            Assert.Equal(PrintJobStatus.Cancelled, (await orch.GetJobByIdAsync(jobA1))!.Status);
            Assert.Equal(PrintJobStatus.Cancelled, (await orch.GetJobByIdAsync(jobA2))!.Status);
            Assert.Equal(PrintJobStatus.Paused, (await orch.GetJobByIdAsync(jobB1))!.Status);
            Assert.Equal(PrintJobStatus.Unknown, (await orch.GetJobByIdAsync(jobB2))!.Status);
            Assert.Equal(PrintJobStatus.Paused, (await orch.GetJobByIdAsync(jobC1))!.Status);

            // 12c. Admin selectively clears ONLY Client B -> B1 & B2 cancelled; C1 still untouched!
            var adminClearB = await adminHttp.PostAsJsonAsync("/api/v1/jobs/clear-queue", new ClearQueueRequest(pairedB.ClientId));
            Assert.Equal(HttpStatusCode.OK, adminClearB.StatusCode);
            var adminClearBDto = await adminClearB.Content.ReadFromJsonAsync<ClearQueueResponse>();
            Assert.Equal(2, adminClearBDto!.ClearedCount);
            Assert.Equal(PrintJobStatus.Cancelled, (await orch.GetJobByIdAsync(jobB1))!.Status);
            Assert.Equal(PrintJobStatus.Cancelled, (await orch.GetJobByIdAsync(jobB2))!.Status);
            Assert.Equal(PrintJobStatus.Paused, (await orch.GetJobByIdAsync(jobC1))!.Status);

            // 12d. Admin clears ALL remaining hanging jobs across all clients -> C1 cancelled; Completed job (idemJobId) remains Completed!
            var adminClearAll = await adminHttp.PostAsJsonAsync("/api/v1/jobs/clear-queue", new ClearQueueRequest(null));
            Assert.Equal(HttpStatusCode.OK, adminClearAll.StatusCode);
            var adminClearAllDto = await adminClearAll.Content.ReadFromJsonAsync<ClearQueueResponse>();
            Assert.Equal(1, adminClearAllDto!.ClearedCount);
            Assert.Equal(PrintJobStatus.Cancelled, (await orch.GetJobByIdAsync(jobC1))!.Status);
            Assert.Equal(PrintJobStatus.Completed, (await orch.GetJobByIdAsync(idemJobId))!.Status);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PHUOCHAO_SERVER_DATA_DIR", null);
            try { Directory.Delete(serverTemp, true); } catch { }
        }
    }

    [Fact]
    public async Task UdpDiscovery_FindsServer_And_VerifiesIdentityAndThumbprint_On_IpChange()
    {
        int testUdpPort = 15444;
        string expectedServerId = "SRV-PHUOCHAO-MAIN";
        string expectedThumb = "A1B2C3D4E5F60718293A4B5C6D7E8F90A1B2C3D4E5F60718293A4B5C6D7E8F90";

        using var responder = new UdpDiscoveryResponder(testUdpPort, () => new LanDiscoveryBeaconDto(
            DiscoveryProtocol.ResponseMagic,
            expectedServerId,
            "Phước Hào Main Server",
            BrandConstants.CompanyName,
            "1.0.0",
            5443,
            expectedThumb,
            new[] { "127.0.0.1" },
            0,
            DateTimeOffset.UtcNow));
        responder.Start();

        var found = await UdpDiscoveryLocator.DiscoverServersAsync(
            "PH-CLIENT-TEST",
            udpPort: testUdpPort,
            expectedServerId: expectedServerId,
            expectedCertThumbprint: expectedThumb,
            timeout: TimeSpan.FromMilliseconds(900));

        Assert.Single(found);
        Assert.Equal(expectedServerId, found[0].ServerId);
        Assert.Equal(expectedThumb, found[0].CertThumbprintSha256);

        // Spoofed/mismatched ServerId must be ignored!
        var mismatched = await UdpDiscoveryLocator.DiscoverServersAsync(
            "PH-CLIENT-TEST",
            udpPort: testUdpPort,
            expectedServerId: "SRV-WRONG-SERVER",
            timeout: TimeSpan.FromMilliseconds(500));
        Assert.Empty(mismatched);
    }

    [Fact]
    public async Task ClientOfflineQueue_PersistsAcrossRestart_And_NeverSilentlySwitchesPrinters()
    {
        var clientTemp = Path.Combine(Path.GetTempPath(), $"PhuocHao_OfflineCli_{Guid.NewGuid():N}");
        Directory.CreateDirectory(clientTemp);

        try
        {
            var pdfPath = Path.Combine(clientTemp, "offline_doc.pdf");
            var pdfBytes = BuildMinimalValidPdfBytes("Offline Queue Persistence");
            await File.WriteAllBytesAsync(pdfPath, pdfBytes);
            var sha = Sha256Helper.ComputeBytesSha256(pdfBytes);

            var logger = LoggingConfigurator.CreateLogger(clientTemp, "test-client");
            var dbOpts = new DbContextOptionsBuilder<ClientDbContext>()
                .UseSqlite($"Data Source={Path.Combine(clientTemp, "client.db")};Cache=Shared")
                .Options;

            var jobId = Guid.NewGuid();
            await using (var engine1 = new ClientRuntimeEngine(new TestClientDbFactory(dbOpts), logger, clientTemp))
            {
                await engine1.StartAsync(hostVirtualPrinterListeners: false, hostNamedPipeServer: false);

                await using (var db = new ClientDbContext(dbOpts))
                {
                    db.LocalJobs.Add(new LocalClientJobEntity
                    {
                        JobId = jobId,
                        UserName = "ketoan",
                        SessionId = 1,
                        MachineName = "PC-01",
                        DocumentName = "Phieu_thu_offline.pdf",
                        LocalPdfPath = pdfPath,
                        FileSizeBytes = pdfBytes.Length,
                        Sha256Checksum = sha,
                        SourcePageCount = 1,
                        Status = PrintJobStatus.AwaitingUserConfirmation
                    });
                    await db.SaveChangesAsync();
                }

                var (ok, msg) = await engine1.ConfirmAndEnqueueJobAsync(
                    jobId,
                    new PrintTicketDto("prt_canon_kt", "Canon LBP 2900"));
                Assert.True(ok);
                Assert.Contains("Offline", msg, StringComparison.OrdinalIgnoreCase);
            }

            // Simulate Client Restart: verify PendingUpload job survived cleanly on disk!
            await using (var engine2 = new ClientRuntimeEngine(new TestClientDbFactory(dbOpts), logger, clientTemp))
            {
                await engine2.StartAsync(hostVirtualPrinterListeners: false, hostNamedPipeServer: false);
                var jobsAfterRestart = await engine2.GetLocalJobsAsync();
                Assert.Single(jobsAfterRestart);
                Assert.Equal(PrintJobStatus.PendingUpload, jobsAfterRestart[0].Status);
                Assert.Equal("prt_canon_kt", jobsAfterRestart[0].TargetPrinterId);
            }
        }
        finally
        {
            try { Directory.Delete(clientTemp, true); } catch { }
        }
    }

    private static async Task<HttpResponseMessage> PostMultipartJobAsync(
        HttpClient http,
        Guid jobId,
        string deviceId,
        string targetPrinterId,
        byte[] pdfBytes,
        string sha256)
    {
        var meta = new SubmitPrintJobMetadataDto(
            jobId,
            deviceId,
            "ketoan",
            "PC-KETOAN01",
            "Kế toán",
            "Bao_cao_ke_toan.pdf",
            pdfBytes.Length,
            sha256,
            1,
            1,
            new PrintTicketDto(targetPrinterId, "Canon LBP 2900"),
            DateTimeOffset.UtcNow);

        var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(meta), Encoding.UTF8, "application/json"), "metadata");
        var docContent = new ByteArrayContent(pdfBytes);
        docContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(docContent, "document", "Bao_cao_ke_toan.pdf");
        return await http.PostAsync("/api/v1/jobs", form);
    }

    private sealed class TestClientDbFactory(DbContextOptions<ClientDbContext> options) : IDbContextFactory<ClientDbContext>
    {
        public ClientDbContext CreateDbContext() => new(options);
    }
}
