namespace Shared.Contracts;

public sealed record PaperSizeOptionDto(
    short PaperId,
    string Name,
    string DisplayName,
    double WidthMm,
    double HeightMm,
    bool IsDefault = false);

public sealed record PaperBinOptionDto(
    short BinId,
    string Name);

public sealed record PrintResolutionOptionDto(
    int DpiX,
    int DpiY,
    string Label);

public sealed record PrintableAreaMmDto(
    double PhysicalWidthMm,
    double PhysicalHeightMm,
    double OffsetLeftMm,
    double OffsetTopMm,
    double PrintableWidthMm,
    double PrintableHeightMm);

public sealed record PrinterCapabilitiesDto(
    bool SupportsDuplex,
    bool SupportsColor,
    bool SupportsCollate,
    int MaxCopies,
    int LandscapeRotationDegrees,
    IReadOnlyList<PaperSizeOptionDto> PaperSizes,
    IReadOnlyList<PaperBinOptionDto> PaperBins,
    IReadOnlyList<PrintResolutionOptionDto> Resolutions,
    short DefaultPaperId,
    PrintableAreaMmDto DefaultPrintableArea);

public sealed record PrinterInfoDto(
    string Id,
    string SystemName,
    string FriendlyName,
    string DriverName,
    string PortName,
    string Department,
    bool IsSharedToClients,
    bool IsDefault,
    bool IsVirtualOrExcluded,
    string? ExclusionReason,
    int Priority,
    PrinterHealthState HealthState,
    string StatusTextVi,
    int QueueCount,
    int PagesPrintedToday,
    PrinterCapabilitiesDto Capabilities,
    IReadOnlyList<string> AllowedClientIds,
    bool RestrictToAllowedClients,
    DateTimeOffset LastUpdatedUtc);

public sealed record UpdatePrinterConfigRequest(
    string FriendlyName,
    string Department,
    bool IsSharedToClients,
    bool IsDefault,
    int Priority,
    bool RestrictToAllowedClients,
    IReadOnlyList<string>? AllowedClientIds);
