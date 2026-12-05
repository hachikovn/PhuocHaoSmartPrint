using System.Diagnostics;
using Client.VirtualPrinter;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Server.PrintEngine;
using Shared.Contracts;
using Shared.Core;

namespace PhuocHao.Tests.E2E;

public class Phase1PoCTests
{
    [Fact]
    public async Task EndToEnd_VirtualPrinterCapture_Preview_And_Win32ServerPrintEngine_WorksWithPaperOptions()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"PhuocHao_Phase1PoC_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var logger = new LoggerConfiguration().WriteTo.Console().CreateLogger();

        try
        {
            // 1. Ensure real Windows Virtual Printer "Phước Hào Smart Print" is registered
            var (regOk, regMsg) = await VirtualPrinterRegistrationManager.EnsureRegisteredAsync();
            Assert.True(regOk, regMsg);

            // 2. Start real TcpPdfVirtualPrinterProvider (IPrintCaptureProvider)
            var tcsCaptured = new TaskCompletionSource<CapturedJobMetadataDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            var tcsUiActivated = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);

            int testCapturePort = BrandConstants.VirtualPrinterTcpPort;
            bool liveServiceHoldingPort = false;
            try
            {
                using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, testCapturePort);
                probe.Start();
                probe.Stop();
            }
            catch (System.Net.Sockets.SocketException)
            {
                liveServiceHoldingPort = true;
                testCapturePort = 29199;
            }

            await using var provider = new TcpPdfVirtualPrinterProvider(
                Path.Combine(tempRoot, "ClientSpool"),
                "PH-TEST-CLIENT-01",
                logger,
                testCapturePort);

            provider.JobCaptured += captured =>
            {
                tcsCaptured.TrySetResult(captured);
                // Simulate automatic Client UI activation hook upon capture
                tcsUiActivated.TrySetResult(captured.JobId);
                return Task.CompletedTask;
            };

            await provider.StartAsync();

            if (!liveServiceHoldingPort)
            {
                // 3. Trigger real external Windows print job into "Phước Hào Smart Print"
                var inputTxt = Path.Combine(tempRoot, "Kiem_thu_Tieng_Viet_Phase1.txt");
                await File.WriteAllTextAsync(inputTxt, """
                    CÔNG TY TNHH SX-TM PHƯỚC HÀO
                    KIỂM CHỨNG LUỒNG IN THỰC TẾ END-TO-END (PHASE 1)
                    ================================================
                    - Tiếng Việt có dấu: Cộng hòa Xã hội Chủ nghĩa Việt Nam
                    - Máy in ảo: Phước Hào Smart Print
                    - Không sử dụng SMB/RPC Windows Printer Sharing
                    """);

                var psi = new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-Command");
                psi.ArgumentList.Add($"Get-Content -Encoding UTF8 '{inputTxt}' | Out-Printer -Name '{BrandConstants.VirtualPrinterName}'");

                using var extProc = Process.Start(psi)!;
                await extProc.WaitForExitAsync();
                Assert.Equal(0, extProc.ExitCode);
            }
            else
            {
                // Live PhuocHaoPrintClientSvc already holds port 19100 -> stream real 3-page GDI PDF directly into dedicated test port
                var tempPdf = Path.Combine(tempRoot, "LiveFallbackSample.pdf");
                CreateRealThreePageVietnameseGdiPdf(tempPdf);
                var samplePdf = await File.ReadAllBytesAsync(tempPdf);
                using var tcp = new System.Net.Sockets.TcpClient();
                await tcp.ConnectAsync(System.Net.IPAddress.Loopback, testCapturePort);
                await tcp.GetStream().WriteAsync(samplePdf);
                tcp.Close();
            }

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var capturedJob = await tcsCaptured.Task.WaitAsync(timeoutCts.Token);
            var activatedJobId = await tcsUiActivated.Task.WaitAsync(timeoutCts.Token);

            Assert.Equal(capturedJob.JobId, activatedJobId);
            Assert.True(File.Exists(capturedJob.LocalPdfPath));
            Assert.True(capturedJob.FileSizeBytes > 1000);
            Assert.True(capturedJob.SourcePageCount >= 1);

            // 4. Verify PDFium real preview rendering works cleanly
            var previewBmp = PdfDocumentService.RenderPageBgra(capturedJob.LocalPdfPath, 0, 800, 1131, forPrinting: false);
            Assert.Equal(800, previewBmp.WidthPx);
            Assert.Equal(1131, previewBmp.HeightPx);
            Assert.True(previewBmp.BgraPixels.Length == 800 * 1131 * 4);

            // 5. Discover printers via Win32GdiPrintEngine and verify anti-loop protection
            var engine = new Win32GdiPrintEngine(logger);
            var printers = engine.DiscoverInstalledPrinters(includeExcludedVirtualPrinters: true);
            Assert.NotEmpty(printers);

            var ourVirtual = printers.FirstOrDefault(p => p.SystemName.Equals(BrandConstants.VirtualPrinterName, StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(ourVirtual);
            Assert.True(ourVirtual!.IsVirtualOrExcluded);

            // Verify explicit loop block if someone tries to print into "Phước Hào Smart Print"
            var loopAttempt = await engine.ExecutePrintJobAsync(
                BrandConstants.VirtualPrinterName,
                "Loop Test",
                capturedJob.LocalPdfPath,
                new PrintTicketDto("loop", BrandConstants.VirtualPrinterName));
            Assert.False(loopAttempt.Succeeded);
            Assert.Equal("ERR_LOOP_BLOCKED", loopAttempt.ErrorCode);

            // 6. Execute Server Print Engine through real Windows Spooler GDI pipeline ("Microsoft Print to PDF" target with lpszOutput)
            //    testing BOTH A4 Portrait AND A5 Landscape!
            var outA4Portrait = Path.Combine(tempRoot, "server_out_A4_Portrait.pdf");
            int? winJobIdA4 = null;
            var resA4 = await engine.ExecutePrintJobAsync(
                "Microsoft Print to PDF",
                "Phước Hào E2E A4 Portrait",
                capturedJob.LocalPdfPath,
                new PrintTicketDto(
                    "prt_pdf",
                    "Microsoft Print to PDF",
                    PaperId: 9, // DMPAPER_A4
                    PaperName: "A4",
                    OutputWidthMm: 210,
                    OutputHeightMm: 297,
                    Orientation: PageOrientationMode.Portrait,
                    Copies: 1,
                    FitMode: PageFitMode.FitToPrintableArea),
                onWindowsJobStarted: jid => { winJobIdA4 = jid; return Task.CompletedTask; },
                overrideOutputFilePath: outA4Portrait);

            Assert.True(resA4.Succeeded, resA4.ErrorMessageVi);
            Assert.NotNull(winJobIdA4);
            Assert.True(winJobIdA4 > 0);
            Assert.True(File.Exists(outA4Portrait));

            var a4Inspect = PdfDocumentService.InspectPdf(outA4Portrait);
            Assert.Equal(PageOrientationMode.Portrait, a4Inspect.SourceOrientation);
            Assert.InRange(a4Inspect.FirstPageWidthMm, 205, 215);
            Assert.InRange(a4Inspect.FirstPageHeightMm, 292, 302);

            // Test A5 Landscape (PaperId = 11 -> 210 x 148 mm)
            var outA5Landscape = Path.Combine(tempRoot, "server_out_A5_Landscape.pdf");
            var resA5 = await engine.ExecutePrintJobAsync(
                "Microsoft Print to PDF",
                "Phước Hào E2E A5 Landscape",
                capturedJob.LocalPdfPath,
                new PrintTicketDto(
                    "prt_pdf",
                    "Microsoft Print to PDF",
                    PaperId: 11, // DMPAPER_A5
                    PaperName: "A5",
                    OutputWidthMm: 148,
                    OutputHeightMm: 210,
                    Orientation: PageOrientationMode.Landscape,
                    Copies: 1,
                    FitMode: PageFitMode.FitToPrintableArea),
                overrideOutputFilePath: outA5Landscape);

            Assert.True(resA5.Succeeded, resA5.ErrorMessageVi);
            Assert.True(File.Exists(outA5Landscape));

            var a5Inspect = PdfDocumentService.InspectPdf(outA5Landscape);
            Assert.Equal(PageOrientationMode.Landscape, a5Inspect.SourceOrientation);
            Assert.InRange(a5Inspect.FirstPageWidthMm, 205, 215);
            Assert.InRange(a5Inspect.FirstPageHeightMm, 144, 153);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task FullStack_LiveKestrelHttps_TlsPinning_MultiPageVietnameseTable_PageRange_And_Copies_Succeeds()
    {
        var rootTemp = Path.Combine(Path.GetTempPath(), $"PhuocHao_FullStackE2E_{Guid.NewGuid():N}");
        var srvData = Path.Combine(rootTemp, "ServerData");
        var cliData = Path.Combine(rootTemp, "ClientData");
        var verifyOut = Path.Combine(rootTemp, "VerifiedOut");
        Directory.CreateDirectory(srvData);
        Directory.CreateDirectory(cliData);
        Directory.CreateDirectory(verifyOut);

        Process? serverProc = null;
        try
        {
            // 1. Create a real 3-page PDF via Win32 GDI ("Microsoft Print to PDF") containing Vietnamese diacritics & table boxes
            var multiPageSrcPdf = Path.Combine(rootTemp, "Bao_cao_3_trang_bang_bieu.pdf");
            CreateRealThreePageVietnameseGdiPdf(multiPageSrcPdf);
            var srcInspect = PdfDocumentService.InspectPdf(multiPageSrcPdf);
            Assert.Equal(3, srcInspect.PageCount);

            // 2. Launch real Server.Service.exe on dedicated HTTPS port 15443
            var repoRoot = FindSolutionRoot(AppContext.BaseDirectory);
            string[] srvCandidates =
            {
                Path.Combine(repoRoot, @"src\Server.Service\bin\Release\net10.0-windows\PhuocHao.PrintServer.Service.exe"),
                Path.Combine(repoRoot, @"src\Server.Service\bin\Debug\net10.0-windows\PhuocHao.PrintServer.Service.exe"),
                Path.Combine(repoRoot, @"artifacts\publish\server\PhuocHao.PrintServer.Service.exe")
            };
            var srvExe = srvCandidates.FirstOrDefault(File.Exists);
            Assert.False(string.IsNullOrWhiteSpace(srvExe), "Missing Server executable.");

            var psi = new ProcessStartInfo(srvExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.Environment["PHUOCHAO_SERVER_DATA_DIR"] = srvData;
            psi.ArgumentList.Add("--Server:HttpsPort=15443");
            psi.ArgumentList.Add("--Server:DiscoveryPort=15444");
            psi.ArgumentList.Add($"--Server:TestOutputDirectory={verifyOut}");
            serverProc = Process.Start(psi)!;

            // Wait until initial-pairing-code.txt is written & HTTPS server responds
            var pinFile = Path.Combine(srvData, "Security", "initial-pairing-code.txt");
            string? pin = null;
            for (int i = 0; i < 30; i++)
            {
                if (File.Exists(pinFile))
                {
                    var probe = await Shared.Networking.PinnedServerHttpClient.ProbeServerForPairingAsync("https://127.0.0.1:15443");
                    if (probe.Reachable)
                    {
                        pin = (await File.ReadAllTextAsync(pinFile)).Trim();
                        break;
                    }
                }
                await Task.Delay(300);
            }
            Assert.False(string.IsNullOrWhiteSpace(pin), "Server HTTPS 15443 did not start in time.");

            // Enable "Microsoft Print to PDF" as a test target via Admin Token so Server renders into verifyOut
            var adminToken = DpapiSecretStore.LoadSecret(Path.Combine(srvData, "Security", "admin-local.token"))!;
            var (_, certThumb, _, _) = await Shared.Networking.PinnedServerHttpClient.ProbeServerForPairingAsync("https://127.0.0.1:15443");
            using var adminClient = new Shared.Networking.PinnedServerHttpClient("https://127.0.0.1:15443", certThumb!, adminToken);
            var allPrinters = await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<List<PrinterInfoDto>>(
                adminClient.RawClient, "api/v1/printers?includeAll=true");
            var msPdfTarget = allPrinters!.First(p => p.SystemName.Equals("Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase));
            await System.Net.Http.Json.HttpClientJsonExtensions.PutAsJsonAsync(
                adminClient.RawClient,
                $"api/v1/printers/{msPdfTarget.Id}",
                new UpdatePrinterConfigRequest("Máy in Kiểm thử E2E", "Kỹ thuật", true, true, 20, false, null));

            // 3. Start real ClientRuntimeEngine, pair over pinned HTTPS, and enqueue 3-page job with PageRange="1,3" & Copies=2!
            var cliLogger = LoggingConfigurator.CreateLogger(cliData, "e2e-client");
            var cliDbOpts = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<Client.Service.Data.ClientDbContext>()
                .UseSqlite($"Data Source={Path.Combine(cliData, "client.db")};Cache=Shared")
                .Options;

            await using var clientEngine = new Client.Service.ClientRuntimeEngine(
                new InlineClientDbFactory(cliDbOpts), cliLogger, cliData);
            await clientEngine.StartAsync(hostVirtualPrinterListeners: false, hostNamedPipeServer: false);

            var pairRes = await clientEngine.PairWithServerAsync("127.0.0.1:15443", pin!);
            Assert.True(pairRes.Success, pairRes.MessageVi);

            var jobId = Guid.NewGuid();
            var localSpoolCopy = Path.Combine(clientEngine.SpoolDirectory, $"{jobId:N}.pdf");
            File.Copy(multiPageSrcPdf, localSpoolCopy, true);
            var sha = await Sha256Helper.ComputeFileSha256Async(localSpoolCopy);

            await using (var cdb = new Client.Service.Data.ClientDbContext(cliDbOpts))
            {
                cdb.LocalJobs.Add(new Client.Service.Data.LocalClientJobEntity
                {
                    JobId = jobId,
                    UserName = Environment.UserName,
                    SessionId = 1,
                    MachineName = Environment.MachineName,
                    DocumentName = "Bao_cao_3_trang_bang_bieu.pdf",
                    LocalPdfPath = localSpoolCopy,
                    FileSizeBytes = new FileInfo(localSpoolCopy).Length,
                    Sha256Checksum = sha,
                    SourcePageCount = 3,
                    Status = PrintJobStatus.AwaitingUserConfirmation
                });
                await cdb.SaveChangesAsync();
            }

            // Select pages "1,3" (2 pages) x 2 copies = 4 rendered pages!
            var (enqOk, enqMsg) = await clientEngine.ConfirmAndEnqueueJobAsync(
                jobId,
                new PrintTicketDto(
                    msPdfTarget.Id,
                    msPdfTarget.FriendlyName,
                    PaperId: 9,
                    PaperName: "A4",
                    OutputWidthMm: 210,
                    OutputHeightMm: 297,
                    Orientation: PageOrientationMode.Portrait,
                    Copies: 2,
                    Collate: true,
                    PageRangeExpression: "1,3"));
            Assert.True(enqOk, enqMsg);

            // Wait for Server to complete printing
            PrintJobDto? serverJob = null;
            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(350);
                try
                {
                    serverJob = await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<PrintJobDto>(
                        adminClient.RawClient, $"api/v1/jobs/{jobId}");
                    if (serverJob?.Status is PrintJobStatus.Completed or PrintJobStatus.Failed)
                        break;
                }
                catch { }
            }

            Assert.NotNull(serverJob);
            Assert.Equal(PrintJobStatus.Completed, serverJob!.Status);
            Assert.Equal(4, serverJob.ExpectedRenderedPages);

            var verifiedOutputPdf = Path.Combine(verifyOut, $"{jobId:N}.pdf");
            Assert.True(File.Exists(verifiedOutputPdf));
            var outInspect = PdfDocumentService.InspectPdf(verifiedOutputPdf);
            Assert.Equal(4, outInspect.PageCount);

            // Privacy verification: temporary spool PDF on Server must be auto-deleted upon completion!
            var serverSpoolPdf = Path.Combine(srvData, "Spool", $"{jobId:N}.pdf");
            Assert.False(File.Exists(serverSpoolPdf));
        }
        finally
        {
            if (serverProc is { HasExited: false })
            {
                try { serverProc.Kill(entireProcessTree: true); } catch { }
            }
            serverProc?.Dispose();
            try { Directory.Delete(rootTemp, recursive: true); } catch { }
        }
    }

    private static string FindSolutionRoot(string startDir)
    {
        var dir = new DirectoryInfo(startDir);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "PhuocHaoSmartPrint.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate PhuocHaoSmartPrint.sln");
    }

    private static void CreateRealThreePageVietnameseGdiPdf(string outputPath)
    {
        var hdc = GdiTestHelper.CreateDCW("WINSPOOL", "Microsoft Print to PDF", null, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, hdc);
        try
        {
            var di = new GdiTestHelper.DOCINFOW
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<GdiTestHelper.DOCINFOW>(),
                lpszDocName = "Phước Hào 3-Page Table Test",
                lpszOutput = outputPath
            };
            int jid = GdiTestHelper.StartDocW(hdc, ref di);
            Assert.True(jid > 0);

            for (int p = 1; p <= 3; p++)
            {
                GdiTestHelper.StartPage(hdc);
                string title = $"TRANG {p}/3 — CÔNG TY TNHH SX-TM PHƯỚC HÀO (BẢNG BIỂU & HÌNH KHỐI)";
                GdiTestHelper.TextOutW(hdc, 200, 200, title, title.Length);
                GdiTestHelper.Rectangle(hdc, 200, 320, 1800, 900);
                string row = $"Hàng dữ liệu kiểm thử trang {p}: Kế toán • Hành chính • Kinh doanh";
                GdiTestHelper.TextOutW(hdc, 250, 450, row, row.Length);
                GdiTestHelper.EndPage(hdc);
            }
            GdiTestHelper.EndDoc(hdc);
        }
        finally
        {
            GdiTestHelper.DeleteDC(hdc);
        }
    }

    private sealed class InlineClientDbFactory(Microsoft.EntityFrameworkCore.DbContextOptions<Client.Service.Data.ClientDbContext> opts)
        : Microsoft.EntityFrameworkCore.IDbContextFactory<Client.Service.Data.ClientDbContext>
    {
        public Client.Service.Data.ClientDbContext CreateDbContext() => new(opts);
    }

    private static class GdiTestHelper
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public struct DOCINFOW
        {
            public int cbSize;
            public string? lpszDocName;
            public string? lpszOutput;
            public string? lpszDatatype;
            public uint fwType;
        }

        [System.Runtime.InteropServices.DllImport("gdi32.dll", EntryPoint = "CreateDCW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern IntPtr CreateDCW(string drv, string dev, string? output, IntPtr initData);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);
        [System.Runtime.InteropServices.DllImport("gdi32.dll", EntryPoint = "StartDocW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern int StartDocW(IntPtr hdc, ref DOCINFOW di);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        public static extern int StartPage(IntPtr hdc);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        public static extern int EndPage(IntPtr hdc);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        public static extern int EndDoc(IntPtr hdc);
        [System.Runtime.InteropServices.DllImport("gdi32.dll", EntryPoint = "TextOutW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern bool TextOutW(IntPtr hdc, int x, int y, string text, int len);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        public static extern bool Rectangle(IntPtr hdc, int left, int top, int right, int bottom);
    }
}
