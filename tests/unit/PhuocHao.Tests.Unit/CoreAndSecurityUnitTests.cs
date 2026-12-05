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
}
