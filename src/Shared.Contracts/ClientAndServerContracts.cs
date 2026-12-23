namespace Shared.Contracts;

public sealed record ServerInfoDto(
    string ServerId,
    string ServerName,
    string CompanyName,
    string Version,
    int HttpsPort,
    int DiscoveryPort,
    string CertThumbprintSha256,
    IReadOnlyList<string> LocalIpAddresses,
    DateTimeOffset StartedAtUtc,
    long UptimeSeconds,
    int TotalPrintersCount,
    int ReadyPrintersCount,
    int OnlineClientsCount,
    int TotalClientsCount,
    int QueuedJobsCount,
    int JobsTodayCount,
    int CompletedTodayCount,
    int FailedTodayCount,
    bool SpoolerRunning,
    bool IsQueueAcceptingJobs,
    string ServerHostName = "");

public sealed record PairingCodeDto(
    string Code,
    string AllowedDepartment,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc);

public sealed record CreatePairingCodeRequest(
    string AllowedDepartment = "Văn phòng",
    int ValidMinutes = 30);

public sealed record PairClientRequest(
    string DeviceId,
    string MachineName,
    string UserName,
    string OsVersion,
    string ClientVersion,
    string IpAddress,
    string PairingCode);

public sealed record PairClientResponse(
    bool Success,
    string MessageVi,
    string? ClientId,
    string? AccessToken,
    string? ServerId,
    string? ServerName,
    string? ServerCertThumbprintSha256);

public sealed record VerifyClientRebindRequest(
    string DeviceId,
    string ClientNonce,
    string ObservedCertThumbprintSha256,
    string ClientHmacProofHex);

public sealed record VerifyClientRebindResponse(
    bool Verified,
    string? ServerId,
    string? ServerName,
    string? ServerHostName,
    string? CertThumbprintSha256,
    string? ServerHmacProofHex,
    string? ErrorMessageVi);

public sealed record ClientHeartbeatRequest(
    string DeviceId,
    string MachineName,
    string UserName,
    string OsVersion,
    string ClientVersion,
    string IpAddress,
    int OfflinePendingCount);

public sealed record ClientHeartbeatResponse(
    bool Accepted,
    bool IsAuthorized,
    string ServerId,
    DateTimeOffset ServerTimeUtc,
    int ReadyPrintersCount);

public sealed record ClientNodeDto(
    string ClientId,
    string DeviceId,
    string DisplayName,
    string MachineName,
    string LastUserName,
    string Department,
    string IpAddress,
    string OsVersion,
    string ClientVersion,
    bool IsOnline,
    bool IsAuthorized,
    string? PreferredPrinterId,
    int TotalJobsSubmitted,
    DateTimeOffset LastSeenUtc,
    DateTimeOffset PairedAtUtc);

public sealed record UpdateClientNodeRequest(
    string DisplayName,
    string Department,
    bool IsAuthorized,
    string? PreferredPrinterId);

public sealed record DailyActivityPointDto(
    string DateLabel,
    DateOnly Date,
    int TotalJobs,
    int CompletedJobs,
    int FailedJobs,
    int TotalExpectedPages);

public sealed record BreakdownStatItemDto(
    string Key,
    string DisplayName,
    int JobCount,
    int CompletedCount,
    int FailedCount,
    int CancelledCount,
    int ExpectedPages,
    int ActualPagesKnown,
    int TotalCopies);

public sealed record StatisticsSummaryDto(
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    int TotalJobs,
    int CompletedJobs,
    int FailedJobs,
    int CancelledJobs,
    int TotalExpectedPages,
    int TotalActualPagesVerified,
    int TotalCopiesRequested,
    IReadOnlyList<DailyActivityPointDto> Last7DaysActivity,
    IReadOnlyList<BreakdownStatItemDto> ByPrinter,
    IReadOnlyList<BreakdownStatItemDto> ByClient,
    IReadOnlyList<BreakdownStatItemDto> ByUser,
    IReadOnlyList<BreakdownStatItemDto> ByDepartment);

public sealed record DiagnosticCheckItemDto(
    string CheckCode,
    string TitleVi,
    DiagnosticSeverity Severity,
    string SummaryVi,
    string PossibleCauseVi,
    string RemediationVi,
    bool CanAutoFix);

public sealed record DiagnosticReportDto(
    DateTimeOffset GeneratedAtUtc,
    string MachineName,
    string OsDescription,
    string AppRole,
    string AppVersion,
    IReadOnlyList<DiagnosticCheckItemDto> Checks,
    IReadOnlyList<AutoHealingEventDto> RecentHealingEvents);

public sealed record AutoHealingEventDto(
    Guid Id,
    DateTimeOffset TimestampUtc,
    string Component,
    string IssueDetectedVi,
    string ActionTakenVi,
    bool Succeeded,
    string Details);

public sealed record LanDiscoveryRequestDto(
    string MagicHeader,
    string ClientDeviceId,
    string? ExpectedServerId,
    long Nonce);

public sealed record LanDiscoveryBeaconDto(
    string MagicHeader,
    string ServerId,
    string ServerName,
    string CompanyName,
    string Version,
    int HttpsPort,
    string CertThumbprintSha256,
    IReadOnlyList<string> Endpoints,
    long EchoNonce,
    DateTimeOffset TimestampUtc);

public sealed record IpcEnvelopeDto(
    string MessageType, // "JobCaptured", "StatusChanged", "SubmitConfirmedJob", "CancelCapturedJob", "Ping", "Pong", "ReconnectRequested", "RepairVirtualPrinter"
    string PayloadJson,
    string TargetUserName = "",
    int TargetSessionId = -1);

public sealed record ReleaseManifestDto(
    string Version,
    DateTimeOffset PublishedAtUtc,
    string ReleaseNotesVi,
    string ServerInstallerUrl,
    string? ServerInstallerSha256,
    string ClientInstallerUrl,
    string? ClientInstallerSha256,
    string ReleasePageUrl = BrandConstants.GitHubReleasesPageUrl);

public sealed record UpdateCheckResultDto(
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseNotesVi,
    string? DirectInstallerDownloadUrl,
    string? ExpectedSha256,
    string ReleasePageUrl,
    string SourceChannel);
