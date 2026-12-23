using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Server.PrintEngine;
using Server.Service.Data;
using Server.Service.Security;
using Server.Service.Services;
using Shared.Contracts;
using Shared.Core;

var builder = WebApplication.CreateBuilder(args);

var dataRoot = AppPaths.GetServerDataRoot();
var serilogLogger = LoggingConfigurator.CreateLogger(dataRoot, "server-service");
Log.Logger = serilogLogger;

builder.Host.UseWindowsService(options =>
{
    options.ServiceName = BrandConstants.ServerServiceName;
});
builder.Host.UseSerilog(serilogLogger);

int httpsPort = builder.Configuration.GetValue("Server:HttpsPort", BrandConstants.DefaultServerHttpsPort);
int udpPort = builder.Configuration.GetValue("Server:DiscoveryPort", BrandConstants.DefaultDiscoveryUdpPort);
bool disableKestrelExplicitBinding = builder.Configuration.GetValue("Server:UseTestHost", false);
bool enableUdpDiscovery = builder.Configuration.GetValue("Server:EnableUdpDiscovery", !disableKestrelExplicitBinding);

// Prepare persistent Server TLS Certificate & SHA-256 Thumbprint
var (tlsCert, certThumbprint) = SelfSignedTlsCertManager.GetOrCreateServerCertificate(dataRoot, Environment.MachineName);

if (!disableKestrelExplicitBinding)
{
    builder.WebHost.ConfigureKestrel(kestrel =>
    {
        kestrel.Limits.MaxRequestBodySize = 110L * 1024 * 1024;
        kestrel.ListenAnyIP(httpsPort, listen =>
        {
            listen.UseHttps(tlsCert);
        });
    });
}

builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = 110L * 1024 * 1024;
});

var dbPath = Path.Combine(dataRoot, "server.db");
builder.Services.AddDbContextFactory<ServerDbContext>(opt =>
    opt.UseSqlite($"Data Source={dbPath};Cache=Shared"));

builder.Services.AddSingleton<Serilog.ILogger>(serilogLogger);
builder.Services.AddSingleton<IPrintEngine>(_ => new Win32GdiPrintEngine(serilogLogger));
builder.Services.AddSignalR();
builder.Services.AddOpenApi();

builder.Services.AddSingleton<ServerCoreOrchestrator>(sp =>
{
    var orch = new ServerCoreOrchestrator(
        sp.GetRequiredService<IDbContextFactory<ServerDbContext>>(),
        sp.GetRequiredService<IPrintEngine>(),
        sp.GetRequiredService<Microsoft.AspNetCore.SignalR.IHubContext<PrintRealtimeHub>>(),
        serilogLogger,
        dataRoot)
    {
        CertThumbprintSha256 = certThumbprint,
        TestOutputDirectoryOverride = builder.Configuration["Server:TestOutputDirectory"]
    };
    return orch;
});

builder.Services.AddHostedService<PrintQueueWorkerService>();
builder.Services.AddHostedService(sp => new ServerHealthAndDiscoveryWorkerService(
    sp.GetRequiredService<ServerCoreOrchestrator>(),
    serilogLogger,
    httpsPort,
    udpPort,
    enableUdpDiscovery));

builder.Services
    .AddAuthentication(AuthRoles.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, PhuocHaoBearerAuthHandler>(AuthRoles.SchemeName, null);

builder.Services.AddAuthorizationBuilder()
    .AddPolicy("ClientOrAdmin", p => p.RequireAuthenticatedUser().RequireRole(AuthRoles.Client, AuthRoles.Admin))
    .AddPolicy("AdminOnly", p => p.RequireAuthenticatedUser().RequireRole(AuthRoles.Admin));

builder.Services.AddRateLimiter(limiter =>
{
    limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    limiter.AddFixedWindowLimiter("PairingLimiter", opt =>
    {
        opt.Window = TimeSpan.FromMinutes(1);
        opt.PermitLimit = 12;
        opt.QueueLimit = 0;
    });
    limiter.AddFixedWindowLimiter("JobUploadLimiter", opt =>
    {
        opt.Window = TimeSpan.FromMinutes(1);
        opt.PermitLimit = 60;
        opt.QueueLimit = 10;
    });
});

var app = builder.Build();

var orchestrator = app.Services.GetRequiredService<ServerCoreOrchestrator>();
await orchestrator.InitializeAsync(httpsPort, udpPort);

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi("/openapi/v1.json");
app.MapHub<PrintRealtimeHub>("/hubs/print").RequireAuthorization("ClientOrAdmin");

var v1 = app.MapGroup("/api/v1");

// Public Health & Server Identity Endpoints
v1.MapGet("/health", async (ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var info = await orch.BuildServerInfoAsync(ct);
    return Results.Ok(new
    {
        status = info.SpoolerRunning ? "Healthy" : "Degraded",
        serverId = info.ServerId,
        serverName = info.ServerName,
        uptimeSeconds = info.UptimeSeconds,
        spoolerRunning = info.SpoolerRunning,
        acceptingJobs = info.IsQueueAcceptingJobs,
        timestampUtc = DateTimeOffset.UtcNow
    });
}).AllowAnonymous();

v1.MapGet("/server/info", async (ServerCoreOrchestrator orch, CancellationToken ct) =>
    Results.Ok(await orch.BuildServerInfoAsync(ct)))
    .AllowAnonymous();

// Client Pairing & Heartbeat
static string ExtractCleanRemoteIp(HttpContext ctx, string fallbackIp)
{
    var ip = ctx.Connection.RemoteIpAddress;
    if (ip is null) return fallbackIp;
    if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
    return ip.ToString();
}

v1.MapPost("/clients/pair", async (PairClientRequest req, HttpContext ctx, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var remoteIp = ExtractCleanRemoteIp(ctx, req.IpAddress);
    var res = await orch.PairClientAsync(req, remoteIp, ct);
    return res.Success ? Results.Ok(res) : Results.BadRequest(res);
}).AllowAnonymous().RequireRateLimiting("PairingLimiter");

v1.MapPost("/clients/verify-rebind", async (VerifyClientRebindRequest req, HttpContext ctx, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var remoteIp = ExtractCleanRemoteIp(ctx, "");
    var res = await orch.VerifyClientCertRebindAsync(req, remoteIp, ct);
    return res.Verified ? Results.Ok(res) : Results.Unauthorized();
}).AllowAnonymous().RequireRateLimiting("PairingLimiter");

v1.MapPost("/clients/heartbeat", async (ClientHeartbeatRequest req, ClaimsPrincipal user, HttpContext ctx, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var clientId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    var remoteIp = ExtractCleanRemoteIp(ctx, req.IpAddress);
    return Results.Ok(await orch.RecordHeartbeatAsync(clientId, req, remoteIp, ct));
}).RequireAuthorization("ClientOrAdmin");

// Local LAN Software Update Distribution Endpoints (allows offline LAN Clients to auto-update when Server upgrades!)
v1.MapGet("/updates/manifest", async (ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var updatesDir = Path.Combine(orch.DataRoot, "Updates");
    var clientExe = Path.Combine(updatesDir, "PhuocHao-PrintClient-Setup.exe");
    if (!File.Exists(clientExe))
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "Updates", "PhuocHao-PrintClient-Setup.exe");
        if (File.Exists(bundled)) clientExe = bundled;
    }

    string? sha = File.Exists(clientExe) ? await Sha256Helper.ComputeFileSha256Async(clientExe, ct) : null;
    string dlPath = File.Exists(clientExe) ? "api/v1/updates/download/client" : "";

    return Results.Ok(new ReleaseManifestDto(
        BrandConstants.CurrentVersion,
        orch.StartedAtUtc,
        $"Phiên bản đồng bộ từ Máy chủ nội bộ Phước Hào (v{BrandConstants.CurrentVersion}).",
        "",
        null,
        dlPath,
        sha,
        BrandConstants.GitHubReleasesPageUrl));
}).AllowAnonymous();

v1.MapGet("/updates/download/client", (ServerCoreOrchestrator orch) =>
{
    var updatesDir = Path.Combine(orch.DataRoot, "Updates");
    var clientExe = Path.Combine(updatesDir, "PhuocHao-PrintClient-Setup.exe");
    if (!File.Exists(clientExe))
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "Updates", "PhuocHao-PrintClient-Setup.exe");
        if (File.Exists(bundled)) clientExe = bundled;
    }

    return File.Exists(clientExe)
        ? Results.File(clientExe, "application/octet-stream", "PhuocHao-PrintClient-Setup.exe")
        : Results.NotFound(new { message = "Máy chủ chưa lưu sẵn gói cài đặt Client nội bộ." });
}).AllowAnonymous();

// Pairing Code & Client Management (Admin)
v1.MapGet("/pairing-codes", async (ServerCoreOrchestrator orch, CancellationToken ct) =>
    Results.Ok(await orch.GetActivePairingCodesAsync(ct)))
    .RequireAuthorization("AdminOnly");

v1.MapPost("/pairing-codes", async (CreatePairingCodeRequest req, ServerCoreOrchestrator orch, CancellationToken ct) =>
    Results.Ok(await orch.GeneratePairingCodeAsync(req, ct)))
    .RequireAuthorization("AdminOnly");

v1.MapGet("/clients", async (ServerCoreOrchestrator orch, CancellationToken ct) =>
    Results.Ok(await orch.GetClientsAsync(ct)))
    .RequireAuthorization("AdminOnly");

v1.MapPut("/clients/{id}", async (string id, UpdateClientNodeRequest req, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var (ok, msg) = await orch.UpdateClientAsync(id, req, ct);
    return ok ? Results.Ok(new { message = msg }) : Results.NotFound(new { message = msg });
}).RequireAuthorization("AdminOnly");

v1.MapPost("/clients/{id}/revoke", async (string id, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var (ok, msg) = await orch.RevokeOrDisconnectClientAsync(id, ct);
    return ok ? Results.Ok(new { message = msg }) : Results.NotFound(new { message = msg });
}).RequireAuthorization("AdminOnly");

// Printers Endpoints
v1.MapGet("/printers", async (ClaimsPrincipal user, bool? includeAll, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    bool isAdmin = user.IsInRole(AuthRoles.Admin);
    string? clientId = isAdmin ? null : user.FindFirstValue(ClaimTypes.NameIdentifier);
    bool showAll = isAdmin && (includeAll ?? false);
    return Results.Ok(await orch.GetPrintersAsync(clientId, showAll, ct));
}).RequireAuthorization("ClientOrAdmin");

v1.MapPost("/printers/refresh", async (ServerCoreOrchestrator orch, CancellationToken ct) =>
    Results.Ok(await orch.RefreshPrintersAsync(ct)))
    .RequireAuthorization("AdminOnly");

v1.MapGet("/printers/{id}/capabilities", async (string id, ClaimsPrincipal user, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    bool isAdmin = user.IsInRole(AuthRoles.Admin);
    string? clientId = isAdmin ? null : user.FindFirstValue(ClaimTypes.NameIdentifier);
    var list = await orch.GetPrintersAsync(clientId, isAdmin, ct);
    var p = list.FirstOrDefault(x => x.Id == id);
    return p is null ? Results.NotFound(new { message = "Không tìm thấy máy in hoặc chưa được cấp quyền." }) : Results.Ok(p.Capabilities);
}).RequireAuthorization("ClientOrAdmin");

v1.MapGet("/printers/{id}/status", async (string id, ClaimsPrincipal user, ServerCoreOrchestrator orch, IPrintEngine engine, CancellationToken ct) =>
{
    bool isAdmin = user.IsInRole(AuthRoles.Admin);
    string? clientId = isAdmin ? null : user.FindFirstValue(ClaimTypes.NameIdentifier);
    var list = await orch.GetPrintersAsync(clientId, isAdmin, ct);
    var p = list.FirstOrDefault(x => x.Id == id);
    if (p is null) return Results.NotFound(new { message = "Không tìm thấy máy in." });

    var (state, statusVi, qCount) = engine.QueryPrinterLiveHealth(p.SystemName);
    return Results.Ok(new { printerId = p.Id, healthState = state, statusTextVi = statusVi, queueCount = qCount });
}).RequireAuthorization("ClientOrAdmin");

v1.MapPut("/printers/{id}", async (string id, UpdatePrinterConfigRequest req, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var (ok, msg, updated) = await orch.UpdatePrinterConfigAsync(id, req, ct);
    return ok ? Results.Ok(updated) : Results.BadRequest(new { message = msg });
}).RequireAuthorization("AdminOnly");

v1.MapPost("/printers/{id}/test-print", async (string id, ServerCoreOrchestrator orch, IPrintEngine engine, CancellationToken ct) =>
{
    var printers = await orch.GetPrintersAsync(null, true, ct);
    var p = printers.FirstOrDefault(x => x.Id == id);
    if (p is null || p.IsVirtualOrExcluded)
        return Results.BadRequest(new { message = "Máy in không hợp lệ để in thử." });

    string? overrideFile = string.IsNullOrWhiteSpace(orch.TestOutputDirectoryOverride)
        ? null
        : Path.Combine(orch.TestOutputDirectoryOverride, $"testpage_{id}.pdf");

    var (ok, msg) = await engine.PrintTestPageAsync(p.SystemName, overrideFile, ct);
    return ok ? Results.Ok(new { message = msg }) : Results.BadRequest(new { message = msg });
}).RequireAuthorization("AdminOnly");

v1.MapPost("/printers/{id}/pause", async (string id, bool pause, ServerCoreOrchestrator orch, IPrintEngine engine, CancellationToken ct) =>
{
    var printers = await orch.GetPrintersAsync(null, true, ct);
    var p = printers.FirstOrDefault(x => x.Id == id);
    if (p is null) return Results.NotFound();
    bool ok = engine.PauseOrResumePrinterQueue(p.SystemName, pause);
    await orch.RefreshPrintersAsync(ct);
    return ok
        ? Results.Ok(new { message = pause ? "Đã tạm dừng hàng đợi máy in." : "Đã tiếp tục hàng đợi máy in." })
        : Results.BadRequest(new { message = "Không đủ quyền Windows Spooler để đổi trạng thái hàng đợi." });
}).RequireAuthorization("AdminOnly");

// Print Jobs & Queue Control Endpoints
v1.MapPost("/jobs", async (HttpRequest request, ClaimsPrincipal user, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    if (!request.HasFormContentType)
        return Results.BadRequest(new { message = "Yêu cầu định dạng multipart/form-data." });

    var form = await request.ReadFormAsync(ct);
    var metaJson = form["metadata"].ToString();
    var file = form.Files.GetFile("document");

    if (string.IsNullOrWhiteSpace(metaJson) || file is null)
        return Results.BadRequest(new { message = "Thiếu metadata hoặc tệp tài liệu PDF." });

    SubmitPrintJobMetadataDto? meta;
    try
    {
        meta = JsonSerializer.Deserialize<SubmitPrintJobMetadataDto>(metaJson);
    }
    catch
    {
        return Results.BadRequest(new { message = "Cấu trúc metadata JSON không hợp lệ." });
    }

    if (meta is null)
        return Results.BadRequest(new { message = "Metadata rỗng." });

    string clientId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    bool isAdmin = user.IsInRole(AuthRoles.Admin);

    await using var stream = file.OpenReadStream();
    var (status, resp, errVi) = await orch.AcceptPrintJobAsync(clientId, isAdmin, meta, stream, ct);

    return status switch
    {
        200 => Results.Ok(resp),
        201 => Results.Created($"/api/v1/jobs/{resp!.JobId}", resp),
        _ => Results.Json(new { message = errVi }, statusCode: status)
    };
}).RequireAuthorization("ClientOrAdmin").RequireRateLimiting("JobUploadLimiter");

v1.MapGet("/jobs", async (ClaimsPrincipal user, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    bool isAdmin = user.IsInRole(AuthRoles.Admin);
    string? clientFilter = isAdmin ? null : user.FindFirstValue(ClaimTypes.NameIdentifier);
    return Results.Ok(await orch.GetActiveQueueAsync(clientFilter, ct));
}).RequireAuthorization("ClientOrAdmin");

v1.MapGet("/jobs/history", async (
    ClaimsPrincipal user,
    DateTimeOffset? fromUtc,
    DateTimeOffset? toUtc,
    string? printerId,
    string? department,
    string? search,
    PrintJobStatus? status,
    int? limit,
    ServerCoreOrchestrator orch,
    CancellationToken ct) =>
{
    bool isAdmin = user.IsInRole(AuthRoles.Admin);
    string? clientFilter = isAdmin ? null : user.FindFirstValue(ClaimTypes.NameIdentifier);
    return Results.Ok(await orch.GetJobHistoryAsync(clientFilter, fromUtc, toUtc, printerId, department, search, status, limit ?? 500, ct));
}).RequireAuthorization("ClientOrAdmin");

v1.MapGet("/jobs/{id:guid}", async (Guid id, ClaimsPrincipal user, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var job = await orch.GetJobByIdAsync(id, ct);
    if (job is null) return Results.NotFound(new { message = "Không tìm thấy lệnh in." });

    bool isAdmin = user.IsInRole(AuthRoles.Admin);
    string callerId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    if (!isAdmin && !string.Equals(job.DeviceId, user.FindFirstValue("device_id"), StringComparison.OrdinalIgnoreCase))
    {
        return Results.Forbid();
    }
    return Results.Ok(job);
}).RequireAuthorization("ClientOrAdmin");

v1.MapPost("/jobs/{id:guid}/cancel", async (Guid id, ClaimsPrincipal user, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    bool isAdmin = user.IsInRole(AuthRoles.Admin);
    string clientId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    var (ok, msg, job) = await orch.CancelJobAsync(id, clientId, isAdmin, ct);
    return ok ? Results.Ok(job) : Results.BadRequest(new { message = msg });
}).RequireAuthorization("ClientOrAdmin");

v1.MapPost("/jobs/clear-queue", async (ClearQueueRequest? req, ClaimsPrincipal user, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    bool isAdmin = user.IsInRole(AuthRoles.Admin);
    string clientId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    string callerName = user.Identity?.Name ?? clientId;
    var (statusCode, resp) = await orch.ClearQueueAsync(clientId, callerName, isAdmin, req, ct);
    return statusCode == 200
        ? Results.Ok(resp)
        : Results.Json(resp, statusCode: statusCode);
}).RequireAuthorization("ClientOrAdmin");

v1.MapPost("/jobs/{id:guid}/retry", async (Guid id, ClaimsPrincipal user, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    bool isAdmin = user.IsInRole(AuthRoles.Admin);
    string clientId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    var (ok, msg, job) = await orch.RetryFailedJobAsync(id, clientId, isAdmin, ct);
    return ok ? Results.Ok(job) : Results.BadRequest(new { message = msg });
}).RequireAuthorization("ClientOrAdmin");

v1.MapPost("/jobs/{id:guid}/pause", async (Guid id, bool pause, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var (ok, msg, job) = await orch.PauseOrResumeJobAsync(id, pause, ct);
    return ok ? Results.Ok(job) : Results.BadRequest(new { message = msg });
}).RequireAuthorization("AdminOnly");

v1.MapPost("/jobs/{id:guid}/priority", async (Guid id, ChangeJobPriorityRequest req, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var (ok, msg, job) = await orch.ChangeJobPriorityAsync(id, req.NewPriority, ct);
    return ok ? Results.Ok(job) : Results.BadRequest(new { message = msg });
}).RequireAuthorization("AdminOnly");

v1.MapPost("/jobs/{id:guid}/redirect", async (Guid id, RedirectJobRequest req, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var (ok, msg, job) = await orch.RedirectJobPrinterAsync(id, req, ct);
    return ok ? Results.Ok(job) : Results.BadRequest(new { message = msg });
}).RequireAuthorization("AdminOnly");

v1.MapPost("/jobs/{id:guid}/resolve-unknown", async (Guid id, ResolveUnknownJobRequest req, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var (ok, msg, job) = await orch.ResolveUnknownJobAsync(id, req, ct);
    return ok ? Results.Ok(job) : Results.BadRequest(new { message = msg });
}).RequireAuthorization("AdminOnly");

v1.MapPost("/queue/accepting", async (bool accepting, ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    await orch.SetQueueAcceptingAsync(accepting, ct);
    return Results.Ok(new { accepting });
}).RequireAuthorization("AdminOnly");

// Statistics & Diagnostics
v1.MapGet("/statistics", async (DateTimeOffset? fromUtc, DateTimeOffset? toUtc, ServerCoreOrchestrator orch, CancellationToken ct) =>
    Results.Ok(await orch.ComputeStatisticsAsync(fromUtc, toUtc, ct)))
    .RequireAuthorization("AdminOnly");

v1.MapGet("/diagnostics", async (ServerCoreOrchestrator orch, CancellationToken ct) =>
    Results.Ok(await orch.RunDiagnosticsAndAutoHealAsync(allowAutoHeal: false, ct)))
    .RequireAuthorization("AdminOnly");

v1.MapPost("/diagnostics/restart-spooler", async (ServerCoreOrchestrator orch, CancellationToken ct) =>
{
    var (ok, msg) = await orch.TrySafeRestartSpoolerAsync(null, "Quản trị viên yêu cầu khởi động lại Print Spooler", ct);
    return ok ? Results.Ok(new { message = msg }) : Results.BadRequest(new { message = msg });
}).RequireAuthorization("AdminOnly");

app.Run();

// Expose Program class for WebApplicationFactory Integration Tests
public partial class Program { }
