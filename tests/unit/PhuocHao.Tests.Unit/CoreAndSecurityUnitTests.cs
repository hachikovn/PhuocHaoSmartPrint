using Server.PrintEngine;
using Shared.Contracts;
using Shared.Core;
using Shared.Networking;

namespace PhuocHao.Tests.Unit;

public class CoreAndSecurityUnitTests
{
    [Fact]
    public void PageRangeParser_Validates_Ranges_And_OddEven_Subsets()
    {
        var (okAll, _, allPages) = PageRangeParser.Parse("", 6, PageSubsetMode.AllPages);
        Assert.True(okAll);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, allPages);

        var (okCustom, _, customPages) = PageRangeParser.Parse("1, 3, 5-6", 6, PageSubsetMode.AllPages);
        Assert.True(okCustom);
        Assert.Equal(new[] { 0, 2, 4, 5 }, customPages);

        var (okOdd, _, oddPages) = PageRangeParser.Parse("1-6", 6, PageSubsetMode.OddPagesOnly);
        Assert.True(okOdd);
        Assert.Equal(new[] { 0, 2, 4 }, oddPages);

        var (okEven, _, evenPages) = PageRangeParser.Parse("1-6", 6, PageSubsetMode.EvenPagesOnly);
        Assert.True(okEven);
        Assert.Equal(new[] { 1, 3, 5 }, evenPages);

        var (badOut, errOut, _) = PageRangeParser.Parse("1-9", 5, PageSubsetMode.AllPages);
        Assert.False(badOut);
        Assert.NotNull(errOut);

        var (badSyntax, _, _) = PageRangeParser.Parse("abc", 5, PageSubsetMode.AllPages);
        Assert.False(badSyntax);
    }

    [Fact]
    public void PageLayoutCalculator_Detects_Clipping_On_ActualSize_And_Fits_Properly()
    {
        var a4Hw = new PrintableAreaMmDto(210, 297, 4.2, 4.2, 201.6, 288.6);

        // Source A3 (297x420) printed at ActualSize (100%) on A4 must trigger HasClippingRisk!
        var clipped = PageLayoutCalculator.ComputePlacement(
            297, 420, 210, 297, a4Hw,
            PageOrientationMode.Portrait, PageFitMode.ActualSize, 100, true, false);
        Assert.True(clipped.HasClippingRisk);
        Assert.NotNull(clipped.ClippingWarningVi);

        // Same A3 source with FitToPrintableArea must NOT clip!
        var fitted = PageLayoutCalculator.ComputePlacement(
            297, 420, 210, 297, a4Hw,
            PageOrientationMode.Portrait, PageFitMode.FitToPrintableArea, 100, true, false);
        Assert.False(fitted.HasClippingRisk);
        Assert.True(fitted.DestWidthMm <= a4Hw.PrintableWidthMm + 0.1);
        Assert.True(fitted.DestHeightMm <= a4Hw.PrintableHeightMm + 0.1);
    }

    [Fact]
    public void SafePathValidator_Blocks_PathTraversal_Attacks()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "PhuocHao_SafePathTest");
        Directory.CreateDirectory(baseDir);

        Assert.Throws<UnauthorizedAccessException>(() =>
            AppPaths.EnsureSafeChildPath(baseDir, @"..\..\Windows\System32\cmd.exe"));

        Assert.Throws<UnauthorizedAccessException>(() =>
            AppPaths.EnsureSafeChildPath(baseDir, @"C:\Windows\win.ini"));

        var safe = AppPaths.EnsureSafeChildPath(baseDir, "Bao_cao_thang_12.pdf");
        Assert.StartsWith(Path.GetFullPath(baseDir), safe, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PdfValidator_Rejects_DisguisedExecutable_And_TruncatedPdf()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"PhuocHao_PdfVal_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var fakeExe = Path.Combine(tempDir, "malware.pdf");
            File.WriteAllBytes(fakeExe, "MZ\x90\x00ThisIsAnExeNotAPdf__________________"u8.ToArray());
            var (valid1, err1) = Sha256Helper.ValidatePdfFile(fakeExe);
            Assert.False(valid1);
            Assert.NotNull(err1);

            var truncatedPdf = Path.Combine(tempDir, "truncated.pdf");
            File.WriteAllBytes(truncatedPdf, "%PDF-1.7\n1 0 obj\n<< /Type /Catalog >>\n"u8.ToArray());
            var (valid2, err2) = Sha256Helper.ValidatePdfFile(truncatedPdf);
            Assert.False(valid2);
            Assert.Contains("%%EOF", err2);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void Dpapi_And_TlsCertificateGeneration_RoundTrip_Cleanly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"PhuocHao_Crypto_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var secretFile = Path.Combine(tempDir, "token.sec");
            var original = Sha256Helper.GenerateSecureToken(32);
            DpapiSecretStore.SaveSecret(secretFile, original);

            var rawOnDisk = File.ReadAllBytes(secretFile);
            Assert.NotEqual(System.Text.Encoding.UTF8.GetBytes(original), rawOnDisk);

            var decrypted = DpapiSecretStore.LoadSecret(secretFile);
            Assert.Equal(original, decrypted);

            var (cert, thumbprint) = SelfSignedTlsCertManager.GetOrCreateServerCertificate(tempDir, "SRV-UNITTEST");
            using (cert)
            {
                Assert.True(cert.HasPrivateKey);
                Assert.Equal(64, thumbprint.Length);
            }
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void AntiLoop_Classifier_Blocks_VirtualPrinters_And_Allows_PhysicalUsbPrinters()
    {
        var (ourVp, _) = Win32GdiPrintEngine.ClassifyVirtualOrLoopPrinter(BrandConstants.VirtualPrinterName, "Microsoft Print To PDF", "PH_SMARTPRINT_19100");
        Assert.True(ourVp);

        var (msPdf, _) = Win32GdiPrintEngine.ClassifyVirtualOrLoopPrinter("Microsoft Print to PDF", "Microsoft Print To PDF", "PORTPROMPT:");
        Assert.True(msPdf);

        var (canonUsb, _) = Win32GdiPrintEngine.ClassifyVirtualOrLoopPrinter("Canon LBP 2900", "Canon CAPT Printer Driver", "USB001");
        Assert.False(canonUsb);

        var (brotherUsb, _) = Win32GdiPrintEngine.ClassifyVirtualOrLoopPrinter("Brother HL-L2360D series", "Brother HL-L2360D series", "USB002");
        Assert.False(brotherUsb);
    }

    [Fact]
    public void ReportExporter_Generates_Valid_Utf8Csv_And_ExcelXlsx_With_VietnameseDiacritics()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"PhuocHao_Export_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var sample = new[]
            {
                new PrintJobDto(
                    Guid.NewGuid(), "PH-DEV1", "PC-KETOAN01", "nguyenvanphuochao", "Kế toán",
                    "prt_1", "Canon LBP 2900 – Kế toán", "Báo cáo tài chính quý 4.xlsx",
                    5, 10, 10, 2, "A4", PageOrientationMode.Portrait, DuplexMode.Simplex, ColorOutputMode.Monochrome,
                    48200, "abc123", 10, 12, PrintJobStatus.Completed, "Đã in thành công",
                    null, null, null, new PrintTicketDto("prt_1", "Canon LBP 2900"),
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
                    false, false, false, false)
            };

            var csvPath = Path.Combine(tempDir, "baocao.csv");
            var xlsxPath = Path.Combine(tempDir, "baocao.xlsx");

            ReportExporter.ExportJobsToCsv(csvPath, sample);
            ReportExporter.ExportJobsToExcel(xlsxPath, sample);

            Assert.True(File.Exists(csvPath));
            Assert.Contains("Báo cáo tài chính quý 4.xlsx", File.ReadAllText(csvPath));

            Assert.True(File.Exists(xlsxPath));
            Assert.True(new FileInfo(xlsxPath).Length > 1000);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ExponentialBackoff_Stays_Within_Configured_Bounds()
    {
        var d1 = ExponentialBackoff.ComputeDelay(1, 1000, 30_000);
        var d10 = ExponentialBackoff.ComputeDelay(10, 1000, 30_000);
        Assert.InRange(d1.TotalMilliseconds, 2000, 3000);
        Assert.InRange(d10.TotalMilliseconds, 1000, 30_000);
    }

    [Fact]
    public void ZaloQrAndSemVerUpdateHelpers_GenerateValidPngAndCompareVersions()
    {
        Assert.Equal("Đỗ Hồng Minh", BrandConstants.AuthorName);
        Assert.Equal("0965924444", BrandConstants.SupportPhone);
        Assert.Equal("https://zalo.me/0965924444", BrandConstants.ZaloSupportUrl);

        var png = SupportContactHelper.GetZaloQrPngBytes();
        Assert.NotNull(png);
        Assert.True(png.Length > 300);
        // Verify PNG magic signature: 89 50 4E 47 0D 0A 1A 0A
        Assert.Equal(0x89, png[0]);
        Assert.Equal(0x50, png[1]);
        Assert.Equal(0x4E, png[2]);
        Assert.Equal(0x47, png[3]);

        Assert.True(AppUpdateService.ParseSemVer("v1.1.1") > AppUpdateService.ParseSemVer("1.1.0"));
        Assert.True(AppUpdateService.ParseSemVer("1.2.0") > AppUpdateService.ParseSemVer("1.1.9"));
        Assert.Equal(AppUpdateService.ParseSemVer("v1.1.0"), AppUpdateService.ParseSemVer("1.1.0"));
    }

    [Fact]
    public void EpsonLq310_HalfA4_CustomForm_PreservesWideInPortrait_And_TrimsBlankBottomHalf()
    {
        // Default A4 hardware margins reported by printer before selecting custom form
        var defaultA4Margins = new PrintableAreaMmDto(210.0, 297.0, 3.5, 4.2, 203.0, 288.6);

        // Custom LQ-310 Half-A4 form: Width = 210.0 mm, Height = 148.5 mm (297/2) in DMORIENT_PORTRAIT!
        var placement = PageLayoutCalculator.ComputePlacement(
            sourceWidthMm: 210.0,
            sourceHeightMm: 148.5,
            targetPaperWidthMm: 210.0,
            targetPaperHeightMm: 148.5,
            hardwareMargins: defaultA4Margins,
            outputOrientation: PageOrientationMode.Portrait,
            fitMode: PageFitMode.FitToPrintableArea,
            customScalePercent: 100.0,
            centerOnPage: true,
            autoRotate: true);

        Assert.Equal(210.0, placement.PaperWidthMm, 1);
        Assert.Equal(148.5, placement.PaperHeightMm, 1);
        Assert.False(placement.RotateSource90Degrees);
        Assert.InRange(placement.EffectiveScaleRatio, 0.93, 1.0);
        Assert.InRange(placement.DestWidthMm, 195.0, 204.0);
        Assert.InRange(placement.DestHeightMm, 138.0, 141.0);
        Assert.True(placement.DestTopMm >= 0);
    }

    [Fact]
    public void SmartPrintMemory_RemembersDeviceAndTicket_AcrossExactAndNumberedTemplates_And_SelectsNormalQuality()
    {
        // 1. Verify Normal Standard Resolution selection skips Economy/Draft (<300 DPI)
        var epsonResolutions = new[]
        {
            new PrintResolutionOptionDto(120, 72, "Tiết kiệm / Nháp (120 × 72 DPI)"),
            new PrintResolutionOptionDto(180, 180, "Tiết kiệm / Nháp (180 × 180 DPI)"),
            new PrintResolutionOptionDto(360, 180, "Bình thường (360 × 180 DPI)"),
            new PrintResolutionOptionDto(720, 720, "Chất lượng cao (720 × 720 DPI)")
        };

        var normalPicked = SmartPrintMemoryService.SelectNormalDefaultResolution(epsonResolutions);
        Assert.NotNull(normalPicked);
        Assert.Equal(360, normalPicked!.DpiX);
        Assert.Equal(180, normalPicked.DpiY);

        // 2. Save profile for a warehouse delivery slip on Epson LQ-310 (210 x 148.5 mm)
        var lqTicket = new PrintTicketDto(
            TargetPrinterId: "prt_epson_lq310",
            TargetPrinterName: "EPSON LQ-310",
            PaperId: 132,
            PaperName: "HoaDon_HalfA4 (210 x 148.5 mm)",
            OutputWidthMm: 210.0,
            OutputHeightMm: 148.5,
            Orientation: PageOrientationMode.Portrait,
            Copies: 3, // Should be sanitized back to 1 in memory!
            ColorMode: ColorOutputMode.Monochrome,
            DpiX: 360,
            DpiY: 180,
            TrimTrailingBlankArea: true);

        string json = SmartPrintMemoryService.UpsertProfile(
            "[]",
            "Microsoft Excel - Phieu_Giao_Hang_20261209_00125.xlsx",
            "sha_first_doc",
            210.0,
            297.0,
            lqTicket);

        // 2a. Exact filename match
        var exactMatch = SmartPrintMemoryService.FindBestMatch(
            json,
            "Microsoft Excel - Phieu_Giao_Hang_20261209_00125.xlsx",
            "sha_edited_content",
            210.0,
            297.0);
        Assert.NotNull(exactMatch);
        Assert.Equal(SmartMatchKind.ExactDocumentName, exactMatch!.MatchKind);
        Assert.Equal("prt_epson_lq310", exactMatch.Profile.Ticket.TargetPrinterId);
        Assert.Equal(132, exactMatch.Profile.Ticket.PaperId);
        Assert.Equal(1, exactMatch.Profile.Ticket.Copies);

        // 2b. Next-day numbered delivery slip matches via Smart Template Pattern!
        var templateMatch = SmartPrintMemoryService.FindBestMatch(
            json,
            "Microsoft Excel - Phieu_Giao_Hang_20261210_00126.xlsx",
            "sha_next_day_doc",
            210.0,
            297.0);
        Assert.NotNull(templateMatch);
        Assert.Equal(SmartMatchKind.TemplatePattern, templateMatch!.MatchKind);
        Assert.Equal("prt_epson_lq310", templateMatch.Profile.Ticket.TargetPrinterId);
        Assert.Equal(148.5, templateMatch.Profile.Ticket.OutputHeightMm);

        // 2c. Generic "Document1" / "Untitled2" must NOT false-match!
        Assert.Equal("", SmartPrintMemoryService.BuildTemplateKey("Document1"));
        Assert.Equal("", SmartPrintMemoryService.BuildTemplateKey("Untitled - Notepad"));
    }

    [Fact]
    public void DotMatrixCrispInkEnhancement_EliminatesHalftoneGrayDithering_And_ReinforcesHairlineStrokes()
    {
        Assert.True(PdfDocumentService.IsLikelyDotMatrixOrImpactPrinter("EPSON LQ-310 ESC/P2", supportsColor: false, maxDpiY: 180));
        Assert.True(PdfDocumentService.IsLikelyDotMatrixOrImpactPrinter("Generic 24-Pin Printer", supportsColor: false, maxDpiY: 180));
        Assert.False(PdfDocumentService.IsLikelyDotMatrixOrImpactPrinter("EPSON L1210 Series", supportsColor: true, maxDpiY: 720));
        Assert.False(PdfDocumentService.IsLikelyDotMatrixOrImpactPrinter("Brother HL-L2360D series", supportsColor: false, maxDpiY: 600));

        // 8x2 BGRA image containing an isolated 1px anti-aliased gray vertical hairline at x = 2 (RGB = 155,155,155)
        int w = 8, h = 2, stride = w * 4;
        byte[] bgra = new byte[stride * h];
        Array.Fill(bgra, (byte)255);

        for (int y = 0; y < h; y++)
        {
            int px = (y * stride) + (2 * 4);
            bgra[px] = 155;     // B
            bgra[px + 1] = 155; // G
            bgra[px + 2] = 155; // R
            bgra[px + 3] = 255; // A
        }

        PdfDocumentService.ApplyDotMatrixCrispInkEnhancement(bgra, w, h, stride, reinforceHorizontal1PxStrokes: true);

        // Verify zero gray pixels remain anywhere (eliminates 100% of Unidrv checkerboard halftone dithering)
        for (int i = 0; i < bgra.Length; i += 4)
        {
            Assert.True(bgra[i] == 0 || bgra[i] == 255);
            Assert.Equal(bgra[i], bgra[i + 1]);
            Assert.Equal(bgra[i], bgra[i + 2]);
        }

        // Verify isolated 1px gray line at x=2 was snapped to pure #000000 AND reinforced to 2px (x=2 and x=3), while x=1 and x=4 stay white
        Assert.Equal(255, bgra[1 * 4]);
        Assert.Equal(0, bgra[2 * 4]);
        Assert.Equal(0, bgra[3 * 4]);
        Assert.Equal(255, bgra[4 * 4]);

        // Verify BoldClear (2D thickening) also doubles a 1px horizontal line at y=2 into 2 adjacent pin rows (y=2 and y=3) while keeping y=4 white!
        int w2 = 6, h2 = 6, stride2 = w2 * 4;
        byte[] bgra2 = new byte[stride2 * h2];
        Array.Fill(bgra2, (byte)255);
        for (int x = 1; x <= 4; x++)
        {
            int px = (2 * stride2) + (x * 4);
            bgra2[px] = 175;
            bgra2[px + 1] = 175;
            bgra2[px + 2] = 175;
        }

        PdfDocumentService.ApplyDotMatrixDensityEnhancement(bgra2, w2, h2, stride2, DotMatrixInkDensityMode.BoldClear, highDpiHorizontal: true);
        Assert.Equal(255, bgra2[(1 * stride2) + (2 * 4)]);
        Assert.Equal(0, bgra2[(2 * stride2) + (2 * 4)]);
        Assert.Equal(0, bgra2[(3 * stride2) + (2 * 4)]);
        Assert.Equal(255, bgra2[(4 * stride2) + (2 * 4)]);
    }

    [Fact]
    public void InkjetPhysicalSheetMatch_EliminatesDoubleMargins_And_TightEdgeToEdge_ExpandsToHardwareBoundary()
    {
        // Live hardware metrics of EPSON L1210 / L3250 on standard A4 (2.96mm hardware margin -> 204x291mm printable)
        var epsonL1210A4 = new PrintableAreaMmDto(210.0, 297.0, 2.96, 2.96, 204.0, 291.0);

        // 1. Default PhysicalSheetMatch on A4 (210x297) -> maps 1:1 to physical paper origin (0, 0) with ZERO double margin & ZERO shrinkage!
        var sheetMatch = PageLayoutCalculator.ComputePlacement(
            sourceWidthMm: 210.0,
            sourceHeightMm: 297.0,
            targetPaperWidthMm: 210.0,
            targetPaperHeightMm: 297.0,
            hardwareMargins: epsonL1210A4,
            outputOrientation: PageOrientationMode.Portrait,
            fitMode: PageFitMode.PhysicalSheetMatch);

        Assert.Equal(1.0, sheetMatch.EffectiveScaleRatio, 3);
        Assert.Equal(0.0, sheetMatch.DestLeftMm, 2);
        Assert.Equal(0.0, sheetMatch.DestTopMm, 2);
        Assert.Equal(210.0, sheetMatch.DestWidthMm, 2);
        Assert.Equal(297.0, sheetMatch.DestHeightMm, 2);
        Assert.False(sheetMatch.HasClippingRisk);

        // 2. TightEdgeToEdge after 4-side white margin crop (e.g. cropped content 170 x 242.5 mm) expands right to 2.96mm inkjet boundary!
        var tightStandard = PageLayoutCalculator.ComputePlacement(
            sourceWidthMm: 170.0,
            sourceHeightMm: 242.5,
            targetPaperWidthMm: 210.0,
            targetPaperHeightMm: 297.0,
            hardwareMargins: epsonL1210A4,
            outputOrientation: PageOrientationMode.Portrait,
            fitMode: PageFitMode.TightEdgeToEdge);

        Assert.Equal(1.2, tightStandard.EffectiveScaleRatio, 2);
        Assert.Equal(2.96, tightStandard.DestLeftMm, 2);
        Assert.Equal(2.96, tightStandard.DestTopMm, 2);
        Assert.Equal(204.0, tightStandard.DestWidthMm, 1);
        Assert.Equal(291.0, tightStandard.DestHeightMm, 1);
        Assert.False(tightStandard.HasClippingRisk);

        // 3. TightEdgeToEdge on Borderless paper (Offset = 0.0, Printable = 210x297) reaches 0.0mm physical edge!
        var epsonBorderlessA4 = new PrintableAreaMmDto(210.0, 297.0, 0.0, 0.0, 210.0, 297.0);
        var tightBorderless = PageLayoutCalculator.ComputePlacement(
            sourceWidthMm: 170.0,
            sourceHeightMm: 242.5,
            targetPaperWidthMm: 210.0,
            targetPaperHeightMm: 297.0,
            hardwareMargins: epsonBorderlessA4,
            outputOrientation: PageOrientationMode.Portrait,
            fitMode: PageFitMode.TightEdgeToEdge);

        Assert.Equal(0.0, tightBorderless.DestTopMm, 2);
        Assert.Equal(297.0, tightBorderless.DestHeightMm, 1);

        // 4. StretchFillEdgeToEdge on a cropped Word/PDF text page (158 x 270 mm) eliminates the 20mm side gaps and fills all 4 edges!
        var stretchFourEdges = PageLayoutCalculator.ComputePlacement(
            sourceWidthMm: 158.0,
            sourceHeightMm: 270.0,
            targetPaperWidthMm: 210.0,
            targetPaperHeightMm: 297.0,
            hardwareMargins: epsonL1210A4,
            outputOrientation: PageOrientationMode.Portrait,
            fitMode: PageFitMode.StretchFillEdgeToEdge,
            targetEdgeMarginMm: 0.0);

        Assert.Equal(2.96, stretchFourEdges.DestLeftMm, 2);
        Assert.Equal(2.96, stretchFourEdges.DestTopMm, 2);
        Assert.Equal(204.0, stretchFourEdges.DestWidthMm, 1);
        Assert.Equal(291.0, stretchFourEdges.DestHeightMm, 1);

        // 5. Custom targetEdgeMarginMm = 6.0mm places all 4 edges at exact 6.0mm
        var custom6Mm = PageLayoutCalculator.ComputePlacement(
            sourceWidthMm: 158.0,
            sourceHeightMm: 270.0,
            targetPaperWidthMm: 210.0,
            targetPaperHeightMm: 297.0,
            hardwareMargins: epsonL1210A4,
            outputOrientation: PageOrientationMode.Portrait,
            fitMode: PageFitMode.StretchFillEdgeToEdge,
            targetEdgeMarginMm: 6.0);

        Assert.Equal(6.0, custom6Mm.DestLeftMm, 2);
        Assert.Equal(6.0, custom6Mm.DestTopMm, 2);
        Assert.Equal(198.0, custom6Mm.DestWidthMm, 1);
        Assert.Equal(285.0, custom6Mm.DestHeightMm, 1);
    }

    [Fact]
    public void PersistentServerCert_MachineDpapiBackup_And_HmacMutualRebind_PreservePairingAcrossUpgrades()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"PhuocHao_PersistPair_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Server TLS certificate must keep the exact same SHA-256 thumbprint across restarts & upgrades,
            //    even if legacy user-scoped server-tls.pwd is removed (relying on LocalMachine server-tls.machine.pwd)!
            string thumb1;
            using (var res1 = SelfSignedTlsCertManager.GetOrCreateServerCertificate(tempDir, "SRV-MAY01-TEST").Certificate)
            {
                thumb1 = SelfSignedTlsCertManager.GetSha256Thumbprint(res1);
            }

            var legacyPwd = Path.Combine(tempDir, "Security", "server-tls.pwd");
            if (File.Exists(legacyPwd))
                File.Delete(legacyPwd);

            string thumb2;
            using (var res2 = SelfSignedTlsCertManager.GetOrCreateServerCertificate(tempDir, "SRV-MAY01-TEST").Certificate)
            {
                thumb2 = SelfSignedTlsCertManager.GetSha256Thumbprint(res2);
            }
            Assert.Equal(thumb1, thumb2);

            // 2. Machine-DPAPI string backup round-trips cleanly for SQLite ProtectedAccessToken
            var rawToken = Sha256Helper.GenerateSecureToken(32);
            var protectedStr = DpapiSecretStore.ProtectMachineString(rawToken);
            Assert.NotEqual(rawToken, protectedStr);
            Assert.Equal(rawToken, DpapiSecretStore.UnprotectMachineString(protectedStr));

            // 3. Zero-knowledge Mutual HMAC Rebind Proof succeeds for genuine paired client+server and rejects tampering
            var tokenHashHex = Sha256Helper.ComputeBytesSha256(System.Text.Encoding.UTF8.GetBytes(rawToken));
            var nonce = Sha256Helper.GenerateSecureToken(24);
            var clientProof = HmacRebindProofHelper.ComputeClientProofHex(tokenHashHex, "PH-CLIENT-01", "SRV-MAY01-TEST", thumb2, nonce);
            var serverProof = HmacRebindProofHelper.ComputeServerProofHex(tokenHashHex, "PH-CLIENT-01", "SRV-MAY01-TEST", thumb2, nonce);

            Assert.NotEqual(clientProof, serverProof); // strict domain separation
            Assert.True(HmacRebindProofHelper.FixedTimeHexEquals(
                clientProof,
                HmacRebindProofHelper.ComputeClientProofHex(tokenHashHex, "PH-CLIENT-01", "SRV-MAY01-TEST", thumb2, nonce)));

            var wrongTokenHash = Sha256Helper.ComputeBytesSha256("wrong-token"u8);
            var forgedProof = HmacRebindProofHelper.ComputeServerProofHex(wrongTokenHash, "PH-CLIENT-01", "SRV-MAY01-TEST", thumb2, nonce);
            Assert.False(HmacRebindProofHelper.FixedTimeHexEquals(serverProof, forgedProof));
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void EpsonInkjet_SafePrintableClipRect_EliminatesNegativeBlitCoords_WhilePreservingExactPhysicalAlignment()
    {
        // Real hardware metrics of EPSON L1210 / L3250 on A4 at native 360 x 360 DPI:
        // Physical sheet = 2976 x 4209 px (210 x 297 mm), dcOff = (42, 42) px (2.96 mm),
        // Printable surface (HORZRES x VERTRES) = 2892 x 4125 px (204 x 291 mm).
        // Under PhysicalSheetMatch (1:1), unclipped dest is (-42, -42, 2976, 4209).
        var clip = Win32GdiPrintEngine.ComputeSafePrintableClipRect(
            destX: -42,
            destY: -42,
            destW: 2976,
            destH: 4209,
            horzRes: 2892,
            vertRes: 4125,
            bmpW: 2976,
            bmpH: 4209);

        // Must stay strictly inside [0 .. HORZRES] x [0 .. VERTRES] with zero negative coordinates
        Assert.Equal(0, clip.VisLeft);
        Assert.Equal(0, clip.VisTop);
        Assert.Equal(2892, clip.VisWidth);
        Assert.Equal(4125, clip.VisHeight);

        // And crop exact (42, 42) hardware margin from the rendered 360 DPI sheet so physical paper alignment is 1:1 (0.00mm shift!)
        Assert.Equal(42, clip.SrcLeft);
        Assert.Equal(42, clip.SrcTop);
        Assert.Equal(2892, clip.SrcWidth);
        Assert.Equal(4125, clip.SrcHeight);

        // When printing inside printable bounds (e.g. centered smaller image at +100, +150, 1200x1600), zero pixels are cropped
        var inner = Win32GdiPrintEngine.ComputeSafePrintableClipRect(
            destX: 100,
            destY: 150,
            destW: 1200,
            destH: 1600,
            horzRes: 2892,
            vertRes: 4125,
            bmpW: 1200,
            bmpH: 1600);

        Assert.Equal(100, inner.VisLeft);
        Assert.Equal(150, inner.VisTop);
        Assert.Equal(1200, inner.VisWidth);
        Assert.Equal(1600, inner.VisHeight);
        Assert.Equal(0, inner.SrcLeft);
        Assert.Equal(0, inner.SrcTop);
        Assert.Equal(1200, inner.SrcWidth);
        Assert.Equal(1600, inner.SrcHeight);

        // Verify Blank-Page Feed Guarantee:
        // 1) A 100% pure white printable region is detected as blank, and stamping places a microscopic 4x4 anchor
        //    strictly INSIDE the clipped printable region (clip.SrcLeft..+SrcWidth) while leaving outer border untouched.
        int testW = 120, testH = 120, testStride = testW * 4;
        byte[] blankBgra = new byte[testStride * testH];
        Array.Fill(blankBgra, (byte)255);

        Assert.True(Win32GdiPrintEngine.IsBitmapRegionCompletelyBlankWhite(blankBgra, testStride, left: 20, top: 20, width: 80, height: 80));
        Win32GdiPrintEngine.StampInvisibleBlankPageFeedAnchor(blankBgra, testStride, left: 20, top: 20, width: 80, height: 80);
        Assert.False(Win32GdiPrintEngine.IsBitmapRegionCompletelyBlankWhite(blankBgra, testStride, left: 20, top: 20, width: 80, height: 80));

        // 2) Any page that already has real document content is detected as non-blank immediately and NEVER altered!
        byte[] contentBgra = new byte[testStride * testH];
        Array.Fill(contentBgra, (byte)255);
        int textPx = (50 * testStride) + (50 * 4);
        contentBgra[textPx] = 30;
        contentBgra[textPx + 1] = 30;
        contentBgra[textPx + 2] = 30;
        Assert.False(Win32GdiPrintEngine.IsBitmapRegionCompletelyBlankWhite(contentBgra, testStride, left: 20, top: 20, width: 80, height: 80));
    }
}
