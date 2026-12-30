namespace Shared.Contracts;

public static class BrandConstants
{
    public const string ProductName = "Phước Hào Smart Print";
    public const string CompanyName = "Công ty TNHH SX-TM Phước Hào";
    public const string CurrentVersion = "1.1.10";
    public const string AuthorName = "Đỗ Hồng Minh";
    public const string SupportPhone = "0965924444";
    public const string SupportPhoneFormatted = "0965 924 444";
    public const string ZaloSupportUrl = "https://zalo.me/0965924444";
    public const string GitHubRepoUrl = "https://github.com/hachikovn/PhuocHaoSmartPrint";
    public const string GitHubReleasesPageUrl = "https://github.com/hachikovn/PhuocHaoSmartPrint/releases/latest";
    public const string GitHubReleasesApiUrl = "https://api.github.com/repos/hachikovn/PhuocHaoSmartPrint/releases/latest";
    public const string GitHubRawManifestUrl = "https://raw.githubusercontent.com/hachikovn/PhuocHaoSmartPrint/main/release-manifest.json";
    public const string VirtualPrinterName = "Phước Hào Smart Print";
    public const string VirtualPrinterTcpPortName = "PH_SMARTPRINT_19100";
    public const int VirtualPrinterTcpPort = 19100;
    public const int VirtualPrinterIppPort = 16631;
    public const int DefaultServerHttpsPort = 5443;
    public const int DefaultDiscoveryUdpPort = 5444;
    public const string ServerServiceName = "PhuocHaoPrintServerSvc";
    public const string ClientServiceName = "PhuocHaoPrintClientSvc";
    public const string ClientNamedPipeName = "PhuocHao.SmartPrint.Client.Ipc.v1";
    public const string PrimaryBrandHex = "#20409A";
    public const string SecondaryBrandHex = "#818285";
}

public enum PrintJobStatus
{
    Captured = 0,
    AwaitingUserConfirmation = 1,
    PendingUpload = 2,
    Uploading = 3,
    Received = 4,
    Queued = 5,
    Paused = 6,
    SubmittedToSpooler = 7,
    Printing = 8,
    Completed = 9,
    Failed = 10,
    Cancelled = 11,
    Unknown = 12
}

public enum DuplexMode
{
    Simplex = 1,
    VerticalLongEdge = 2,
    HorizontalShortEdge = 3
}

public enum ColorOutputMode
{
    Monochrome = 1,
    Color = 2
}

public enum PageOrientationMode
{
    Portrait = 1,
    Landscape = 2
}

public enum PageFitMode
{
    FitToPrintableArea = 0,
    ActualSize = 1,
    ShrinkOversize = 2,
    CustomScale = 3,
    PhysicalSheetMatch = 4,
    TightEdgeToEdge = 5,
    StretchFillEdgeToEdge = 6
}

public enum DotMatrixInkDensityMode
{
    NormalOriginal = 0,
    CrispBlack = 1,
    BoldClear = 2,
    ExtraBoldRibbon = 3
}

public enum PageSubsetMode
{
    AllPages = 0,
    OddPagesOnly = 1,
    EvenPagesOnly = 2
}

public enum TrayStatusState
{
    Connected = 0,
    WarningOrConnecting = 1,
    DisconnectedOrError = 2,
    SendingPrintJob = 3
}

public enum PrinterHealthState
{
    Ready = 0,
    Busy = 1,
    Paused = 2,
    Offline = 3,
    PaperOut = 4,
    PaperJam = 5,
    DoorOpen = 6,
    TonerLow = 7,
    Error = 8,
    Unknown = 9
}

public enum DiagnosticSeverity
{
    Ok = 0,
    Info = 1,
    Warning = 2,
    Critical = 3
}

public static class StatusLocalizationVi
{
    public static string ToVi(this PrintJobStatus status) => status switch
    {
        PrintJobStatus.Captured => "Đã nhận từ ứng dụng",
        PrintJobStatus.AwaitingUserConfirmation => "Chờ xác nhận tùy chọn",
        PrintJobStatus.PendingUpload => "Chờ gửi máy chủ (Offline)",
        PrintJobStatus.Uploading => "Đang gửi lên máy chủ",
        PrintJobStatus.Received => "Máy chủ đã tiếp nhận",
        PrintJobStatus.Queued => "Đang chờ trong hàng đợi",
        PrintJobStatus.Paused => "Tạm dừng",
        PrintJobStatus.SubmittedToSpooler => "Đã chuyển vào Spooler",
        PrintJobStatus.Printing => "Đang in",
        PrintJobStatus.Completed => "Đã in thành công",
        PrintJobStatus.Failed => "Lỗi khi in",
        PrintJobStatus.Cancelled => "Đã hủy",
        PrintJobStatus.Unknown => "Chưa xác định (Cần kiểm tra)",
        _ => status.ToString()
    };

    public static string ToVi(this PrinterHealthState state) => state switch
    {
        PrinterHealthState.Ready => "Sẵn sàng",
        PrinterHealthState.Busy => "Đang in",
        PrinterHealthState.Paused => "Tạm dừng",
        PrinterHealthState.Offline => "Ngoại tuyến (Offline)",
        PrinterHealthState.PaperOut => "Hết giấy",
        PrinterHealthState.PaperJam => "Kẹt giấy",
        PrinterHealthState.DoorOpen => "Nắp máy đang mở",
        PrinterHealthState.TonerLow => "Sắp hết mực",
        PrinterHealthState.Error => "Lỗi phần cứng",
        _ => "Không xác định"
    };
}
