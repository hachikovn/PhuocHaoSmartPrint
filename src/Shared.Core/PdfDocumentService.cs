using System.Runtime.InteropServices;
using Shared.Contracts;

namespace Shared.Core;

public sealed record PdfInspectionResult(
    int PageCount,
    double FirstPageWidthMm,
    double FirstPageHeightMm,
    PageOrientationMode SourceOrientation);

public sealed record PdfCropRegionMm(
    double LeftMm,
    double TopMm,
    double WidthMm,
    double HeightMm);

public sealed record RenderedPdfBitmap(
    int WidthPx,
    int HeightPx,
    int StrideBytes,
    byte[] BgraPixels,
    double SourcePageWidthMm,
    double SourcePageHeightMm);

public static class PdfDocumentService
{
    private static readonly object PdfiumLock = new();
    private static bool _initialized;

    private const int FPDF_ANNOT = 0x01;
    private const int FPDF_LCD_TEXT = 0x02;
    private const int FPDF_PRINTING = 0x800;
    private const int FPDF_RENDER_NO_SMOOTHTEXT = 0x10000000;
    private const int FPDF_RENDER_NO_SMOOTHPATH = 0x20000000;

    private static void EnsureInitialized()
    {
        if (_initialized) return;
        NativePdfium.FPDF_InitLibrary();
        _initialized = true;
    }

    public static PdfInspectionResult InspectPdf(string pdfPath)
    {
        var fullPath = Path.GetFullPath(pdfPath);
        lock (PdfiumLock)
        {
            EnsureInitialized();
            var doc = LoadDocumentUtf8(fullPath);
            if (doc == IntPtr.Zero)
            {
                var err = NativePdfium.FPDF_GetLastError();
                throw new InvalidDataException($"Không thể mở tài liệu PDF bằng PDFium (Mã lỗi: {err}).");
            }

            try
            {
                int pageCount = NativePdfium.FPDF_GetPageCount(doc);
                if (pageCount <= 0)
                    throw new InvalidDataException("Tài liệu PDF không chứa trang nào.");

                if (NativePdfium.FPDF_GetPageSizeByIndex(doc, 0, out double widthPt, out double heightPt) == 0)
                {
                    widthPt = 595.28;
                    heightPt = 841.89;
                }

                double widthMm = PointsToMm(widthPt);
                double heightMm = PointsToMm(heightPt);
                var orientation = widthMm > heightMm * 1.02
                    ? PageOrientationMode.Landscape
                    : PageOrientationMode.Portrait;

                return new PdfInspectionResult(pageCount, Math.Round(widthMm, 2), Math.Round(heightMm, 2), orientation);
            }
            finally
            {
                NativePdfium.FPDF_CloseDocument(doc);
            }
        }
    }

    public static (double WidthMm, double HeightMm) GetPageSizeMm(string pdfPath, int pageIndexZeroBased)
    {
        var fullPath = Path.GetFullPath(pdfPath);
        lock (PdfiumLock)
        {
            EnsureInitialized();
            var doc = LoadDocumentUtf8(fullPath);
            if (doc == IntPtr.Zero)
                throw new InvalidDataException("Không thể đọc kích thước trang PDF.");

            try
            {
                if (NativePdfium.FPDF_GetPageSizeByIndex(doc, pageIndexZeroBased, out double widthPt, out double heightPt) == 0)
                {
                    widthPt = 595.28;
                    heightPt = 841.89;
                }
                return (PointsToMm(widthPt), PointsToMm(heightPt));
            }
            finally
            {
                NativePdfium.FPDF_CloseDocument(doc);
            }
        }
    }

    public static (double WidthMm, double HeightMm, PdfCropRegionMm? CropRegion) ResolveEffectivePageRegionMm(
        string pdfPath,
        int pageIndexZeroBased,
        double targetPaperWidthMm,
        double targetPaperHeightMm,
        bool trimTrailingBlankArea,
        bool cropAllFourWhiteMargins)
    {
        var (fullW, fullH) = GetPageSizeMm(pdfPath, pageIndexZeroBased);

        // 1. Tight Edge-to-Edge / Borderless mode: strip white margins on all 4 sides so content reaches the very edge!
        if (cropAllFourWhiteMargins)
        {
            var bbox = DetectContentBoundingBoxMm(pdfPath, pageIndexZeroBased, fullW, fullH, padMm: 0.15);
            if (bbox is not null && (bbox.WidthMm < fullW - 1.0 || bbox.HeightMm < fullH - 1.0))
            {
                return (bbox.WidthMm, bbox.HeightMm, bbox);
            }
        }

        // 2. Half-A4 / Dot-Matrix trailing blank-bottom trim (e.g. A4 210x297 with bottom half blank -> 210x148.5mm)
        if (trimTrailingBlankArea && fullH > targetPaperHeightMm + 12.0 && targetPaperHeightMm >= 30.0)
        {
            double contentBottomMm = DetectLowestNonWhiteContentMm(pdfPath, pageIndexZeroBased, fullW, fullH);
            if (contentBottomMm > 5.0 && contentBottomMm <= targetPaperHeightMm + 2.5)
            {
                double cropH = Math.Min(fullH, targetPaperHeightMm);
                return (fullW, cropH, new PdfCropRegionMm(0, 0, fullW, cropH));
            }
        }

        return (fullW, fullH, null);
    }

    public static (double WidthMm, double HeightMm, double? CroppedTopHeightMm) ResolveEffectivePageSizeMm(
        string pdfPath,
        int pageIndexZeroBased,
        double targetPaperWidthMm,
        double targetPaperHeightMm,
        bool trimTrailingBlankArea)
    {
        var (w, h, crop) = ResolveEffectivePageRegionMm(
            pdfPath, pageIndexZeroBased, targetPaperWidthMm, targetPaperHeightMm, trimTrailingBlankArea, cropAllFourWhiteMargins: false);
        return (w, h, crop?.HeightMm);
    }

    public static PdfCropRegionMm? DetectContentBoundingBoxMm(
        string pdfPath,
        int pageIndexZeroBased,
        double fullWidthMm,
        double fullHeightMm,
        double padMm = 0.15)
    {
        int scanW = Math.Clamp((int)Math.Round(fullWidthMm * 72.0 / 25.4), 120, 900);
        int scanH = Math.Clamp((int)Math.Round(fullHeightMm * 72.0 / 25.4), 120, 1200);
        var lowRes = RenderPageBgra(pdfPath, pageIndexZeroBased, scanW, scanH, rotate90Degrees: false, forPrinting: true);

        int stride = lowRes.StrideBytes;
        byte[] buf = lowRes.BgraPixels;

        bool IsInk(int x, int y)
        {
            int px = (y * stride) + (x * 4);
            return buf[px] < 242 || buf[px + 1] < 242 || buf[px + 2] < 242;
        }

        // Ignore isolated single-pixel dust specks near page edges so white margins are cropped cleanly right up to real content
        int minX = scanW, minY = scanH, maxX = -1, maxY = -1;
        for (int y = 0; y < scanH; y++)
        {
            for (int x = 0; x < scanW; x++)
            {
                if (!IsInk(x, y))
                    continue;

                bool hasNeighbor =
                    (x > 0 && IsInk(x - 1, y)) ||
                    (x + 1 < scanW && IsInk(x + 1, y)) ||
                    (y > 0 && IsInk(x, y - 1)) ||
                    (y + 1 < scanH && IsInk(x, y + 1)) ||
                    (x > 0 && y > 0 && IsInk(x - 1, y - 1)) ||
                    (x + 1 < scanW && y + 1 < scanH && IsInk(x + 1, y + 1));

                if (!hasNeighbor)
                    continue;

                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < minX || maxY < minY)
            return null;

        double leftMm = Math.Max(0.0, (minX * fullWidthMm / scanW) - padMm);
        double topMm = Math.Max(0.0, (minY * fullHeightMm / scanH) - padMm);
        double rightMm = Math.Min(fullWidthMm, ((maxX + 1) * fullWidthMm / scanW) + padMm);
        double bottomMm = Math.Min(fullHeightMm, ((maxY + 1) * fullHeightMm / scanH) + padMm);

        double wMm = rightMm - leftMm;
        double hMm = bottomMm - topMm;
        if (wMm < 15.0 || hMm < 15.0)
            return null;

        return new PdfCropRegionMm(leftMm, topMm, wMm, hMm);
    }

    public static double DetectLowestNonWhiteContentMm(
        string pdfPath,
        int pageIndexZeroBased,
        double fullWidthMm,
        double fullHeightMm)
    {
        int scanW = Math.Clamp((int)Math.Round(fullWidthMm * 72.0 / 25.4), 120, 900);
        int scanH = Math.Clamp((int)Math.Round(fullHeightMm * 72.0 / 25.4), 120, 1200);
        var lowRes = RenderPageBgra(pdfPath, pageIndexZeroBased, scanW, scanH, rotate90Degrees: false, forPrinting: true);

        int stride = lowRes.StrideBytes;
        byte[] buf = lowRes.BgraPixels;

        for (int y = scanH - 1; y >= 0; y--)
        {
            int rowOffset = y * stride;
            for (int x = 0; x < scanW; x++)
            {
                int px = rowOffset + (x * 4);
                byte b = buf[px];
                byte g = buf[px + 1];
                byte r = buf[px + 2];
                if (b < 246 || g < 246 || r < 246)
                {
                    return ((y + 1) * fullHeightMm / scanH) + 2.0;
                }
            }
        }

        return fullHeightMm;
    }

    public static RenderedPdfBitmap RenderPageBgra(
        string pdfPath,
        int pageIndexZeroBased,
        int targetWidthPx,
        int targetHeightPx,
        bool rotate90Degrees = false,
        bool forPrinting = false,
        double? cropTopHeightMm = null,
        PdfCropRegionMm? cropRegion = null,
        bool enhanceDotMatrixCrispBlack = false,
        bool reinforceVerticalLines360Dpi = false,
        DotMatrixInkDensityMode inkDensityMode = DotMatrixInkDensityMode.NormalOriginal)
    {
        var effectiveDensity = inkDensityMode != DotMatrixInkDensityMode.NormalOriginal
            ? inkDensityMode
            : (enhanceDotMatrixCrispBlack ? DotMatrixInkDensityMode.BoldClear : DotMatrixInkDensityMode.NormalOriginal);
        targetWidthPx = Math.Clamp(targetWidthPx, 32, 7200);
        targetHeightPx = Math.Clamp(targetHeightPx, 32, 7200);
        var fullPath = Path.GetFullPath(pdfPath);

        lock (PdfiumLock)
        {
            EnsureInitialized();
            var doc = LoadDocumentUtf8(fullPath);
            if (doc == IntPtr.Zero)
                throw new InvalidDataException("Không thể tải tài liệu PDF để hiển thị/in.");

            try
            {
                int count = NativePdfium.FPDF_GetPageCount(doc);
                if (pageIndexZeroBased < 0 || pageIndexZeroBased >= count)
                    throw new ArgumentOutOfRangeException(nameof(pageIndexZeroBased));

                var page = NativePdfium.FPDF_LoadPage(doc, pageIndexZeroBased);
                if (page == IntPtr.Zero)
                    throw new InvalidDataException($"Không thể đọc trang số {pageIndexZeroBased + 1} của tài liệu.");

                try
                {
                    double wPt = NativePdfium.FPDF_GetPageWidth(page);
                    double hPt = NativePdfium.FPDF_GetPageHeight(page);
                    double fullWidthMm = PointsToMm(wPt);
                    double fullHeightMm = PointsToMm(hPt);

                    var effectiveCrop = cropRegion;
                    if (effectiveCrop is null && cropTopHeightMm.HasValue &&
                        cropTopHeightMm.Value > 10.0 && cropTopHeightMm.Value < fullHeightMm - 1.0)
                    {
                        effectiveCrop = new PdfCropRegionMm(0, 0, fullWidthMm, cropTopHeightMm.Value);
                    }

                    // If both 90-degree rotation and sub-region crop are active, render unrotated crop first then transpose 90° CW
                    bool postRotateAfterCrop = rotate90Degrees && effectiveCrop is not null;
                    int bmpW = postRotateAfterCrop ? targetHeightPx : targetWidthPx;
                    int bmpH = postRotateAfterCrop ? targetWidthPx : targetHeightPx;

                    var bitmap = NativePdfium.FPDFBitmap_Create(bmpW, bmpH, 0);
                    if (bitmap == IntPtr.Zero)
                        throw new OutOfMemoryException("Không đủ bộ nhớ để kết xuất trang in.");

                    try
                    {
                        NativePdfium.FPDFBitmap_FillRect(bitmap, 0, 0, bmpW, bmpH, 0xFFFFFFFF);

                        int rotationFlag = (!postRotateAfterCrop && rotate90Degrees) ? 1 : 0;
                        int flags = FPDF_ANNOT | (forPrinting ? FPDF_PRINTING : FPDF_LCD_TEXT);
                        if (effectiveDensity != DotMatrixInkDensityMode.NormalOriginal)
                        {
                            flags |= FPDF_RENDER_NO_SMOOTHTEXT | FPDF_RENDER_NO_SMOOTHPATH;
                        }

                        int startX = 0, startY = 0, renderSizeX = bmpW, renderSizeY = bmpH;
                        if (effectiveCrop is not null && effectiveCrop.WidthMm > 5.0 && effectiveCrop.HeightMm > 5.0)
                        {
                            double pxPerMmX = bmpW / effectiveCrop.WidthMm;
                            double pxPerMmY = bmpH / effectiveCrop.HeightMm;
                            renderSizeX = Math.Max(bmpW, (int)Math.Round(fullWidthMm * pxPerMmX));
                            renderSizeY = Math.Max(bmpH, (int)Math.Round(fullHeightMm * pxPerMmY));
                            startX = -(int)Math.Round(effectiveCrop.LeftMm * pxPerMmX);
                            startY = -(int)Math.Round(effectiveCrop.TopMm * pxPerMmY);
                        }

                        NativePdfium.FPDF_RenderPageBitmap(bitmap, page, startX, startY, renderSizeX, renderSizeY, rotationFlag, flags);

                        int stride = NativePdfium.FPDFBitmap_GetStride(bitmap);
                        IntPtr scan0 = NativePdfium.FPDFBitmap_GetBuffer(bitmap);
                        byte[] pixels = new byte[stride * bmpH];
                        Marshal.Copy(scan0, pixels, 0, pixels.Length);

                        int finalW = bmpW;
                        int finalH = bmpH;
                        int finalStride = stride;

                        if (postRotateAfterCrop)
                        {
                            (pixels, finalW, finalH, finalStride) = RotateBgra90Clockwise(pixels, bmpW, bmpH, stride);
                        }

                        if (effectiveDensity != DotMatrixInkDensityMode.NormalOriginal)
                        {
                            ApplyDotMatrixDensityEnhancement(
                                pixels,
                                finalW,
                                finalH,
                                finalStride,
                                effectiveDensity,
                                highDpiHorizontal: reinforceVerticalLines360Dpi || finalW >= 1800);
                        }

                        return new RenderedPdfBitmap(
                            finalW,
                            finalH,
                            finalStride,
                            pixels,
                            fullWidthMm,
                            fullHeightMm);
                    }
                    finally
                    {
                        NativePdfium.FPDFBitmap_Destroy(bitmap);
                    }
                }
                finally
                {
                    NativePdfium.FPDF_ClosePage(page);
                }
            }
            finally
            {
                NativePdfium.FPDF_CloseDocument(doc);
            }
        }
    }

    /// <summary>
    /// Eliminates anti-aliased gray pixels so 24-pin impact dot-matrix drivers (e.g. Epson LQ-310 ESC/P2)
    /// NEVER apply checkerboard halftone dithering, and applies multi-level counter-safe 2D stroke boldening.
    /// </summary>
    public static void ApplyDotMatrixCrispInkEnhancement(
        byte[] bgraPixels,
        int widthPx,
        int heightPx,
        int strideBytes,
        bool reinforceHorizontal1PxStrokes = true)
    {
        ApplyDotMatrixDensityEnhancement(
            bgraPixels,
            widthPx,
            heightPx,
            strideBytes,
            reinforceHorizontal1PxStrokes ? DotMatrixInkDensityMode.CrispBlack : DotMatrixInkDensityMode.CrispBlack,
            highDpiHorizontal: reinforceHorizontal1PxStrokes);
    }

    public static void ApplyDotMatrixDensityEnhancement(
        byte[] bgraPixels,
        int widthPx,
        int heightPx,
        int strideBytes,
        DotMatrixInkDensityMode mode,
        bool highDpiHorizontal = true)
    {
        if (mode == DotMatrixInkDensityMode.NormalOriginal || widthPx <= 0 || heightPx <= 0)
            return;

        int inkLuminanceThreshold = mode switch
        {
            DotMatrixInkDensityMode.ExtraBoldRibbon => 238,
            DotMatrixInkDensityMode.BoldClear => 225,
            _ => 212
        };

        // Pass 1: Build crisp 1-bit ink mask (1 = pure black ink, 0 = pure white paper)
        byte[] mask = new byte[widthPx * heightPx];
        for (int y = 0; y < heightPx; y++)
        {
            int row = y * strideBytes;
            int mRow = y * widthPx;
            for (int x = 0; x < widthPx; x++)
            {
                int i = row + (x * 4);
                int lum = (29 * bgraPixels[i] + 150 * bgraPixels[i + 1] + 77 * bgraPixels[i + 2]) >> 8;
                mask[mRow + x] = lum <= inkLuminanceThreshold ? (byte)1 : (byte)0;
            }
        }

        byte[] outMask = (byte[])mask.Clone();

        // Pass 2: Counter-safe Horizontal Boldening (X-axis)
        int maxRunX = mode switch
        {
            DotMatrixInkDensityMode.ExtraBoldRibbon => highDpiHorizontal ? 5 : 3,
            DotMatrixInkDensityMode.BoldClear => highDpiHorizontal ? 3 : 2,
            _ => highDpiHorizontal ? 1 : 0
        };

        if (maxRunX > 0 && widthPx > 4)
        {
            for (int y = 0; y < heightPx; y++)
            {
                int mRow = y * widthPx;
                for (int x = 1; x < widthPx - 1; x++)
                {
                    // Right edge of a thin vertical stem/border: mask[x-1]==1, mask[x]==0, mask[x+1]==0 (keeps >=1px white gap!)
                    if (mask[mRow + x] == 0 && mask[mRow + x - 1] == 1 && mask[mRow + x + 1] == 0)
                    {
                        int runLeft = 0;
                        for (int k = x - 1; k >= 0 && runLeft <= maxRunX; k--)
                        {
                            if (mask[mRow + k] == 1) runLeft++;
                            else break;
                        }

                        if (runLeft >= 1 && runLeft <= maxRunX)
                        {
                            outMask[mRow + x] = 1;
                        }
                    }

                    // ExtraBoldRibbon at high horizontal DPI also thickens +1px on the left edge when there is >=3px white space
                    if (mode == DotMatrixInkDensityMode.ExtraBoldRibbon &&
                        highDpiHorizontal &&
                        x >= 2 &&
                        mask[mRow + x] == 0 &&
                        mask[mRow + x + 1] == 1 &&
                        mask[mRow + x - 1] == 0 &&
                        mask[mRow + x - 2] == 0)
                    {
                        int runRight = 0;
                        for (int k = x + 1; k < widthPx && runRight <= 3; k++)
                        {
                            if (mask[mRow + k] == 1) runRight++;
                            else break;
                        }

                        if (runRight is >= 1 and <= 3)
                        {
                            outMask[mRow + x] = 1;
                        }
                    }
                }
            }
        }

        // Pass 3: Counter-safe Vertical Boldening (Y-axis — makes horizontal strokes & table borders fire 2-3 adjacent steel pins!)
        if (mode is DotMatrixInkDensityMode.BoldClear or DotMatrixInkDensityMode.ExtraBoldRibbon && heightPx > 4)
        {
            int maxRunY = mode == DotMatrixInkDensityMode.ExtraBoldRibbon ? 2 : 1;
            byte[] snapAfterX = (byte[])outMask.Clone();

            for (int y = 1; y < heightPx - 1; y++)
            {
                int prevRow = (y - 1) * widthPx;
                int curRow = y * widthPx;
                int nextRow = (y + 1) * widthPx;

                for (int x = 0; x < widthPx; x++)
                {
                    if (snapAfterX[curRow + x] == 0 &&
                        snapAfterX[prevRow + x] == 1 &&
                        snapAfterX[nextRow + x] == 0)
                    {
                        int runUp = 0;
                        for (int ky = y - 1; ky >= 0 && runUp <= maxRunY; ky--)
                        {
                            if (snapAfterX[(ky * widthPx) + x] == 1) runUp++;
                            else break;
                        }

                        if (runUp >= 1 && runUp <= maxRunY)
                        {
                            outMask[curRow + x] = 1;
                        }
                    }
                }
            }
        }

        // Pass 4: Commit pure solid #000000 black / #FFFFFF white pixels
        for (int y = 0; y < heightPx; y++)
        {
            int row = y * strideBytes;
            int mRow = y * widthPx;
            for (int x = 0; x < widthPx; x++)
            {
                int i = row + (x * 4);
                byte v = outMask[mRow + x] == 1 ? (byte)0 : (byte)255;
                bgraPixels[i] = v;
                bgraPixels[i + 1] = v;
                bgraPixels[i + 2] = v;
                bgraPixels[i + 3] = 255;
            }
        }
    }

    public static bool IsLikelyDotMatrixOrImpactPrinter(string? printerOrDriverName, bool supportsColor, int maxDpiY = 600)
    {
        if (!string.IsNullOrWhiteSpace(printerOrDriverName))
        {
            string[] markers =
            {
                "LQ-", "LQ ", "LQ310", "LQ300", "LQ2190", "LQ590", "LQ680",
                "LX-", "LX ", "LX310", "LX300",
                "FX-", "DFX-", "PLQ-", "DLQ-",
                "ESC/P", "Dot Matrix", "9-Pin", "24-Pin",
                "MICROLINE", "OKI ML", "Tally"
            };
            foreach (var m in markers)
            {
                if (printerOrDriverName.Contains(m, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return !supportsColor && maxDpiY > 0 && maxDpiY <= 180;
    }

    private static (byte[] Pixels, int Width, int Height, int Stride) RotateBgra90Clockwise(byte[] src, int srcW, int srcH, int srcStride)
    {
        int dstW = srcH;
        int dstH = srcW;
        int dstStride = dstW * 4;
        byte[] dst = new byte[dstStride * dstH];

        for (int y = 0; y < srcH; y++)
        {
            int srcRow = y * srcStride;
            int dstX = srcH - 1 - y;
            for (int x = 0; x < srcW; x++)
            {
                int sIdx = srcRow + (x * 4);
                int dIdx = (x * dstStride) + (dstX * 4);
                dst[dIdx] = src[sIdx];
                dst[dIdx + 1] = src[sIdx + 1];
                dst[dIdx + 2] = src[sIdx + 2];
                dst[dIdx + 3] = src[sIdx + 3];
            }
        }

        return (dst, dstW, dstH, dstStride);
    }

    private static IntPtr LoadDocumentUtf8(string fullPath)
    {
        // FPDF_LoadDocument expects UTF-8 file path in Chromium PDFium on Windows!
        var utf8Bytes = System.Text.Encoding.UTF8.GetBytes(fullPath + "\0");
        return NativePdfium.FPDF_LoadDocument(utf8Bytes, null);
    }

    private static double PointsToMm(double points) => points * 25.4 / 72.0;

    private static class NativePdfium
    {
        private const string DllName = "pdfium";

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void FPDF_InitLibrary();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint FPDF_GetLastError();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr FPDF_LoadDocument([In] byte[] file_path, string? password);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void FPDF_CloseDocument(IntPtr document);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int FPDF_GetPageCount(IntPtr document);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int FPDF_GetPageSizeByIndex(IntPtr document, int page_index, out double width, out double height);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr FPDF_LoadPage(IntPtr document, int page_index);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void FPDF_ClosePage(IntPtr page);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern double FPDF_GetPageWidth(IntPtr page);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern double FPDF_GetPageHeight(IntPtr page);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int FPDFBitmap_GetStride(IntPtr bitmap);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void FPDFBitmap_Destroy(IntPtr bitmap);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void FPDF_RenderPageBitmap(
            IntPtr bitmap,
            IntPtr page,
            int start_x,
            int start_y,
            int size_x,
            int size_y,
            int rotate,
            int flags);
    }
}
