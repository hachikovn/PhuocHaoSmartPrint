using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;

namespace Client.Service.Data;

public sealed class ClientSettingsEntity
{
    [Key]
    public int Id { get; set; } = 1;
    public string DeviceId { get; set; } = "";
    public string? PairedClientId { get; set; }
    public string? PairedServerId { get; set; }
    public string? PairedServerName { get; set; }
    public string? PairedServerHostName { get; set; }
    public string? ServerBaseUrl { get; set; }
    public string? ServerCertThumbprintSha256 { get; set; }
    public string? ProtectedAccessToken { get; set; }
    public bool AutoDiscoverLan { get; set; } = true;
    public string? PreferredPrinterId { get; set; }
    public bool EnableToastNotifications { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;
    public bool EnableFastPrintMode { get; set; } // Default false per Section 10.4
    public bool EnableSmartDocumentMemory { get; set; } = true;
    public string PerPrinterLastTicketsJson { get; set; } = "{}";
    public string DocumentSmartProfilesJson { get; set; } = "[]";
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class LocalClientJobEntity
{
    [Key]
    public Guid JobId { get; set; }
    public string UserName { get; set; } = "";
    public int SessionId { get; set; }
    public string MachineName { get; set; } = "";
    public string DocumentName { get; set; } = "";
    public string? LocalPdfPath { get; set; }
    public long FileSizeBytes { get; set; }
    public string Sha256Checksum { get; set; } = "";
    public int SourcePageCount { get; set; }
    public double SourceWidthMm { get; set; } = 210;
    public double SourceHeightMm { get; set; } = 297;
    public PageOrientationMode SourceOrientation { get; set; } = PageOrientationMode.Portrait;
    public string? TargetPrinterId { get; set; }
    public string? TargetPrinterName { get; set; }
    public string? TicketJson { get; set; }
    public PrintJobStatus Status { get; set; } = PrintJobStatus.AwaitingUserConfirmation;
    public int UploadAttemptCount { get; set; }
    public bool RequiresUserReconfirmOfflineMismatch { get; set; }
    public string? ErrorMessageVi { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class CachedPrinterSnapshotEntity
{
    [Key]
    public string PrinterId { get; set; } = "";
    public string PrinterDtoJson { get; set; } = "";
    public DateTimeOffset CachedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ClientDbContext : DbContext
{
    public ClientDbContext(DbContextOptions<ClientDbContext> options) : base(options) { }

    public DbSet<ClientSettingsEntity> Settings => Set<ClientSettingsEntity>();
    public DbSet<LocalClientJobEntity> LocalJobs => Set<LocalClientJobEntity>();
    public DbSet<CachedPrinterSnapshotEntity> CachedPrinters => Set<CachedPrinterSnapshotEntity>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>()
            .HaveConversion<Microsoft.EntityFrameworkCore.Storage.ValueConversion.DateTimeOffsetToBinaryConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LocalClientJobEntity>()
            .HasIndex(j => new { j.Status, j.CreatedAtUtc });
    }
}
