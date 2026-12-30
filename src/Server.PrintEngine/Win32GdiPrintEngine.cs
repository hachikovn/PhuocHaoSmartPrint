using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Serilog;
using Shared.Contracts;
using Shared.Core;
using static Server.PrintEngine.Win32PrintingNative;

namespace Server.PrintEngine;

/// <summary>
/// Headless Session-0-safe Windows Print Engine built strictly on native winspool.drv + gdi32.dll + PDFiumCore.
/// Never uses System.Printing or System.Drawing.Printing, never depends on Microsoft Office COM,
/// and enforces strict single-layer page filtering, single-layer copy multiplication, and anti-loop virtual printer detection.
/// </summary>
public sealed class Win32GdiPrintEngine : IPrintEngine
{
    private readonly ILogger _logger;

    public Win32GdiPrintEngine(ILogger logger)
    {
        _logger = logger;
    }

    public IReadOnlyList<DiscoveredHardwarePrinter> DiscoverInstalledPrinters(bool includeExcludedVirtualPrinters = true)
    {
        var results = new List<DiscoveredHardwarePrinter>();
        // Strictly enumerate LOCAL printers only (never PRINTER_ENUM_CONNECTIONS SMB/RPC network shares!)
        uint flags = PRINTER_ENUM_LOCAL;

        EnumPrintersW(flags, null, 2, IntPtr.Zero, 0, out var needed, out _);
        if (needed == 0)
            return results;

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!EnumPrintersW(flags, null, 2, buffer, needed, out _, out var returned))
                return results;

            int stride = Marshal.SizeOf<PRINTER_INFO_2W>();
            for (int i = 0; i < returned; i++)
            {
                var info = Marshal.PtrToStructure<PRINTER_INFO_2W>(IntPtr.Add(buffer, i * stride));
                var sysName = info.pPrinterName ?? "";
                if (string.IsNullOrWhiteSpace(sysName) || sysName.StartsWith(@"\\", StringComparison.Ordinal))
                    continue;

                var drv = info.pDriverName ?? "";
                var port = info.pPortName ?? "";

                var (isVirtual, exclusionReason) = ClassifyVirtualOrLoopPrinter(sysName, drv, port);
                if (isVirtual && !includeExcludedVirtualPrinters)
                    continue;

                var (health, statusVi) = MapPrinterHealth(info.Status, info.Attributes);
                PrinterCapabilitiesDto caps;
                if (isVirtual)
                {
                    caps = BuildFallbackCapabilities();
                }
                else
                {
                    try
                    {
                        var capTask = Task.Run(() => ReadPrinterCapabilities(sysName, port));
                        caps = capTask.Wait(TimeSpan.FromSeconds(2.5))
                            ? capTask.Result
                            : BuildFallbackCapabilities();
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning(ex, "Không đọc được đầy đủ thông số của máy in '{Printer}', sử dụng cấu hình cơ bản.", sysName);
                        caps = BuildFallbackCapabilities();
                    }
                }

                var stableId = ComputePrinterId(sysName);
                results.Add(new DiscoveredHardwarePrinter(
                    stableId,
                    sysName,
                    drv,
                    port,
                    isVirtual,
                    exclusionReason,
                    health,
                    statusVi,
                    (int)info.cJobs,
                    caps));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return results;
    }

    public static (bool IsVirtualOrExcluded, string? ReasonVi) ClassifyVirtualOrLoopPrinter(
        string printerName,
        string driverName,
        string portName)
    {
        if (string.Equals(printerName, BrandConstants.VirtualPrinterName, StringComparison.OrdinalIgnoreCase) ||
            portName.StartsWith("PH_SMARTPRINT", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "Chính là máy in ảo Phước Hào Smart Print (Bị khóa để chống vòng lặp in vô tận).");
        }

        if (portName.StartsWith("PORTPROMPT:", StringComparison.OrdinalIgnoreCase) ||
            portName.StartsWith("FILE:", StringComparison.OrdinalIgnoreCase) ||
            portName.Equals("nul:", StringComparison.OrdinalIgnoreCase) ||
            portName.StartsWith("FOXIT_", StringComparison.OrdinalIgnoreCase) ||
            portName.Contains("VirtualPrinter", StringComparison.OrdinalIgnoreCase) ||
            portName.Contains("onenote-psa:", StringComparison.OrdinalIgnoreCase))
        {
            return (true, $"Máy in xuất tệp/ảo cục bộ (Cổng {portName}).");
        }

        string[] virtualDrivers =
        {
            "Microsoft Print To PDF",
            "Microsoft XPS Document Writer",
            "Microsoft Virtual Print Class Driver",
            "Send to Microsoft OneNote",
            "Foxit PDF",
            "Adobe PDF",
            "Print to Evernote"
        };

        foreach (var vd in virtualDrivers)
        {
            if (driverName.Contains(vd, StringComparison.OrdinalIgnoreCase) ||
                printerName.Contains(vd, StringComparison.OrdinalIgnoreCase))
            {
                return (true, $"Driver máy in ảo ({driverName}).");
            }
        }

        return (false, null);
    }

    public PrinterCapabilitiesDto ReadPrinterCapabilities(string systemPrinterName, string portName)
    {
        bool supportsDuplex = DeviceCapabilitiesW(systemPrinterName, portName, DC_DUPLEX, IntPtr.Zero, IntPtr.Zero) > 0;
        bool supportsColor = DeviceCapabilitiesW(systemPrinterName, portName, DC_COLORDEVICE, IntPtr.Zero, IntPtr.Zero) > 0;
        bool supportsCollate = DeviceCapabilitiesW(systemPrinterName, portName, DC_COLLATE, IntPtr.Zero, IntPtr.Zero) > 0;

        int maxCopies = DeviceCapabilitiesW(systemPrinterName, portName, DC_COPIES, IntPtr.Zero, IntPtr.Zero);
        if (maxCopies <= 0 || maxCopies > 999) maxCopies = 99;

        int landscapeRot = DeviceCapabilitiesW(systemPrinterName, portName, DC_ORIENTATION, IntPtr.Zero, IntPtr.Zero);
        if (landscapeRot is not (90 or 270)) landscapeRot = 90;

        short defaultPaperId = 9; // A4
        int nativeDpiX = 300;
        int nativeDpiY = 300;
        PrintableAreaMmDto printableArea = new(210, 297, 4.2, 4.2, 201.6, 288.6);

        // Read default DEVMODE + hardware printable margins + native GDI DPI via CreateDCW
        if (OpenPrinterW(systemPrinterName, out var hPrinter, IntPtr.Zero) && hPrinter != IntPtr.Zero)
        {
            try
            {
                int dmBytes = DocumentPropertiesW(IntPtr.Zero, hPrinter, systemPrinterName, IntPtr.Zero, IntPtr.Zero, 0);
                if (dmBytes >= 220)
                {
                    var pDevMode = Marshal.AllocHGlobal(dmBytes);
                    try
                    {
                        if (DocumentPropertiesW(IntPtr.Zero, hPrinter, systemPrinterName, pDevMode, IntPtr.Zero, DM_OUT_BUFFER) >= 0)
                        {
                            short dmPaper = Marshal.ReadInt16(pDevMode, Offset_dmPaperSize);
                            if (dmPaper > 0) defaultPaperId = dmPaper;

                            var hdc = CreateDCW("WINSPOOL", systemPrinterName, null, pDevMode);
                            if (hdc != IntPtr.Zero)
                            {
                                try
                                {
                                    nativeDpiX = Math.Clamp(GetDeviceCaps(hdc, LOGPIXELSX), 72, 1200);
                                    nativeDpiY = Math.Clamp(GetDeviceCaps(hdc, LOGPIXELSY), 72, 1200);
                                    printableArea = ReadPrintableAreaFromDc(hdc);
                                }
                                finally
                                {
                                    DeleteDC(hdc);
                                }
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pDevMode);
                    }
                }
            }
            finally
            {
                ClosePrinter(hPrinter);
            }
        }

        var papers = ReadSupportedPapers(systemPrinterName, portName, defaultPaperId);
        var bins = ReadSupportedBins(systemPrinterName, portName);
        var resolutions = ReadSupportedResolutions(systemPrinterName, portName, nativeDpiX, nativeDpiY);

        return new PrinterCapabilitiesDto(
            supportsDuplex,
            supportsColor,
            supportsCollate,
            maxCopies,
            landscapeRot,
            papers,
            bins,
            resolutions,
            defaultPaperId,
            printableArea);
    }

    private static List<PaperSizeOptionDto> ReadSupportedPapers(string printer, string port, short defaultPaperId)
    {
        var list = new List<PaperSizeOptionDto>();
        int count = DeviceCapabilitiesW(printer, port, DC_PAPERS, IntPtr.Zero, IntPtr.Zero);
        if (count > 0 && count <= 2048)
        {
            int namesByteLen = count * 64 * sizeof(char);
            var pIds = Marshal.AllocHGlobal(count * sizeof(short));
            var pSizes = Marshal.AllocHGlobal(count * Marshal.SizeOf<POINT>());
            var pNames = Marshal.AllocHGlobal(namesByteLen);
            Marshal.Copy(new byte[namesByteLen], 0, pNames, namesByteLen);
            try
            {
                int r1 = DeviceCapabilitiesW(printer, port, DC_PAPERS, pIds, IntPtr.Zero);
                int r2 = DeviceCapabilitiesW(printer, port, DC_PAPERSIZE, pSizes, IntPtr.Zero);
                int r3 = DeviceCapabilitiesW(printer, port, DC_PAPERNAMES, pNames, IntPtr.Zero);
                int validCount = Math.Min(count, Math.Min(r1 > 0 ? r1 : count, r2 > 0 ? r2 : count));

                var seen = new HashSet<short>();
                for (int i = 0; i < validCount; i++)
                {
                    short id = Marshal.ReadInt16(pIds, i * sizeof(short));
                    if (id <= 0 || !seen.Add(id)) continue;

                    var pt = Marshal.PtrToStructure<POINT>(IntPtr.Add(pSizes, i * Marshal.SizeOf<POINT>()));
                    double wMm = Math.Round(pt.X / 10.0, 1); // 0.1mm units -> mm
                    double hMm = Math.Round(pt.Y / 10.0, 1);
                    if (wMm < 20 || hMm < 20) continue;

                    string rawName = r3 > i
                        ? ReadFixedSlotWideString(pNames, i, 64, $"Paper {id}")
                        : $"Paper {id}";

                    string display = FormatPaperDisplayName(rawName, wMm, hMm);
                    list.Add(new PaperSizeOptionDto(id, rawName, display, wMm, hMm, id == defaultPaperId));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pIds);
                Marshal.FreeHGlobal(pSizes);
                Marshal.FreeHGlobal(pNames);
            }
        }

        if (list.Count == 0)
        {
            list.Add(new PaperSizeOptionDto(9, "A4", "A4 (210 × 297 mm)", 210, 297, true));
            list.Add(new PaperSizeOptionDto(11, "A5", "A5 (148 × 210 mm)", 148, 210, false));
            list.Add(new PaperSizeOptionDto(1, "Letter", "Letter (215.9 × 279.4 mm)", 215.9, 279.4, false));
        }

        // Put A4/A5/A3/Letter at the top for Vietnamese enterprise convenience
        return list
            .OrderByDescending(p => p.PaperId == 9)  // A4 first
            .ThenByDescending(p => p.PaperId == 11) // A5 second
            .ThenByDescending(p => p.PaperId == 8)  // A3 third
            .ThenByDescending(p => p.PaperId == 1)  // Letter fourth
            .ThenBy(p => p.Name)
            .ToList();
    }

    private static List<PaperBinOptionDto> ReadSupportedBins(string printer, string port)
    {
        var list = new List<PaperBinOptionDto>();
        int count = DeviceCapabilitiesW(printer, port, DC_BINS, IntPtr.Zero, IntPtr.Zero);
        if (count > 0 && count <= 64)
        {
            int namesByteLen = count * 24 * sizeof(char);
            var pBins = Marshal.AllocHGlobal(count * sizeof(short));
            var pNames = Marshal.AllocHGlobal(namesByteLen);
            Marshal.Copy(new byte[namesByteLen], 0, pNames, namesByteLen);
            try
            {
                int r1 = DeviceCapabilitiesW(printer, port, DC_BINS, pBins, IntPtr.Zero);
                int r2 = DeviceCapabilitiesW(printer, port, DC_BINNAMES, pNames, IntPtr.Zero);
                int n = Math.Min(count, r1 > 0 ? r1 : count);
                var seen = new HashSet<short>();
                for (int i = 0; i < n; i++)
                {
                    short binId = Marshal.ReadInt16(pBins, i * sizeof(short));
                    if (!seen.Add(binId)) continue;
                    string name = r2 > i
                        ? ReadFixedSlotWideString(pNames, i, 24, $"Khay {binId}")
                        : $"Khay {binId}";
                    if (!string.IsNullOrWhiteSpace(name))
                        list.Add(new PaperBinOptionDto(binId, name));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pBins);
                Marshal.FreeHGlobal(pNames);
            }
        }

        if (list.Count == 0)
            list.Add(new PaperBinOptionDto(7, "Tự động chọn khay (Auto)"));

        return list;
    }

    private static string ReadFixedSlotWideString(IntPtr basePtr, int slotIndex, int slotCharLen, string fallback)
    {
        var slotPtr = IntPtr.Add(basePtr, slotIndex * slotCharLen * sizeof(char));
        var raw = Marshal.PtrToStringUni(slotPtr, slotCharLen);
        if (string.IsNullOrEmpty(raw))
            return fallback;

        // DeviceCapabilitiesW writes a null-terminated WCHAR string inside a fixed-size slot (64 or 24 WCHARs);
        // characters after the FIRST '\0' may contain uninitialized driver stack/heap bytes!
        int nulIdx = raw.IndexOf('\0');
        var clean = (nulIdx >= 0 ? raw[..nulIdx] : raw).Trim();
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }

    private static string FormatPaperDisplayName(string cleanName, double wMm, double hMm)
    {
        // Drivers like Epson/Brother often include dimensions in the paper name itself (e.g. "A4 210 x 297 mm")
        if (cleanName.Contains("mm", StringComparison.OrdinalIgnoreCase) ||
            cleanName.Contains("cm", StringComparison.OrdinalIgnoreCase) ||
            cleanName.Contains(" in", StringComparison.OrdinalIgnoreCase) ||
            cleanName.Contains("inch", StringComparison.OrdinalIgnoreCase))
        {
            return cleanName;
        }

        return $"{cleanName} ({wMm:0.#} × {hMm:0.#} mm)";
    }

    private static List<PrintResolutionOptionDto> ReadSupportedResolutions(
        string printer,
        string port,
        int nativeDpiX = 300,
        int nativeDpiY = 300)
    {
        var list = new List<PrintResolutionOptionDto>();
        int count = DeviceCapabilitiesW(printer, port, DC_ENUMRESOLUTIONS, IntPtr.Zero, IntPtr.Zero);
        if (count > 0 && count <= 64)
        {
            var pRes = Marshal.AllocHGlobal(count * 2 * sizeof(int));
            try
            {
                int r = DeviceCapabilitiesW(printer, port, DC_ENUMRESOLUTIONS, pRes, IntPtr.Zero);
                var seen = new HashSet<(int, int)>();
                for (int i = 0; i < Math.Min(count, r); i++)
                {
                    int dx = Marshal.ReadInt32(pRes, i * 8);
                    int dy = Marshal.ReadInt32(pRes, i * 8 + 4);
                    if (dx >= 72 && dy >= 72 && seen.Add((dx, dy)))
                    {
                        string quality = ClassifyQualityTierLabelVi(dx, dy);
                        list.Add(new PrintResolutionOptionDto(dx, dy, $"{quality} ({dx} × {dy} DPI)"));
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(pRes);
            }
        }

        if (list.Count == 0)
        {
            // Proprietary ESC/P-R inkjet drivers (e.g. EPSON L1210 / L3250) return 0 for DC_ENUMRESOLUTIONS
            // and operate at their true native MicroPiezo GDI DPI (360 x 360 DPI), NOT 600 DPI!
            int safeX = nativeDpiX >= 72 ? nativeDpiX : 300;
            int safeY = nativeDpiY >= 72 ? nativeDpiY : 300;
            string tier = ClassifyQualityTierLabelVi(safeX, safeY);
            list.Add(new PrintResolutionOptionDto(safeX, safeY, $"{tier} ({safeX} × {safeY} DPI)"));
        }

        // Order so Normal/Standard ("Bình thường", 300..600 DPI) comes FIRST as default,
        // High quality (>600 DPI) comes second, and Economy/Draft ("Tiết kiệm / Nháp", <300 DPI) comes LAST (user opts in manually).
        return list
            .OrderBy(r => GetResolutionSortPriority(r.DpiX, r.DpiY))
            .ThenByDescending(r => r.DpiX <= 600 ? r.DpiY : -r.DpiX)
            .ThenByDescending(r => r.DpiX <= 600 ? r.DpiX : -r.DpiY)
            .ToList();
    }

    private static string ClassifyQualityTierLabelVi(int dpiX, int dpiY)
    {
        if (dpiX < 300 || dpiY < 180)
            return "Tiết kiệm / Nháp";
        if (dpiX > 600 || dpiY > 600)
            return "Chất lượng cao";
        return "Bình thường";
    }

    private static int GetResolutionSortPriority(int dpiX, int dpiY)
    {
        // 0 = Normal standard (300..600 DPI with Y >= 180, e.g. 600x600 Laser, 360x360 Inkjet, 360x180 LQ-310, 300x300)
        if (dpiX is >= 300 and <= 600 && dpiY is >= 180 and <= 600)
            return 0;
        // 1 = High quality (> 600 DPI, e.g. 720x720, 1200x1200)
        if (dpiX > 600 || dpiY > 600)
            return 1;
        // 2 = Economy / Draft (< 300 DPI or Y < 180, e.g. 120x72, 180x180, 150x150) — only chosen when user explicitly selects it!
        return 2;
    }

    private static PrintableAreaMmDto ReadPrintableAreaFromDc(IntPtr hdc)
    {
        int dpiX = Math.Max(72, GetDeviceCaps(hdc, LOGPIXELSX));
        int dpiY = Math.Max(72, GetDeviceCaps(hdc, LOGPIXELSY));
        int physW = GetDeviceCaps(hdc, PHYSICALWIDTH);
        int physH = GetDeviceCaps(hdc, PHYSICALHEIGHT);
        int offX = GetDeviceCaps(hdc, PHYSICALOFFSETX);
        int offY = GetDeviceCaps(hdc, PHYSICALOFFSETY);
        int horzRes = GetDeviceCaps(hdc, HORZRES);
        int vertRes = GetDeviceCaps(hdc, VERTRES);

        double PxToMmX(int px) => Math.Round(px * 25.4 / dpiX, 2);
        double PxToMmY(int px) => Math.Round(px * 25.4 / dpiY, 2);

        return new PrintableAreaMmDto(
            PxToMmX(physW),
            PxToMmY(physH),
            PxToMmX(offX),
            PxToMmY(offY),
            PxToMmX(horzRes),
            PxToMmY(vertRes));
    }

    public (PrinterHealthState State, string StatusVi, int QueueCount) QueryPrinterLiveHealth(string systemPrinterName)
    {
        if (!OpenPrinterW(systemPrinterName, out var hPrinter, IntPtr.Zero) || hPrinter == IntPtr.Zero)
            return (PrinterHealthState.Offline, "Không tìm thấy hoặc không mở được máy in", 0);

        try
        {
            GetPrinterW(hPrinter, 2, IntPtr.Zero, 0, out var needed);
            if (needed == 0)
                return (PrinterHealthState.Unknown, "Không xác định", 0);

            var buf = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!GetPrinterW(hPrinter, 2, buf, needed, out _))
                    return (PrinterHealthState.Unknown, "Không đọc được trạng thái", 0);

                var info = Marshal.PtrToStructure<PRINTER_INFO_2W>(buf);
                var (state, text) = MapPrinterHealth(info.Status, info.Attributes);
                return (state, text, (int)info.cJobs);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        finally
        {
            ClosePrinter(hPrinter);
        }
    }

    public async Task<PrintExecutionResult> ExecutePrintJobAsync(
        string systemPrinterName,
        string documentTitle,
        string pdfFilePath,
        PrintTicketDto ticket,
        Func<int, Task>? onWindowsJobStarted = null,
        string? overrideOutputFilePath = null,
        CancellationToken ct = default)
    {
        // Guard against loop into our own virtual printer
        if (string.Equals(systemPrinterName, BrandConstants.VirtualPrinterName, StringComparison.OrdinalIgnoreCase))
        {
            return new PrintExecutionResult(
                false, null, 0, null,
                "ERR_LOOP_BLOCKED",
                "Hệ thống đã chặn gửi lệnh in vào chính máy in ảo Phước Hào Smart Print để tránh vòng lặp vô tận.",
                "Vui lòng chọn máy in vật lý kết nối trên máy chủ.");
        }

        var (pdfValid, pdfErr) = Sha256Helper.ValidatePdfFile(pdfFilePath);
        if (!pdfValid)
        {
            return new PrintExecutionResult(false, null, 0, null, "ERR_INVALID_PDF", pdfErr, "Vui lòng thực hiện lệnh in lại từ ứng dụng gốc.");
        }

        PdfInspectionResult pdfInfo;
        try
        {
            pdfInfo = PdfDocumentService.InspectPdf(pdfFilePath);
        }
        catch (Exception ex)
        {
            return new PrintExecutionResult(false, null, 0, null, "ERR_PDFIUM_LOAD", ex.Message, "Tệp PDF bị hỏng, vui lòng in lại.");
        }

        var (rangeValid, rangeErr, selectedPageIndices) = PageRangeParser.Parse(
            ticket.PageRangeExpression,
            pdfInfo.PageCount,
            ticket.PageSubset);

        if (!rangeValid)
        {
            return new PrintExecutionResult(false, null, 0, null, "ERR_PAGE_RANGE", rangeErr, "Kiểm tra lại phạm vi trang (ví dụ: 1,3,5-7).");
        }

        return await Task.Run(async () =>
        {
            if (!OpenPrinterW(systemPrinterName, out var hPrinter, IntPtr.Zero) || hPrinter == IntPtr.Zero)
            {
                return new PrintExecutionResult(
                    false, null, 0, null,
                    "ERR_OPEN_PRINTER",
                    $"Không thể kết nối tới máy in '{systemPrinterName}' trên máy chủ.",
                    "Kiểm tra cáp USB máy in, nguồn điện và dịch vụ Windows Print Spooler.");
            }

            IntPtr pDevModeIn = IntPtr.Zero;
            IntPtr pDevModeOut = IntPtr.Zero;
            IntPtr hdc = IntPtr.Zero;
            int? windowsJobId = null;

            try
            {
                GetPrinterW(hPrinter, 2, IntPtr.Zero, 0, out var piNeeded);
                string portName = "";
                string driverName = "";
                if (piNeeded > 0)
                {
                    var piBuf = Marshal.AllocHGlobal((int)piNeeded);
                    try
                    {
                        if (GetPrinterW(hPrinter, 2, piBuf, piNeeded, out _))
                        {
                            var pi = Marshal.PtrToStructure<PRINTER_INFO_2W>(piBuf);
                            portName = pi.pPortName ?? "";
                            driverName = pi.pDriverName ?? "";
                            if (string.IsNullOrWhiteSpace(overrideOutputFilePath))
                            {
                                var (health, statusVi) = MapPrinterHealth(pi.Status, pi.Attributes);
                                if (health is PrinterHealthState.Offline or PrinterHealthState.PaperOut or PrinterHealthState.PaperJam or PrinterHealthState.DoorOpen)
                                {
                                    return new PrintExecutionResult(
                                        false, null, 0, null,
                                        $"ERR_PRINTER_{health.ToString().ToUpperInvariant()}",
                                        $"Máy in '{systemPrinterName}' hiện đang ở trạng thái: {statusVi}.",
                                        "Khắc phục trạng thái vật lý của máy in (nạp giấy / cắm lại cáp USB / bật nguồn) rồi nhấn 'Thử lại'.");
                                }
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(piBuf);
                    }
                }

                var caps = ReadPrinterCapabilities(systemPrinterName, portName);
                int dmSizeTotal = DocumentPropertiesW(IntPtr.Zero, hPrinter, systemPrinterName, IntPtr.Zero, IntPtr.Zero, 0);
                if (dmSizeTotal < 220)
                {
                    return new PrintExecutionResult(
                        false, null, 0, null,
                        "ERR_DEVMODE",
                        $"Driver của máy in '{systemPrinterName}' không trả về cấu trúc DEVMODE hợp lệ.",
                        "Cài đặt lại driver máy in chính hãng trên máy chủ.");
                }

                var zeroBytes = new byte[dmSizeTotal];
                pDevModeIn = Marshal.AllocHGlobal(dmSizeTotal);
                pDevModeOut = Marshal.AllocHGlobal(dmSizeTotal);
                Marshal.Copy(zeroBytes, 0, pDevModeIn, dmSizeTotal);
                Marshal.Copy(zeroBytes, 0, pDevModeOut, dmSizeTotal);

                if (DocumentPropertiesW(IntPtr.Zero, hPrinter, systemPrinterName, pDevModeIn, IntPtr.Zero, DM_OUT_BUFFER) < 0)
                {
                    return new PrintExecutionResult(false, null, 0, null, "ERR_DEVMODE_READ", "Không thể đọc cấu hình mặc định của driver máy in.", "Kiểm tra lại driver máy in.");
                }

                // Single-layer copy handling: either hardware DEVMODE copies OR software loop, NEVER both!
                int requestedCopies = Math.Clamp(ticket.Copies, 1, 999);
                bool useHardwareCopies = string.IsNullOrWhiteSpace(overrideOutputFilePath)
                                         && caps.MaxCopies >= requestedCopies
                                         && requestedCopies > 1;
                int softwareOuterLoops = useHardwareCopies ? 1 : requestedCopies;

                int maxCapDpiY = caps.Resolutions.Count > 0 ? caps.Resolutions.Max(r => r.DpiY) : 600;
                bool driverEnumeratesResolutions = DeviceCapabilitiesW(systemPrinterName, portName, DC_ENUMRESOLUTIONS, IntPtr.Zero, IntPtr.Zero) > 0;
                bool isDotMatrixHardware = PdfDocumentService.IsLikelyDotMatrixOrImpactPrinter(
                    $"{systemPrinterName} {driverName}",
                    caps.SupportsColor,
                    maxCapDpiY);
                DotMatrixInkDensityMode effectiveDensity = ticket.InkDensityMode != DotMatrixInkDensityMode.NormalOriginal
                    ? ticket.InkDensityMode
                    : (ticket.EnhanceDotMatrixCrispness || (!ticket.HasExplicitFitModeChoice && isDotMatrixHardware)
                        ? DotMatrixInkDensityMode.BoldClear
                        : DotMatrixInkDensityMode.NormalOriginal);
                bool enhanceCrispInk = effectiveDensity != DotMatrixInkDensityMode.NormalOriginal;

                ApplyTicketToDevMode(
                    hPrinter,
                    pDevModeIn,
                    ticket,
                    caps,
                    useHardwareCopies ? (short)requestedCopies : (short)1,
                    driverEnumeratesResolutions: driverEnumeratesResolutions,
                    forceExplicitDimensions: false,
                    isDotMatrixHardware: isDotMatrixHardware,
                    enhanceCrispInk: enhanceCrispInk);

                // Let the vendor printer driver validate and merge pDevModeIn -> pDevModeOut (non-aliased buffers preserve dmDriverExtra!)
                if (DocumentPropertiesW(IntPtr.Zero, hPrinter, systemPrinterName, pDevModeOut, pDevModeIn, DM_IN_BUFFER | DM_OUT_BUFFER) < 0)
                {
                    Marshal.Copy(zeroBytes, 0, pDevModeOut, dmSizeTotal);
                    DocumentPropertiesW(IntPtr.Zero, hPrinter, systemPrinterName, pDevModeOut, IntPtr.Zero, DM_OUT_BUFFER);
                }

                hdc = CreateDCW("WINSPOOL", systemPrinterName, null, pDevModeOut);
                if (hdc == IntPtr.Zero)
                {
                    int err = Marshal.GetLastWin32Error();
                    return new PrintExecutionResult(
                        false, null, 0, null,
                        $"ERR_CREATEDC_{err}",
                        $"Không thể khởi tạo ngữ cảnh in GDI cho máy in '{systemPrinterName}' (Mã lỗi Win32: {err}).",
                        "Kiểm tra xem driver máy in có hỗ trợ chạy trong dịch vụ nền hay không.");
                }

                var dcArea = ReadPrintableAreaFromDc(hdc);

                // Verify driver honored custom form height/width on dot-matrix / user-defined forms (e.g. Epson LQ-310 210 x 148.5 mm);
                // never force DMPAPER_USER (256) override onto proprietary inkjet/laser standard papers!
                short effectivePaperId = caps.PaperSizes.FirstOrDefault(p => p.PaperId == ticket.PaperId)?.PaperId ?? ticket.PaperId;
                double expectedDcW = ticket.Orientation == PageOrientationMode.Landscape ? ticket.OutputHeightMm : ticket.OutputWidthMm;
                double expectedDcH = ticket.Orientation == PageOrientationMode.Landscape ? ticket.OutputWidthMm : ticket.OutputHeightMm;
                if ((isDotMatrixHardware || effectivePaperId == 256) &&
                    expectedDcW >= 20 && expectedDcH >= 20 &&
                    (Math.Abs(dcArea.PhysicalHeightMm - expectedDcH) > 8.0 || Math.Abs(dcArea.PhysicalWidthMm - expectedDcW) > 8.0))
                {
                    DeleteDC(hdc);
                    hdc = IntPtr.Zero;
                    Marshal.Copy(zeroBytes, 0, pDevModeIn, dmSizeTotal);
                    DocumentPropertiesW(IntPtr.Zero, hPrinter, systemPrinterName, pDevModeIn, IntPtr.Zero, DM_OUT_BUFFER);
                    ApplyTicketToDevMode(
                        hPrinter,
                        pDevModeIn,
                        ticket,
                        caps,
                        useHardwareCopies ? (short)requestedCopies : (short)1,
                        driverEnumeratesResolutions: driverEnumeratesResolutions,
                        forceExplicitDimensions: true,
                        isDotMatrixHardware: isDotMatrixHardware,
                        enhanceCrispInk: enhanceCrispInk);
                    Marshal.Copy(zeroBytes, 0, pDevModeOut, dmSizeTotal);
                    if (DocumentPropertiesW(IntPtr.Zero, hPrinter, systemPrinterName, pDevModeOut, pDevModeIn, DM_IN_BUFFER | DM_OUT_BUFFER) < 0)
                    {
                        DocumentPropertiesW(IntPtr.Zero, hPrinter, systemPrinterName, pDevModeOut, IntPtr.Zero, DM_OUT_BUFFER);
                    }
                    hdc = CreateDCW("WINSPOOL", systemPrinterName, null, pDevModeOut);
                    if (hdc != IntPtr.Zero)
                    {
                        dcArea = ReadPrintableAreaFromDc(hdc);
                    }
                }

                int dpiX = Math.Clamp(GetDeviceCaps(hdc, LOGPIXELSX), 72, 720);
                int dpiY = Math.Clamp(GetDeviceCaps(hdc, LOGPIXELSY), 72, 720);
                int dcOffX = GetDeviceCaps(hdc, PHYSICALOFFSETX);
                int dcOffY = GetDeviceCaps(hdc, PHYSICALOFFSETY);
                int horzRes = Math.Max(1, GetDeviceCaps(hdc, HORZRES));
                int vertRes = Math.Max(1, GetDeviceCaps(hdc, VERTRES));
                int hwDpiX = Math.Max(72, GetDeviceCaps(hdc, LOGPIXELSX));
                int hwDpiY = Math.Max(72, GetDeviceCaps(hdc, LOGPIXELSY));

                _logger.Information(
                    "[PRINT-FORM] Printer='{Printer}', PaperId={PaperId}, BinId={BinId}, FitMode={FitMode}, EdgeMargin={EdgeMargin:0.#}mm, Density={Density}, EnumDpi={EnumDpi}, HwDpi=({DpiX}x{DpiY}), HorzVert=({Horz}x{Vert}), Requested=({ReqW:0.#}x{ReqH:0.#}mm, {Orient}), ActualHdc=({DcW:0.#}x{DcH:0.#}mm, Printable={PrW:0.#}x{PrH:0.#}mm)",
                    systemPrinterName, ticket.PaperId, ticket.BinId, ticket.FitMode, ticket.TargetEdgeMarginMm, effectiveDensity,
                    driverEnumeratesResolutions, hwDpiX, hwDpiY, horzRes, vertRes, expectedDcW, expectedDcH, ticket.Orientation,
                    dcArea.PhysicalWidthMm, dcArea.PhysicalHeightMm, dcArea.PrintableWidthMm, dcArea.PrintableHeightMm);

                var docInfo = new DOCINFOW
                {
                    cbSize = Marshal.SizeOf<DOCINFOW>(),
                    lpszDocName = string.IsNullOrWhiteSpace(documentTitle) ? "Phước Hào Smart Print Job" : documentTitle,
                    lpszOutput = string.IsNullOrWhiteSpace(overrideOutputFilePath) ? null : overrideOutputFilePath,
                    lpszDatatype = null,
                    fwType = 0
                };

                int startedJobId = StartDocW(hdc, ref docInfo);
                if (startedJobId <= 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    return new PrintExecutionResult(
                        false, null, 0, null,
                        $"ERR_STARTDOC_{err}",
                        $"Windows Spooler từ chối bắt đầu lệnh in (Mã lỗi Win32: {err}).",
                        "Kiểm tra dung lượng ổ cứng C: và dịch vụ Print Spooler trên máy chủ.");
                }

                windowsJobId = startedJobId;
                if (onWindowsJobStarted is not null)
                {
                    await onWindowsJobStarted(startedJobId);
                }

                // Build ordered render sequence respecting Collate when software loop is active
                var renderSequence = new List<int>();
                if (ticket.Collate || softwareOuterLoops == 1)
                {
                    for (int c = 0; c < softwareOuterLoops; c++)
                        renderSequence.AddRange(selectedPageIndices);
                }
                else
                {
                    foreach (var pageIdx in selectedPageIndices)
                    {
                        for (int c = 0; c < softwareOuterLoops; c++)
                            renderSequence.Add(pageIdx);
                    }
                }

                int renderedPages = 0;
                foreach (var pageIndex in renderSequence)
                {
                    if (ct.IsCancellationRequested)
                    {
                        AbortDoc(hdc);
                        return new PrintExecutionResult(false, windowsJobId, renderedPages, null, "ERR_CANCELLED", "Lệnh in đã bị hủy theo yêu cầu.", null);
                    }

                    double targetNativeW = ticket.OutputWidthMm > 10 ? ticket.OutputWidthMm : dcArea.PhysicalWidthMm;
                    double targetNativeH = ticket.OutputHeightMm > 10 ? ticket.OutputHeightMm : dcArea.PhysicalHeightMm;
                    double targetOrientedW = ticket.Orientation == PageOrientationMode.Landscape ? targetNativeH : targetNativeW;
                    double targetOrientedH = ticket.Orientation == PageOrientationMode.Landscape ? targetNativeW : targetNativeH;

                    bool cropFourMargins = ticket.FitMode is PageFitMode.TightEdgeToEdge or PageFitMode.StretchFillEdgeToEdge;
                    var (srcWMm, srcHMm, cropRegion) = PdfDocumentService.ResolveEffectivePageRegionMm(
                        pdfFilePath,
                        pageIndex,
                        targetOrientedW,
                        targetOrientedH,
                        ticket.TrimTrailingBlankArea,
                        cropAllFourWhiteMargins: cropFourMargins);

                    var placement = PageLayoutCalculator.ComputePlacement(
                        srcWMm,
                        srcHMm,
                        targetNativeW,
                        targetNativeH,
                        dcArea,
                        ticket.Orientation,
                        ticket.FitMode,
                        ticket.CustomScalePercent,
                        ticket.CenterOnPage,
                        ticket.AutoRotate,
                        ticket.TargetEdgeMarginMm);

                    // Convert mm placement on physical sheet into GDI Printable-Origin device pixels
                    int destX = (int)Math.Round(placement.DestLeftMm * hwDpiX / 25.4) - dcOffX;
                    int destY = (int)Math.Round(placement.DestTopMm * hwDpiY / 25.4) - dcOffY;
                    int destW = Math.Max(1, (int)Math.Round(placement.DestWidthMm * hwDpiX / 25.4));
                    int destH = Math.Max(1, (int)Math.Round(placement.DestHeightMm * hwDpiY / 25.4));

                    // Render crisp 1:1 device pixels up to 600 DPI (360x360 on Epson Inkjet, 360x180 on LQ-310, 600x600 on Laser)
                    int renderDpiX = Math.Min(dpiX, 600);
                    int renderDpiY = Math.Min(dpiY, 600);
                    double rawBmpW = placement.DestWidthMm * renderDpiX / 25.4;
                    double rawBmpH = placement.DestHeightMm * renderDpiY / 25.4;
                    double maxDim = Math.Max(rawBmpW, rawBmpH);
                    if (maxDim > 7020.0)
                    {
                        double clampScale = 7020.0 / maxDim;
                        rawBmpW *= clampScale;
                        rawBmpH *= clampScale;
                    }
                    int bmpW = Math.Clamp((int)Math.Round(rawBmpW), 64, 7020);
                    int bmpH = Math.Clamp((int)Math.Round(rawBmpH), 64, 7020);

                    var rendered = PdfDocumentService.RenderPageBgra(
                        pdfFilePath,
                        pageIndex,
                        bmpW,
                        bmpH,
                        rotate90Degrees: placement.RotateSource90Degrees,
                        forPrinting: true,
                        cropRegion: cropRegion,
                        enhanceDotMatrixCrispBlack: enhanceCrispInk,
                        reinforceVerticalLines360Dpi: enhanceCrispInk && renderDpiX >= 240,
                        inkDensityMode: effectiveDensity);

                    if (StartPage(hdc) <= 0)
                    {
                        AbortDoc(hdc);
                        return new PrintExecutionResult(false, windowsJobId, renderedPages, null, "ERR_STARTPAGE", "Lỗi GDI StartPage khi gửi trang xuống máy in.", "Thử khởi động lại dịch vụ Print Spooler.");
                    }

                    // Pre-clip strictly to [0 .. HORZRES] x [0 .. VERTRES] and transmit in 512-row horizontal DIB bands!
                    // Preserves 100% exact physical paper alignment of PhysicalSheetMatch while eliminating negative
                    // coordinates (-dcOffX, -dcOffY) and oversized monolithic EMF records that cause Epson ESC/P-R
                    // drivers (L1210 / L3250) to blink LED and drop the page raster without feeding paper.
                    if (!BlitClippedBitmapInBands(
                            hdc,
                            destX,
                            destY,
                            destW,
                            destH,
                            horzRes,
                            vertRes,
                            rendered.BgraPixels,
                            rendered.WidthPx,
                            rendered.HeightPx,
                            rendered.StrideBytes,
                            preserveBlankPageFeed: !isDotMatrixHardware))
                    {
                        AbortDoc(hdc);
                        return new PrintExecutionResult(false, windowsJobId, renderedPages, null, "ERR_STRETCHDIBITS", "Lỗi truyền dữ liệu hình ảnh trang xuống driver máy in.", "Kiểm tra tương thích driver máy in.");
                    }

                    if (EndPage(hdc) <= 0)
                    {
                        AbortDoc(hdc);
                        return new PrintExecutionResult(false, windowsJobId, renderedPages, null, "ERR_ENDPAGE", "Máy in báo lỗi khi kết thúc trang.", "Kiểm tra giấy và kết nối USB.");
                    }

                    renderedPages++;
                }

                if (EndDoc(hdc) <= 0)
                {
                    return new PrintExecutionResult(
                        false,
                        windowsJobId,
                        renderedPages,
                        null,
                        "ERR_ENDDOC",
                        "Không thể hoàn tất lệnh in tại tầng Spooler (EndDoc thất bại).",
                        "Kiểm tra trạng thái máy in trên máy chủ.");
                }

                var snap = QueryWindowsJob(systemPrinterName, startedJobId);
                int? actualReported = snap.FoundInSpooler && snap.PagesPrinted > 0 ? snap.PagesPrinted : null;

                _logger.Information(
                    "Đã xuất thành công lệnh in sang máy in '{Printer}' (WindowsJobId={WinJobId}, Pages={Pages}, Copies={Copies})",
                    systemPrinterName,
                    startedJobId,
                    renderedPages,
                    requestedCopies);

                return new PrintExecutionResult(true, windowsJobId, renderedPages, actualReported, null, null, null);
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Lỗi ngoại lệ trong Win32GdiPrintEngine cho máy in '{Printer}'.", systemPrinterName);
                if (hdc != IntPtr.Zero && windowsJobId.HasValue)
                {
                    try { AbortDoc(hdc); } catch { }
                }
                return new PrintExecutionResult(
                    false,
                    windowsJobId,
                    0,
                    null,
                    "ERR_ENGINE_EXCEPTION",
                    $"Lỗi xử lý in ấn: {ex.Message}",
                    "Kiểm tra báo cáo chẩn đoán hệ thống trên Server.");
            }
            finally
            {
                if (hdc != IntPtr.Zero) DeleteDC(hdc);
                if (pDevModeIn != IntPtr.Zero) Marshal.FreeHGlobal(pDevModeIn);
                if (pDevModeOut != IntPtr.Zero) Marshal.FreeHGlobal(pDevModeOut);
                ClosePrinter(hPrinter);
            }
        }, ct);
    }

    public static (
        int VisLeft,
        int VisTop,
        int VisWidth,
        int VisHeight,
        int SrcLeft,
        int SrcTop,
        int SrcWidth,
        int SrcHeight) ComputeSafePrintableClipRect(
            int destX,
            int destY,
            int destW,
            int destH,
            int horzRes,
            int vertRes,
            int bmpW,
            int bmpH)
    {
        if (destW <= 0 || destH <= 0 || horzRes <= 0 || vertRes <= 0 || bmpW <= 0 || bmpH <= 0)
            return (0, 0, 0, 0, 0, 0, 0, 0);

        int visLeft = Math.Max(0, destX);
        int visTop = Math.Max(0, destY);
        int visRight = Math.Min(horzRes, destX + destW);
        int visBottom = Math.Min(vertRes, destY + destH);

        int visW = visRight - visLeft;
        int visH = visBottom - visTop;
        if (visW <= 0 || visH <= 0)
            return (0, 0, 0, 0, 0, 0, 0, 0);

        int srcLeft = Math.Clamp((int)Math.Round((visLeft - destX) * (double)bmpW / destW), 0, bmpW - 1);
        int srcRight = Math.Clamp((int)Math.Round((visRight - destX) * (double)bmpW / destW), srcLeft + 1, bmpW);
        int srcTop = Math.Clamp((int)Math.Round((visTop - destY) * (double)bmpH / destH), 0, bmpH - 1);
        int srcBottom = Math.Clamp((int)Math.Round((visBottom - destY) * (double)bmpH / destH), srcTop + 1, bmpH);

        return (visLeft, visTop, visW, visH, srcLeft, srcTop, srcRight - srcLeft, srcBottom - srcTop);
    }

    public static bool IsBitmapRegionCompletelyBlankWhite(
        byte[] bgraPixels,
        int strideBytes,
        int left,
        int top,
        int width,
        int height)
    {
        if (width <= 0 || height <= 0 || strideBytes <= 0 || bgraPixels.Length == 0)
            return true;

        for (int y = 0; y < height; y++)
        {
            int rowOffset = ((top + y) * strideBytes) + (left * 4);
            for (int x = 0; x < width; x++)
            {
                int px = rowOffset + (x * 4);
                if (bgraPixels[px] < 253 || bgraPixels[px + 1] < 253 || bgraPixels[px + 2] < 253)
                    return false;
            }
        }

        return true;
    }

    public static void StampInvisibleBlankPageFeedAnchor(
        byte[] bgraPixels,
        int strideBytes,
        int left,
        int top,
        int width,
        int height)
    {
        if (width <= 0 || height <= 0 || strideBytes <= 0 || bgraPixels.Length == 0)
            return;

        int boxW = Math.Min(4, width);
        int boxH = Math.Min(4, height);
        int anchorX = left + Math.Min(8, Math.Max(0, width - boxW));
        int anchorY = top + Math.Min(8, Math.Max(0, height - boxH));

        // Microscopic 4x4 px (~0.28 mm at 360 DPI) ultra-pale warm-white anchor (RGB 236, 236, 216; >92.5% reflectance):
        // 100% invisible to the naked human eye on white paper, yet crosses the 8-bit Floyd-Steinberg halftone error
        // threshold (sum > 255) in BOTH Color (Yellow/CMY) and Monochrome (Grayscale) modes so Epson ESC/P-R drivers
        // (L1210 / L3250) running under Session 0 never swallow intentional blank test/separator pages!
        for (int dy = 0; dy < boxH; dy++)
        {
            int rowOffset = ((anchorY + dy) * strideBytes) + (anchorX * 4);
            for (int dx = 0; dx < boxW; dx++)
            {
                int px = rowOffset + (dx * 4);
                bgraPixels[px] = 216;     // Blue
                bgraPixels[px + 1] = 236; // Green
                bgraPixels[px + 2] = 236; // Red
                bgraPixels[px + 3] = 255; // Alpha
            }
        }
    }

    private static bool BlitClippedBitmapInBands(
        IntPtr hdc,
        int destX,
        int destY,
        int destW,
        int destH,
        int horzRes,
        int vertRes,
        byte[] bgraPixels,
        int bmpWidthPx,
        int bmpHeightPx,
        int strideBytes,
        bool preserveBlankPageFeed = false)
    {
        var clip = ComputeSafePrintableClipRect(
            destX,
            destY,
            destW,
            destH,
            horzRes,
            vertRes,
            bmpWidthPx,
            bmpHeightPx);

        if (clip.VisWidth <= 0 || clip.VisHeight <= 0 || clip.SrcWidth <= 0 || clip.SrcHeight <= 0)
            return true; // Blank margin-only region; page still succeeds cleanly

        if (preserveBlankPageFeed &&
            IsBitmapRegionCompletelyBlankWhite(bgraPixels, strideBytes, clip.SrcLeft, clip.SrcTop, clip.SrcWidth, clip.SrcHeight))
        {
            // Match Windows Print Share / GDI text behavior so intentional blank white pages always feed & eject cleanly
            TextOutW(hdc, 1, 1, " ", 1);
            StampInvisibleBlankPageFeedAnchor(bgraPixels, strideBytes, clip.SrcLeft, clip.SrcTop, clip.SrcWidth, clip.SrcHeight);
        }

        const int MaxBandSrcRows = 512;
        SetStretchBltMode(hdc, COLORONCOLOR);

        int rowBytes = clip.SrcWidth * 4;
        byte[] bandBuffer = new byte[rowBytes * Math.Min(MaxBandSrcRows, clip.SrcHeight)];

        for (int bandOffsetRows = 0; bandOffsetRows < clip.SrcHeight; bandOffsetRows += MaxBandSrcRows)
        {
            int bandRows = Math.Min(MaxBandSrcRows, clip.SrcHeight - bandOffsetRows);
            int bandDestY0 = clip.VisTop + (int)Math.Round(bandOffsetRows * (double)clip.VisHeight / clip.SrcHeight);
            int bandDestY1 = clip.VisTop + (int)Math.Round((bandOffsetRows + bandRows) * (double)clip.VisHeight / clip.SrcHeight);
            int bandDestH = bandDestY1 - bandDestY0;
            if (bandDestH <= 0)
                continue;

            for (int r = 0; r < bandRows; r++)
            {
                int srcByteOffset = ((clip.SrcTop + bandOffsetRows + r) * strideBytes) + (clip.SrcLeft * 4);
                Buffer.BlockCopy(bgraPixels, srcByteOffset, bandBuffer, r * rowBytes, rowBytes);
            }

            var bandBmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = clip.SrcWidth,
                    biHeight = -bandRows, // Top-down DIB of exact bandRows height
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0, // BI_RGB
                    biSizeImage = (uint)(rowBytes * bandRows)
                }
            };

            int scanLines = StretchDIBits(
                hdc,
                clip.VisLeft,
                bandDestY0,
                clip.VisWidth,
                bandDestH,
                0,
                0,
                clip.SrcWidth,
                bandRows,
                bandBuffer,
                ref bandBmi,
                DIB_RGB_COLORS,
                SRCCOPY);

            if (scanLines <= 0)
                return false;
        }

        return true;
    }

    private static bool IsRegisteredSpoolerForm(IntPtr hPrinter, string? formName)
    {
        if (hPrinter == IntPtr.Zero || string.IsNullOrWhiteSpace(formName))
            return false;

        EnumFormsW(hPrinter, 1, IntPtr.Zero, 0, out var needed, out _);
        if (needed == 0 || needed > 4 * 1024 * 1024)
            return false;

        var buf = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!EnumFormsW(hPrinter, 1, buf, needed, out _, out var returned))
                return false;

            int stride = Marshal.SizeOf<FORM_INFO_1W>();
            var target = formName.Trim();
            for (int i = 0; i < returned; i++)
            {
                var fi = Marshal.PtrToStructure<FORM_INFO_1W>(IntPtr.Add(buf, i * stride));
                if (!string.IsNullOrWhiteSpace(fi.pName) &&
                    string.Equals(fi.pName.Trim(), target, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static void ApplyTicketToDevMode(
        IntPtr hPrinter,
        IntPtr pDevMode,
        PrintTicketDto ticket,
        PrinterCapabilitiesDto caps,
        short hardwareCopies,
        bool driverEnumeratesResolutions = true,
        bool forceExplicitDimensions = false,
        bool isDotMatrixHardware = false,
        bool enhanceCrispInk = false)
    {
        uint fields = (uint)Marshal.ReadInt32(pDevMode, Offset_dmFields);

        // Orientation: 1 = DMORIENT_PORTRAIT, 2 = DMORIENT_LANDSCAPE
        Marshal.WriteInt16(pDevMode, Offset_dmOrientation, ticket.Orientation == PageOrientationMode.Landscape ? (short)2 : (short)1);
        fields |= DM_ORIENTATION;

        var matchedPaper = caps.PaperSizes.FirstOrDefault(p => p.PaperId == ticket.PaperId)
                           ?? caps.PaperSizes.FirstOrDefault(p =>
                               Math.Abs(p.WidthMm - ticket.OutputWidthMm) <= 1.5 &&
                               Math.Abs(p.HeightMm - ticket.OutputHeightMm) <= 1.5);

        short effectivePaperId = matchedPaper?.PaperId ?? ticket.PaperId;
        if (effectivePaperId > 0)
        {
            Marshal.WriteInt16(pDevMode, Offset_dmPaperSize, effectivePaperId);
            fields |= DM_PAPERSIZE;
        }

        // Only write dmFormName[32] + DM_FORMNAME when selecting a genuine registered Windows Print Spooler Form
        // (PaperId >= 119 && present in EnumFormsW, e.g. custom "A5 (IN KIM)" 210 x 148.5 mm on EPSON LQ-310).
        // Proprietary drivers like EPSON L1210 / L3250 return localized UI labels in DC_PAPERNAMES ("A4 210 x 297 mm",
        // "10 x 15 cm (4 x 6 in)") that are NOT Windows Spooler Forms; forcing DM_FORMNAME breaks EMF despooling!
        string? rawFormName = matchedPaper?.Name;
        bool useSpoolerFormName = effectivePaperId >= 119
                                  && !string.IsNullOrWhiteSpace(rawFormName)
                                  && rawFormName.Length <= 31
                                  && IsRegisteredSpoolerForm(hPrinter, rawFormName);
        if (useSpoolerFormName)
        {
            var formChars = new char[32];
            rawFormName!.CopyTo(0, formChars, 0, rawFormName.Length);
            Marshal.Copy(formChars, 0, IntPtr.Add(pDevMode, Offset_dmFormName), 32);
            fields |= DM_FORMNAME;
        }
        else
        {
            if (isDotMatrixHardware)
            {
                var emptyChars = new char[32];
                Marshal.Copy(emptyChars, 0, IntPtr.Add(pDevMode, Offset_dmFormName), 32);
            }
            fields &= ~DM_FORMNAME;
        }

        double formWMm = matchedPaper?.WidthMm ?? ticket.OutputWidthMm;
        double formHMm = matchedPaper?.HeightMm ?? ticket.OutputHeightMm;
        if (formWMm >= 20 && formHMm >= 20 &&
            (forceExplicitDimensions || effectivePaperId == 256 || (matchedPaper is null && isDotMatrixHardware)))
        {
            if (forceExplicitDimensions && caps.PaperSizes.Any(p => p.PaperId == 256))
            {
                Marshal.WriteInt16(pDevMode, Offset_dmPaperSize, 256); // DMPAPER_USER
                fields |= DM_PAPERSIZE;
            }
            short widthTenthsMm = (short)Math.Clamp((int)Math.Round(formWMm * 10.0), 200, 32000);
            short lengthTenthsMm = (short)Math.Clamp((int)Math.Round(formHMm * 10.0), 200, 32000);
            Marshal.WriteInt16(pDevMode, Offset_dmPaperWidth, widthTenthsMm);
            Marshal.WriteInt16(pDevMode, Offset_dmPaperLength, lengthTenthsMm);
            fields |= DM_PAPERWIDTH | DM_PAPERLENGTH;
        }
        else
        {
            fields &= ~(DM_PAPERWIDTH | DM_PAPERLENGTH);
        }

        // Always lock driver scale to 100% so scaling is never applied twice!
        Marshal.WriteInt16(pDevMode, Offset_dmScale, 100);
        fields |= DM_SCALE;

        Marshal.WriteInt16(pDevMode, Offset_dmCopies, hardwareCopies);
        fields |= DM_COPIES;

        if (caps.SupportsCollate)
        {
            Marshal.WriteInt16(pDevMode, Offset_dmCollate, ticket.Collate ? (short)1 : (short)0);
            fields |= DM_COLLATE;
        }

        if (caps.SupportsDuplex)
        {
            short dmDuplex = ticket.Duplex switch
            {
                DuplexMode.VerticalLongEdge => 2,
                DuplexMode.HorizontalShortEdge => 3,
                _ => 1
            };
            Marshal.WriteInt16(pDevMode, Offset_dmDuplex, dmDuplex);
            fields |= DM_DUPLEX;
        }
        else
        {
            fields &= ~DM_DUPLEX;
        }

        if (caps.SupportsColor)
        {
            Marshal.WriteInt16(pDevMode, Offset_dmColor, ticket.ColorMode == ColorOutputMode.Color ? (short)2 : (short)1);
            fields |= DM_COLOR;
        }
        else
        {
            fields &= ~DM_COLOR;
        }

        if (ticket.BinId > 0 && caps.PaperBins.Any(b => b.BinId == ticket.BinId))
        {
            Marshal.WriteInt16(pDevMode, Offset_dmDefaultSource, ticket.BinId);
            fields |= DM_DEFAULTSOURCE;
        }

        // Only write public DEVMODEW DPI fields when the driver genuinely enumerates public GDI resolutions
        // via DC_ENUMRESOLUTIONS (e.g. Unidrv EPSON LQ-310, Laser printers).
        // Proprietary ESC/P-R inkjet drivers (EPSON L1210 / L3250) return 0 for DC_ENUMRESOLUTIONS and manage
        // print quality privately inside dmDriverExtra at 360 DPI; forcing 600 DPI into dmPrintQuality /
        // dmYResolution corrupts their ESC/P-R header so the printer blinks its LED and drops the job!
        if (driverEnumeratesResolutions)
        {
            int reqDpiX = ticket.DpiX;
            int reqDpiY = ticket.DpiY;
            if (enhanceCrispInk && isDotMatrixHardware && reqDpiX < 240)
            {
                // Upgrade legacy Draft resolution (<240 horizontal DPI, e.g. 120x72 or 180x180) on 24-pin dot-matrix
                // to Letter Quality (e.g. 360x180 DPI) so pins strike at full horizontal density!
                var crispRes = SmartPrintMemoryService.SelectNormalDefaultResolution(caps.Resolutions);
                if (crispRes is not null && crispRes.DpiX >= 240)
                {
                    reqDpiX = crispRes.DpiX;
                    reqDpiY = crispRes.DpiY;
                }
            }

            var matchedRes = caps.Resolutions.FirstOrDefault(r => r.DpiX == reqDpiX && r.DpiY == reqDpiY)
                             ?? SmartPrintMemoryService.SelectNormalDefaultResolution(caps.Resolutions);
            if (matchedRes is not null && matchedRes.DpiX >= 72 && matchedRes.DpiY >= 72)
            {
                Marshal.WriteInt16(pDevMode, Offset_dmPrintQuality, (short)matchedRes.DpiX);
                Marshal.WriteInt16(pDevMode, Offset_dmYResolution, (short)matchedRes.DpiY);
                fields |= DM_PRINTQUALITY | DM_YRESOLUTION;
            }
        }

        Marshal.WriteInt32(pDevMode, Offset_dmFields, unchecked((int)fields));
    }

    public WindowsJobRuntimeSnapshot QueryWindowsJob(string systemPrinterName, int windowsJobId)
    {
        if (windowsJobId <= 0 || !OpenPrinterW(systemPrinterName, out var hPrinter, IntPtr.Zero) || hPrinter == IntPtr.Zero)
        {
            return new WindowsJobRuntimeSnapshot(false, 0, 0, 0, false, false, false, false, true, null);
        }

        try
        {
            GetJobW(hPrinter, (uint)windowsJobId, 1, IntPtr.Zero, 0, out var needed);
            if (needed == 0)
            {
                // Job has already left the Windows Print Spooler (normal completion once spooled & sent to port)
                return new WindowsJobRuntimeSnapshot(false, 0, 0, 0, false, false, false, false, true, null);
            }

            var buf = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!GetJobW(hPrinter, (uint)windowsJobId, 1, buf, needed, out _))
                    return new WindowsJobRuntimeSnapshot(false, 0, 0, 0, false, false, false, false, true, null);

                var ji = Marshal.PtrToStructure<JOB_INFO_1W>(buf);
                uint st = ji.Status;
                bool isPaperOut = (st & JOB_STATUS_PAPEROUT) != 0;
                bool isOffline = (st & JOB_STATUS_OFFLINE) != 0;
                bool isPaused = (st & JOB_STATUS_PAUSED) != 0;
                bool isErr = (st & (JOB_STATUS_ERROR | JOB_STATUS_USER_INTERVENTION)) != 0 || isPaperOut || isOffline;
                bool isComplete = (st & (JOB_STATUS_PRINTED | JOB_STATUS_COMPLETE | JOB_STATUS_DELETED)) != 0;

                string? errVi = isPaperOut ? "Máy in hết giấy."
                    : isOffline ? "Máy in mất kết nối (Offline)."
                    : isErr ? (string.IsNullOrWhiteSpace(ji.pStatus) ? "Máy in báo lỗi phần cứng/cần can thiệp." : ji.pStatus)
                    : null;

                return new WindowsJobRuntimeSnapshot(
                    true,
                    st,
                    (int)ji.TotalPages,
                    (int)ji.PagesPrinted,
                    isErr,
                    isPaperOut,
                    isOffline,
                    isPaused,
                    isComplete,
                    errVi);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        finally
        {
            ClosePrinter(hPrinter);
        }
    }

    public bool ControlWindowsJob(string systemPrinterName, int windowsJobId, uint jobControlCommand)
    {
        var adminDefaults = new PRINTER_DEFAULTSW { DesiredAccess = PRINTER_ACCESS_ADMINISTER | PRINTER_ACCESS_USE };
        if (!OpenPrinterWithDefaultsW(systemPrinterName, out var hPrinter, ref adminDefaults) || hPrinter == IntPtr.Zero)
        {
            var useDefaults = new PRINTER_DEFAULTSW { DesiredAccess = PRINTER_ACCESS_USE };
            if (!OpenPrinterWithDefaultsW(systemPrinterName, out hPrinter, ref useDefaults) || hPrinter == IntPtr.Zero)
            {
                if (!OpenPrinterW(systemPrinterName, out hPrinter, IntPtr.Zero) || hPrinter == IntPtr.Zero)
                    return false;
            }
        }

        try
        {
            bool ok = SetJobW(hPrinter, (uint)windowsJobId, 0, IntPtr.Zero, jobControlCommand);
            if (jobControlCommand == JOB_CONTROL_CANCEL)
            {
                // Also request JOB_CONTROL_DELETE so stuck/errored jobs are purged cleanly from Windows Spooler
                bool deleted = SetJobW(hPrinter, (uint)windowsJobId, 0, IntPtr.Zero, JOB_CONTROL_DELETE);
                ok = ok || deleted;
            }
            return ok;
        }
        finally
        {
            ClosePrinter(hPrinter);
        }
    }

    public bool PauseOrResumePrinterQueue(string systemPrinterName, bool pause)
    {
        var defaults = new PRINTER_DEFAULTSW { DesiredAccess = PRINTER_ACCESS_ADMINISTER };
        if (!OpenPrinterWithDefaultsW(systemPrinterName, out var hPrinter, ref defaults) || hPrinter == IntPtr.Zero)
            return false;

        try
        {
            return SetPrinterW(hPrinter, 0, IntPtr.Zero, pause ? PRINTER_CONTROL_PAUSE : PRINTER_CONTROL_RESUME);
        }
        finally
        {
            ClosePrinter(hPrinter);
        }
    }

    public Task<(bool Success, string MessageVi)> PrintTestPageAsync(
        string systemPrinterName,
        string? overrideOutputFilePath = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var hdc = CreateDCW("WINSPOOL", systemPrinterName, null, IntPtr.Zero);
            if (hdc == IntPtr.Zero)
                return (false, $"Không thể mở máy in '{systemPrinterName}'.");

            try
            {
                var doc = new DOCINFOW
                {
                    cbSize = Marshal.SizeOf<DOCINFOW>(),
                    lpszDocName = "Phước Hào Smart Print - Trang in thử",
                    lpszOutput = overrideOutputFilePath
                };

                int jid = StartDocW(hdc, ref doc);
                if (jid <= 0) return (false, "Không thể tạo lệnh in thử trên Windows Spooler.");

                StartPage(hdc);
                int dpiX = Math.Max(72, GetDeviceCaps(hdc, LOGPIXELSX));
                int dpiY = Math.Max(72, GetDeviceCaps(hdc, LOGPIXELSY));
                int x = dpiX / 2;
                int y = dpiY / 2;
                int lineStep = dpiY / 4;

                string[] lines =
                {
                    "CÔNG TY TNHH SX-TM PHƯỚC HÀO",
                    "TRANG IN THỬ HỆ THỐNG PHƯỚC HÀO SMART PRINT",
                    "------------------------------------------------------------",
                    $"Máy in kiểm tra : {systemPrinterName}",
                    $"Máy chủ         : {Environment.MachineName}",
                    $"Thời điểm in    : {DateTime.Now:dd/MM/yyyy HH:mm:ss}",
                    $"Độ phân giải    : {dpiX} x {dpiY} DPI",
                    "Kiểm tra Tiếng Việt: Cộng hòa Xã hội Chủ nghĩa Việt Nam - Độc lập - Tự do - Hạnh phúc.",
                    "Kết luận        : Kết nối điều khiển máy in vật lý hoạt động tốt!"
                };

                foreach (var line in lines)
                {
                    TextOutW(hdc, x, y, line, line.Length);
                    y += lineStep;
                }

                EndPage(hdc);
                EndDoc(hdc);
                return (true, $"Đã gửi trang in thử tới '{systemPrinterName}' (Windows Job #{jid}).");
            }
            finally
            {
                DeleteDC(hdc);
            }
        }, ct);
    }

    private static (PrinterHealthState State, string TextVi) MapPrinterHealth(uint status, uint attributes)
    {
        if ((attributes & PRINTER_ATTRIBUTE_WORK_OFFLINE) != 0 || (status & PRINTER_STATUS_OFFLINE) != 0 || (status & PRINTER_STATUS_NOT_AVAILABLE) != 0)
            return (PrinterHealthState.Offline, "Ngoại tuyến (Offline)");
        if ((status & PRINTER_STATUS_PAPER_OUT) != 0)
            return (PrinterHealthState.PaperOut, "Hết giấy");
        if ((status & PRINTER_STATUS_PAPER_JAM) != 0)
            return (PrinterHealthState.PaperJam, "Kẹt giấy");
        if ((status & PRINTER_STATUS_DOOR_OPEN) != 0)
            return (PrinterHealthState.DoorOpen, "Nắp máy đang mở");
        if ((status & PRINTER_STATUS_PAUSED) != 0)
            return (PrinterHealthState.Paused, "Tạm dừng");
        if ((status & (PRINTER_STATUS_ERROR | PRINTER_STATUS_NO_TONER)) != 0)
            return (PrinterHealthState.Error, "Lỗi phần cứng / hết mực");
        if ((status & PRINTER_STATUS_TONER_LOW) != 0)
            return (PrinterHealthState.TonerLow, "Sẵn sàng (Sắp hết mực)");
        if ((status & (PRINTER_STATUS_PRINTING | PRINTER_STATUS_BUSY)) != 0)
            return (PrinterHealthState.Busy, "Đang in");

        return (PrinterHealthState.Ready, "Sẵn sàng");
    }

    private static PrinterCapabilitiesDto BuildFallbackCapabilities() =>
        new(
            SupportsDuplex: false,
            SupportsColor: false,
            SupportsCollate: true,
            MaxCopies: 99,
            LandscapeRotationDegrees: 90,
            PaperSizes: new[]
            {
                new PaperSizeOptionDto(9, "A4", "A4 (210 × 297 mm)", 210, 297, true),
                new PaperSizeOptionDto(11, "A5", "A5 (148 × 210 mm)", 148, 210, false)
            },
            PaperBins: new[] { new PaperBinOptionDto(7, "Tự động") },
            Resolutions: new[] { new PrintResolutionOptionDto(300, 300, "Tiêu chuẩn (300 × 300 DPI)") },
            DefaultPaperId: 9,
            DefaultPrintableArea: new PrintableAreaMmDto(210, 297, 4.2, 4.2, 201.6, 288.6));

    public static string ComputePrinterId(string systemPrinterName)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(systemPrinterName.Trim().ToLowerInvariant()), hash);
        return "prt_" + Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }
}
