using System.Runtime.InteropServices;

namespace Server.PrintEngine;

internal static class Win32PrintingNative
{
    public const uint PRINTER_ENUM_LOCAL = 0x00000002;
    public const uint PRINTER_ENUM_CONNECTIONS = 0x00000004;

    public const uint PRINTER_STATUS_PAUSED = 0x00000001;
    public const uint PRINTER_STATUS_ERROR = 0x00000002;
    public const uint PRINTER_STATUS_PAPER_JAM = 0x00000008;
    public const uint PRINTER_STATUS_PAPER_OUT = 0x00000010;
    public const uint PRINTER_STATUS_OFFLINE = 0x00000080;
    public const uint PRINTER_STATUS_PRINTING = 0x00000400;
    public const uint PRINTER_STATUS_BUSY = 0x00000200;
    public const uint PRINTER_STATUS_NOT_AVAILABLE = 0x00001000;
    public const uint PRINTER_STATUS_TONER_LOW = 0x00020000;
    public const uint PRINTER_STATUS_NO_TONER = 0x00040000;
    public const uint PRINTER_STATUS_DOOR_OPEN = 0x00400000;

    public const uint PRINTER_ATTRIBUTE_WORK_OFFLINE = 0x00000400;

    public const uint JOB_STATUS_PAUSED = 0x00000001;
    public const uint JOB_STATUS_ERROR = 0x00000002;
    public const uint JOB_STATUS_DELETING = 0x00000004;
    public const uint JOB_STATUS_SPOOLING = 0x00000008;
    public const uint JOB_STATUS_PRINTING = 0x00000010;
    public const uint JOB_STATUS_OFFLINE = 0x00000020;
    public const uint JOB_STATUS_PAPEROUT = 0x00000040;
    public const uint JOB_STATUS_PRINTED = 0x00000080;
    public const uint JOB_STATUS_DELETED = 0x00000100;
    public const uint JOB_STATUS_USER_INTERVENTION = 0x00000400;
    public const uint JOB_STATUS_COMPLETE = 0x00001000;

    public const uint JOB_CONTROL_PAUSE = 1;
    public const uint JOB_CONTROL_RESUME = 2;
    public const uint JOB_CONTROL_CANCEL = 3;
    public const uint JOB_CONTROL_DELETE = 5;

    public const uint PRINTER_CONTROL_PAUSE = 1;
    public const uint PRINTER_CONTROL_RESUME = 2;

    public const int PRINTER_ACCESS_ADMINISTER = 0x00000004;
    public const int PRINTER_ACCESS_USE = 0x00000008;

    public const int DM_OUT_BUFFER = 2;
    public const int DM_IN_BUFFER = 8;

    public const uint DM_ORIENTATION = 0x00000001;
    public const uint DM_PAPERSIZE = 0x00000002;
    public const uint DM_PAPERLENGTH = 0x00000004;
    public const uint DM_PAPERWIDTH = 0x00000008;
    public const uint DM_SCALE = 0x00000010;
    public const uint DM_COPIES = 0x00000100;
    public const uint DM_DEFAULTSOURCE = 0x00000200;
    public const uint DM_PRINTQUALITY = 0x00000400;
    public const uint DM_COLOR = 0x00000800;
    public const uint DM_DUPLEX = 0x00001000;
    public const uint DM_YRESOLUTION = 0x00002000;
    public const uint DM_COLLATE = 0x00008000;
    public const uint DM_FORMNAME = 0x00010000;

    public const ushort DC_PAPERS = 2;
    public const ushort DC_PAPERSIZE = 3;
    public const ushort DC_BINS = 6;
    public const ushort DC_DUPLEX = 7;
    public const ushort DC_SIZE = 8;
    public const ushort DC_EXTRA = 9;
    public const ushort DC_COPIES = 18;
    public const ushort DC_BINNAMES = 12;
    public const ushort DC_ENUMRESOLUTIONS = 13;
    public const ushort DC_PAPERNAMES = 16;
    public const ushort DC_ORIENTATION = 17;
    public const ushort DC_COLLATE = 22;
    public const ushort DC_COLORDEVICE = 32;

    public const int HORZRES = 8;
    public const int VERTRES = 10;
    public const int LOGPIXELSX = 88;
    public const int LOGPIXELSY = 90;
    public const int PHYSICALWIDTH = 110;
    public const int PHYSICALHEIGHT = 111;
    public const int PHYSICALOFFSETX = 112;
    public const int PHYSICALOFFSETY = 113;

    public const uint SRCCOPY = 0x00CC0020;
    public const uint DIB_RGB_COLORS = 0;
    public const int COLORONCOLOR = 3;

    // Exact byte offsets inside Unicode DEVMODEW (220 bytes base)
    public const int Offset_dmSize = 68;          // ushort
    public const int Offset_dmDriverExtra = 70;   // ushort
    public const int Offset_dmFields = 72;        // uint
    public const int Offset_dmOrientation = 76;   // short (1=Portrait, 2=Landscape)
    public const int Offset_dmPaperSize = 78;     // short
    public const int Offset_dmPaperLength = 80;   // short (0.1 mm units)
    public const int Offset_dmPaperWidth = 82;    // short (0.1 mm units)
    public const int Offset_dmScale = 84;         // short
    public const int Offset_dmCopies = 86;        // short
    public const int Offset_dmDefaultSource = 88; // short
    public const int Offset_dmPrintQuality = 90;  // short (DPI X)
    public const int Offset_dmColor = 92;         // short (1=Monochrome, 2=Color)
    public const int Offset_dmDuplex = 94;        // short (1=Simplex, 2=Vertical, 3=Horizontal)
    public const int Offset_dmYResolution = 96;   // short (DPI Y)
    public const int Offset_dmCollate = 100;      // short (0=False, 1=True)
    public const int Offset_dmFormName = 102;     // WCHAR[32] (64 bytes)

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PRINTER_DEFAULTSW
    {
        public string? pDatatype;
        public IntPtr pDevMode;
        public int DesiredAccess;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PRINTER_INFO_2W
    {
        public string? pServerName;
        public string? pPrinterName;
        public string? pShareName;
        public string? pPortName;
        public string? pDriverName;
        public string? pComment;
        public string? pLocation;
        public IntPtr pDevMode;
        public string? pSepFile;
        public string? pPrintProcessor;
        public string? pDatatype;
        public string? pParameters;
        public IntPtr pSecurityDescriptor;
        public uint Attributes;
        public uint Priority;
        public uint DefaultPriority;
        public uint StartTime;
        public uint UntilTime;
        public uint Status;
        public uint cJobs;
        public uint AveragePPM;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct JOB_INFO_1W
    {
        public uint JobId;
        public string? pPrinterName;
        public string? pMachineName;
        public string? pUserName;
        public string? pDocument;
        public string? pDatatype;
        public string? pStatus;
        public uint Status;
        public uint Priority;
        public uint Position;
        public uint TotalPages;
        public uint PagesPrinted;
        public SYSTEMTIME Submitted;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEMTIME
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct FORM_INFO_1W
    {
        public uint Flags;
        public string? pName;
        public int SizeCx;
        public int SizeCy;
        public int AreaLeft;
        public int AreaTop;
        public int AreaRight;
        public int AreaBottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DOCINFOW
    {
        public int cbSize;
        public string? lpszDocName;
        public string? lpszOutput;
        public string? lpszDatatype;
        public uint fwType;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight; // negative for top-down DIB
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("winspool.drv", EntryPoint = "EnumPrintersW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool EnumPrintersW(uint flags, string? name, uint level, IntPtr pPrinterEnum, uint cbBuf, out uint pcbNeeded, out uint pcReturned);

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool OpenPrinterW(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool OpenPrinterWithDefaultsW(string pPrinterName, out IntPtr phPrinter, ref PRINTER_DEFAULTSW pDefault);

    [DllImport("winspool.drv", EntryPoint = "GetPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetPrinterW(IntPtr hPrinter, uint level, IntPtr pPrinter, uint cbBuf, out uint pcbNeeded);

    [DllImport("winspool.drv", EntryPoint = "SetPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetPrinterW(IntPtr hPrinter, uint level, IntPtr pPrinter, uint command);

    [DllImport("winspool.drv", SetLastError = true)]
    public static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", EntryPoint = "DocumentPropertiesW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int DocumentPropertiesW(IntPtr hwnd, IntPtr hPrinter, string pDeviceName, IntPtr pDevModeOutput, IntPtr pDevModeInput, int fMode);

    [DllImport("winspool.drv", EntryPoint = "DeviceCapabilitiesW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int DeviceCapabilitiesW(string pDevice, string pPort, ushort fwCapability, IntPtr pOutput, IntPtr pDevMode);

    [DllImport("winspool.drv", EntryPoint = "EnumFormsW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool EnumFormsW(IntPtr hPrinter, uint level, IntPtr pForm, uint cbBuf, out uint pcbNeeded, out uint pcReturned);

    [DllImport("winspool.drv", EntryPoint = "GetJobW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetJobW(IntPtr hPrinter, uint jobId, uint level, IntPtr pJob, uint cbBuf, out uint pcbNeeded);

    [DllImport("winspool.drv", EntryPoint = "SetJobW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetJobW(IntPtr hPrinter, uint jobId, uint level, IntPtr pJob, uint command);

    [DllImport("gdi32.dll", EntryPoint = "CreateDCW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateDCW(string lpszDriver, string lpszDevice, string? lpszOutput, IntPtr lpInitData);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

    [DllImport("gdi32.dll", EntryPoint = "StartDocW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int StartDocW(IntPtr hdc, ref DOCINFOW lpdi);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern int EndDoc(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern int AbortDoc(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern int StartPage(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern int EndPage(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern int SetStretchBltMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern int StretchDIBits(
        IntPtr hdc,
        int xDest,
        int yDest,
        int destWidth,
        int destHeight,
        int xSrc,
        int ySrc,
        int srcWidth,
        int srcHeight,
        byte[] lpBits,
        ref BITMAPINFO lpbmi,
        uint iUsage,
        uint rop);

    [DllImport("gdi32.dll", EntryPoint = "TextOutW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool TextOutW(IntPtr hdc, int x, int y, string lpString, int c);
}
