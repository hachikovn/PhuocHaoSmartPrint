namespace Shared.Contracts;

public sealed record PrintTicketDto(
    string TargetPrinterId,
    string TargetPrinterName,
    short PaperId = 9, // DMPAPER_A4
    string PaperName = "A4 (210 x 297 mm)",
    double OutputWidthMm = 210.0,
    double OutputHeightMm = 297.0,
    PageOrientationMode Orientation = PageOrientationMode.Portrait,
    int Copies = 1,
    bool Collate = true,
    DuplexMode Duplex = DuplexMode.Simplex,
    ColorOutputMode ColorMode = ColorOutputMode.Monochrome,
    short BinId = 0,
    int DpiX = 600,
    int DpiY = 600,
    PageFitMode FitMode = PageFitMode.PhysicalSheetMatch,
    double CustomScalePercent = 100.0,
    bool CenterOnPage = true,
    bool AutoRotate = false,
    string PageRangeExpression = "",
    PageSubsetMode PageSubset = PageSubsetMode.AllPages,
    bool TrimTrailingBlankArea = true,
    bool EnhanceDotMatrixCrispness = false,
    bool HasExplicitFitModeChoice = false,
    DotMatrixInkDensityMode InkDensityMode = DotMatrixInkDensityMode.NormalOriginal,
    double TargetEdgeMarginMm = 0.0);

public sealed record CapturedJobMetadataDto(
    Guid JobId,
    string DeviceId,
    string UserName,
    int SessionId,
    string MachineName,
    string DocumentName,
    string LocalPdfPath,
    long FileSizeBytes,
    string Sha256Checksum,
    int SourcePageCount,
    double SourceWidthMm,
    double SourceHeightMm,
    PageOrientationMode SourceOrientation,
    DateTimeOffset CapturedAtUtc);

public sealed record SubmitPrintJobMetadataDto(
    Guid JobId,
    string DeviceId,
    string UserName,
    string MachineName,
    string Department,
    string DocumentName,
    long FileSizeBytes,
    string Sha256Checksum,
    int SourcePageCount,
    int ExpectedRenderedPages,
    PrintTicketDto Ticket,
    DateTimeOffset ClientCreatedAtUtc);

public sealed record SubmitPrintJobResponse(
    Guid JobId,
    bool WasDuplicateIdempotent,
    PrintJobStatus Status,
    string MessageVi,
    PrintJobDto Job);

public sealed record PrintJobDto(
    Guid JobId,
    string DeviceId,
    string MachineName,
    string UserName,
    string Department,
    string TargetPrinterId,
    string TargetPrinterName,
    string DocumentName,
    int SourcePageCount,
    int ExpectedRenderedPages,
    int? ActualPagesPrinted,
    int Copies,
    string PaperName,
    PageOrientationMode Orientation,
    DuplexMode Duplex,
    ColorOutputMode ColorMode,
    long FileSizeBytes,
    string Sha256Checksum,
    int Priority,
    int? WindowsJobId,
    PrintJobStatus Status,
    string StatusTextVi,
    string? ErrorCode,
    string? ErrorMessageVi,
    string? RemediationHintVi,
    PrintTicketDto Ticket,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    bool CanCancel,
    bool CanRetry,
    bool CanPauseResume,
    bool CanRedirect);

public sealed record RedirectJobRequest(
    string TargetPrinterId,
    bool ConfirmedByAdmin);

public sealed record ChangeJobPriorityRequest(
    int NewPriority);

public sealed record ResolveUnknownJobRequest(
    string Resolution, // "MarkCompleted" | "ReprintConfirmed" | "Cancel"
    string ConfirmedBy);

public sealed record ClearQueueRequest(
    string? TargetClientId = null,
    string? ReasonVi = null);

public sealed record ClearQueueResponse(
    bool Success,
    int ClearedCount,
    string? TargetClientId,
    string ScopeDisplayNameVi,
    string MessageVi,
    IReadOnlyList<Guid> ClearedJobIds);
