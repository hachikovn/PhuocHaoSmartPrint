using Shared.Contracts;

namespace Server.PrintEngine;

public sealed record DiscoveredHardwarePrinter(
    string StableId,
    string SystemName,
    string DriverName,
    string PortName,
    bool IsVirtualOrExcluded,
    string? ExclusionReason,
    PrinterHealthState HealthState,
    string StatusTextVi,
    int ActiveSpoolerJobCount,
    PrinterCapabilitiesDto Capabilities);

public sealed record PrintExecutionResult(
    bool Succeeded,
    int? WindowsJobId,
    int RenderedPageSlices,
    int? ActualPagesReportedBySpooler,
    string? ErrorCode,
    string? ErrorMessageVi,
    string? RemediationHintVi);

public sealed record WindowsJobRuntimeSnapshot(
    bool FoundInSpooler,
    uint RawStatusFlags,
    int TotalPages,
    int PagesPrinted,
    bool IsError,
    bool IsPaperOut,
    bool IsOffline,
    bool IsPaused,
    bool IsPrintedOrComplete,
    string? ErrorMessageVi);

public interface IPrintEngine
{
    IReadOnlyList<DiscoveredHardwarePrinter> DiscoverInstalledPrinters(bool includeExcludedVirtualPrinters = true);
    PrinterCapabilitiesDto ReadPrinterCapabilities(string systemPrinterName, string portName);
    (PrinterHealthState State, string StatusVi, int QueueCount) QueryPrinterLiveHealth(string systemPrinterName);

    Task<PrintExecutionResult> ExecutePrintJobAsync(
        string systemPrinterName,
        string documentTitle,
        string pdfFilePath,
        PrintTicketDto ticket,
        Func<int, Task>? onWindowsJobStarted = null,
        string? overrideOutputFilePath = null,
        CancellationToken ct = default);

    WindowsJobRuntimeSnapshot QueryWindowsJob(string systemPrinterName, int windowsJobId);
    bool ControlWindowsJob(string systemPrinterName, int windowsJobId, uint jobControlCommand);
    bool PauseOrResumePrinterQueue(string systemPrinterName, bool pause);
    Task<(bool Success, string MessageVi)> PrintTestPageAsync(string systemPrinterName, string? overrideOutputFilePath = null, CancellationToken ct = default);
}
