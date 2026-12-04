using System.Runtime.InteropServices;
using Shared.Contracts;

namespace Shared.Core;

public sealed record PdfInspectionResult(
    int PageCount,
    double FirstPageWidthMm,
    double FirstPageHeightMm,
    PageOrientationMode SourceOrientation);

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

    public static RenderedPdfBitmap RenderPageBgra(
        string pdfPath,
        int pageIndexZeroBased,
        int targetWidthPx,
        int targetHeightPx,
        bool rotate90Degrees = false,
        bool forPrinting = false)
    {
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

                    var bitmap = NativePdfium.FPDFBitmap_Create(targetWidthPx, targetHeightPx, 0);
                    if (bitmap == IntPtr.Zero)
                        throw new OutOfMemoryException("Không đủ bộ nhớ để kết xuất trang in.");

                    try
                    {
                        NativePdfium.FPDFBitmap_FillRect(bitmap, 0, 0, targetWidthPx, targetHeightPx, 0xFFFFFFFF);

                        int rotationFlag = rotate90Degrees ? 1 : 0;
                        int flags = FPDF_ANNOT | (forPrinting ? FPDF_PRINTING : FPDF_LCD_TEXT);

                        NativePdfium.FPDF_RenderPageBitmap(bitmap, page, 0, 0, targetWidthPx, targetHeightPx, rotationFlag, flags);

                        int stride = NativePdfium.FPDFBitmap_GetStride(bitmap);
                        IntPtr scan0 = NativePdfium.FPDFBitmap_GetBuffer(bitmap);
                        byte[] pixels = new byte[stride * targetHeightPx];
                        Marshal.Copy(scan0, pixels, 0, pixels.Length);

                        return new RenderedPdfBitmap(
                            targetWidthPx,
                            targetHeightPx,
                            stride,
                            pixels,
                            PointsToMm(wPt),
                            PointsToMm(hPt));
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
