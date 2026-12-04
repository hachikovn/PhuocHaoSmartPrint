using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Server.Service.Data;

public sealed class ServerSettingsEntity
{
    [Key]
    public int Id { get; set; } = 1;
    public string ServerId { get; set; } = "";
    public string ServerName { get; set; } = Environment.MachineName;
    public int HttpsPort { get; set; } = BrandConstants.DefaultServerHttpsPort;
    public int DiscoveryPort { get; set; } = BrandConstants.DefaultDiscoveryUdpPort;
    public int MaxUploadSizeMb { get; set; } = 100;
    public int RetainSpoolFilesMinutes { get; set; } = 0; // 0 = delete immediately after completion
    public bool IsAcceptingJobs { get; set; } = true;
    public string AdminTokenSha256 { get; set; } = "";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ManagedPrinterEntity
{
    [Key]
    public string PrinterId { get; set; } = "";
    public string SystemName { get; set; } = "";
    public string FriendlyName { get; set; } = "";
    public string DriverName { get; set; } = "";
    public string PortName { get; set; } = "";
    public string Department { get; set; } = "Dùng chung";
    public bool IsSharedToClients { get; set; } = true;
    public bool IsDefault { get; set; }
    public bool IsVirtualOrExcluded { get; set; }
    public string? ExclusionReason { get; set; }
    public int Priority { get; set; } = 10;
    public bool RestrictToAllowedClients { get; set; }
    public string AllowedClientIdsJson { get; set; } = "[]";
    public string CachedCapabilitiesJson { get; set; } = "";
    public PrinterHealthState LastHealthState { get; set; } = PrinterHealthState.Ready;
    public string LastStatusTextVi { get; set; } = "Sẵn sàng";
    public int ActiveQueueCount { get; set; }
    public DateTimeOffset LastUpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PairedClientEntity
{
    [Key]
    public string ClientId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string LastUserName { get; set; } = "";
    public string Department { get; set; } = "Văn phòng";
    public string IpAddress { get; set; } = "";
    public string OsVersion { get; set; } = "";
    public string ClientVersion { get; set; } = "1.0.0";
    public string TokenSha256 { get; set; } = "";
    public bool IsAuthorized { get; set; } = true;
    public string? PreferredPrinterId { get; set; }
    public int TotalJobsSubmitted { get; set; }
    public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset PairedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PairingCodeEntity
{
    [Key]
    public string Code { get; set; } = "";
    public string AllowedDepartment { get; set; } = "Văn phòng";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public bool IsRevoked { get; set; }
}

public sealed class PrintJobEntity
{
    [Key]
    public Guid JobId { get; set; }
    public string ClientId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string UserName { get; set; } = "";
    public string Department { get; set; } = "Văn phòng";
    public string TargetPrinterId { get; set; } = "";
    public string TargetPrinterName { get; set; } = "";
    public string DocumentName { get; set; } = "";
    public int SourcePageCount { get; set; }
    public int ExpectedRenderedPages { get; set; }
    public int? ActualPagesPrinted { get; set; }
    public int Copies { get; set; } = 1;
    public string PaperName { get; set; } = "A4";
    public PageOrientationMode Orientation { get; set; } = PageOrientationMode.Portrait;
    public DuplexMode Duplex { get; set; } = DuplexMode.Simplex;
    public ColorOutputMode ColorMode { get; set; } = ColorOutputMode.Monochrome;
    public long FileSizeBytes { get; set; }
    public string Sha256Checksum { get; set; } = "";
    public string? SpoolFilePath { get; set; }
    public string TicketJson { get; set; } = "{}";
    public int Priority { get; set; } = 5;
    public int? WindowsJobId { get; set; }
    public PrintJobStatus Status { get; set; } = PrintJobStatus.Queued;
    public string? ErrorCode { get; set; }
    public string? ErrorMessageVi { get; set; }
    public string? RemediationHintVi { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; set; }
}

public sealed class AutoHealingLogEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Component { get; set; } = "";
    public string IssueDetectedVi { get; set; } = "";
    public string ActionTakenVi { get; set; } = "";
    public bool Succeeded { get; set; }
    public string Details { get; set; } = "";
}

public sealed class ServerDbContext : DbContext
{
    public ServerDbContext(DbContextOptions<ServerDbContext> options) : base(options) { }

    public DbSet<ServerSettingsEntity> ServerSettings => Set<ServerSettingsEntity>();
    public DbSet<ManagedPrinterEntity> ManagedPrinters => Set<ManagedPrinterEntity>();
    public DbSet<PairedClientEntity> PairedClients => Set<PairedClientEntity>();
    public DbSet<PairingCodeEntity> PairingCodes => Set<PairingCodeEntity>();
    public DbSet<PrintJobEntity> PrintJobs => Set<PrintJobEntity>();
    public DbSet<AutoHealingLogEntity> AutoHealingLogs => Set<AutoHealingLogEntity>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>()
            .HaveConversion<Microsoft.EntityFrameworkCore.Storage.ValueConversion.DateTimeOffsetToBinaryConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PairedClientEntity>()
            .HasIndex(c => c.DeviceId)
            .IsUnique();

        modelBuilder.Entity<PairedClientEntity>()
            .HasIndex(c => c.TokenSha256);

        modelBuilder.Entity<PrintJobEntity>()
            .HasIndex(j => new { j.Status, j.Priority, j.CreatedAtUtc });

        modelBuilder.Entity<PrintJobEntity>()
            .HasIndex(j => j.CreatedAtUtc);
    }
}
