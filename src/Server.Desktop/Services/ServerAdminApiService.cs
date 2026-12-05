using System.Diagnostics;
using System.IO;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Shared.Contracts;
using Shared.Core;
using Shared.Networking;

namespace Server.Desktop.Services;

public sealed class ServerAdminApiService : IAsyncDisposable
{
    private PinnedServerHttpClient? _client;
    private HubConnection? _hub;

    public string BaseUrl { get; private set; } = $"https://127.0.0.1:{BrandConstants.DefaultServerHttpsPort}";
    public bool IsConnected { get; private set; }

    public event Action<PrintJobDto>? JobUpdated;
    public event Action<IReadOnlyList<PrinterInfoDto>>? PrintersUpdated;
    public event Action<IReadOnlyList<ClientNodeDto>>? ClientsUpdated;
    public event Action<ServerInfoDto>? ServerHealthUpdated;
    public event Action<ClearQueueResponse>? QueueCleared;

    public async Task<(bool Ok, string MessageVi)> EnsureConnectedAsync(CancellationToken ct = default)
    {
        if (await TryConnectExistingAsync(ct))
            return (true, "Đã kết nối dịch vụ Phước Hào Print Server.");

        // Attempt to start background Server.Service daemon if present in sibling/current folder
        TryLaunchBackgroundServerDaemon();

        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(500, ct);
            if (await TryConnectExistingAsync(ct))
                return (true, "Đã khởi động và kết nối dịch vụ Phước Hào Print Server.");
        }

        return (false, "Chưa kết nối được dịch vụ nền Server.Service (Kiểm tra dịch vụ PhuocHaoPrintServerSvc).");
    }

    private async Task<bool> TryConnectExistingAsync(CancellationToken ct)
    {
        try
        {
            // 1. Load LocalMachine-scoped admin token written by PhuocHaoPrintServerSvc (with fallback to dev path)
            var bridgeTokenPath = Path.Combine(AppPaths.GetServerMachineBridgeDirectory(), "admin-local.machine.token");
            var adminToken = DpapiSecretStore.LoadMachineSecret(bridgeTokenPath);

            if (string.IsNullOrWhiteSpace(adminToken))
            {
                var devTokenPath = Path.Combine(AppPaths.GetServerDataRoot(), "Security", "admin-local.token");
                adminToken = DpapiSecretStore.LoadSecret(devTokenPath);
            }

            if (string.IsNullOrWhiteSpace(adminToken))
                return false;

            // 2. Discover & verify local Kestrel TLS certificate SHA-256 thumbprint directly from 127.0.0.1:5443
            var (reachable, thumbprint, _, _) = await PinnedServerHttpClient.ProbeServerForPairingAsync(BaseUrl, ct);
            if (!reachable || string.IsNullOrWhiteSpace(thumbprint))
                return false;

            _client?.Dispose();
            _client = new PinnedServerHttpClient(BaseUrl, thumbprint, adminToken, TimeSpan.FromSeconds(15));

            // 3. Verify Admin token actually authenticates against an Admin-only endpoint!
            using var checkResp = await _client.RawClient.GetAsync("api/v1/pairing-codes", ct);
            if (!checkResp.IsSuccessStatusCode)
                return false;

            if (_hub is not null)
            {
                try { await _hub.DisposeAsync(); } catch { }
            }

            _hub = _client.BuildSignalRConnection(adminToken);
            _hub.On<PrintJobDto>("JobUpdated", j => JobUpdated?.Invoke(j));
            _hub.On<List<PrinterInfoDto>>("PrintersUpdated", list => PrintersUpdated?.Invoke(list));
            _hub.On<List<ClientNodeDto>>("ClientsUpdated", list => ClientsUpdated?.Invoke(list));
            _hub.On<ServerInfoDto>("ServerHealthUpdated", s => ServerHealthUpdated?.Invoke(s));
            _hub.On<ClearQueueResponse>("QueueCleared", r => QueueCleared?.Invoke(r));

            try { await _hub.StartAsync(ct); } catch { }
            IsConnected = true;
            return true;
        }
        catch
        {
            IsConnected = false;
            return false;
        }
    }

    public static bool TryLaunchBackgroundServerDaemon()
    {
        try
        {
            var baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "PhuocHao.PrintServer.Service.exe"),
                Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\..\Server.Service\bin\Debug\net10.0-windows\PhuocHao.PrintServer.Service.exe")),
                Path.GetFullPath(Path.Combine(baseDir, @"..\..\..\..\Server.Service\bin\Release\net10.0-windows\PhuocHao.PrintServer.Service.exe"))
            };

            var exe = candidates.FirstOrDefault(File.Exists);
            if (exe is null) return false;

            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ServerInfoDto?> GetServerInfoAsync(CancellationToken ct = default) =>
        _client is null ? null : await _client.RawClient.GetFromJsonAsync<ServerInfoDto>("api/v1/server/info", ct);

    public async Task<List<PrinterInfoDto>> GetAllPrintersAsync(CancellationToken ct = default) =>
        _client is null ? new() : (await _client.RawClient.GetFromJsonAsync<List<PrinterInfoDto>>("api/v1/printers?includeAll=true", ct) ?? new());

    public async Task<List<PrinterInfoDto>> RefreshPrintersAsync(CancellationToken ct = default)
    {
        if (_client is null) return new();
        using var resp = await _client.RawClient.PostAsync("api/v1/printers/refresh", null, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadFromJsonAsync<List<PrinterInfoDto>>(cancellationToken: ct) ?? new();
    }

    public async Task<bool> SavePrinterConfigAsync(string printerId, UpdatePrinterConfigRequest req, CancellationToken ct = default)
    {
        if (_client is null) return false;
        using var resp = await _client.RawClient.PutAsJsonAsync($"api/v1/printers/{printerId}", req, ct);
        return resp.IsSuccessStatusCode;
    }

    public async Task<(bool Ok, string Message)> PrintTestPageAsync(string printerId, CancellationToken ct = default)
    {
        if (_client is null) return (false, "Chưa kết nối dịch vụ Server.");
        using var resp = await _client.RawClient.PostAsync($"api/v1/printers/{printerId}/test-print", null, ct);
        var txt = await resp.Content.ReadAsStringAsync(ct);
        return (resp.IsSuccessStatusCode, ExtractMessage(txt));
    }

    public async Task<(bool Ok, string Message)> PausePrinterAsync(string printerId, bool pause, CancellationToken ct = default)
    {
        if (_client is null) return (false, "Chưa kết nối dịch vụ Server.");
        using var resp = await _client.RawClient.PostAsync($"api/v1/printers/{printerId}/pause?pause={pause}", null, ct);
        var txt = await resp.Content.ReadAsStringAsync(ct);
        return (resp.IsSuccessStatusCode, ExtractMessage(txt));
    }

    public async Task<List<ClientNodeDto>> GetClientsAsync(CancellationToken ct = default) =>
        _client is null ? new() : (await _client.RawClient.GetFromJsonAsync<List<ClientNodeDto>>("api/v1/clients", ct) ?? new());

    public async Task<bool> UpdateClientAsync(string clientId, UpdateClientNodeRequest req, CancellationToken ct = default)
    {
        if (_client is null) return false;
        using var resp = await _client.RawClient.PutAsJsonAsync($"api/v1/clients/{clientId}", req, ct);
        return resp.IsSuccessStatusCode;
    }

    public async Task<(bool Ok, string Message)> RevokeClientAsync(string clientId, CancellationToken ct = default)
    {
        if (_client is null) return (false, "Chưa kết nối Server.");
        using var resp = await _client.RawClient.PostAsync($"api/v1/clients/{clientId}/revoke", null, ct);
        return (resp.IsSuccessStatusCode, ExtractMessage(await resp.Content.ReadAsStringAsync(ct)));
    }

    public async Task<List<PairingCodeDto>> GetPairingCodesAsync(CancellationToken ct = default) =>
        _client is null ? new() : (await _client.RawClient.GetFromJsonAsync<List<PairingCodeDto>>("api/v1/pairing-codes", ct) ?? new());

    public async Task<PairingCodeDto?> CreatePairingCodeAsync(string department, int validMinutes = 60, CancellationToken ct = default)
    {
        if (_client is null) return null;
        using var resp = await _client.RawClient.PostAsJsonAsync("api/v1/pairing-codes", new CreatePairingCodeRequest(department, validMinutes), ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<PairingCodeDto>(cancellationToken: ct);
    }

    public async Task<List<PrintJobDto>> GetActiveQueueAsync(CancellationToken ct = default) =>
        _client is null ? new() : (await _client.RawClient.GetFromJsonAsync<List<PrintJobDto>>("api/v1/jobs", ct) ?? new());

    public async Task<List<PrintJobDto>> GetHistoryAsync(DateTimeOffset? fromUtc, string? search, CancellationToken ct = default)
    {
        if (_client is null) return new();
        var q = new List<string> { "limit=500" };
        if (fromUtc.HasValue) q.Add($"fromUtc={Uri.EscapeDataString(fromUtc.Value.ToString("O"))}");
        if (!string.IsNullOrWhiteSpace(search)) q.Add($"search={Uri.EscapeDataString(search)}");
        return await _client.RawClient.GetFromJsonAsync<List<PrintJobDto>>($"api/v1/jobs/history?{string.Join("&", q)}", ct) ?? new();
    }

    public async Task<bool> CancelJobAsync(Guid jobId, CancellationToken ct = default)
    {
        if (_client is null) return false;
        using var resp = await _client.RawClient.PostAsync($"api/v1/jobs/{jobId}/cancel", null, ct);
        return resp.IsSuccessStatusCode;
    }

    public async Task<ClearQueueResponse?> ClearQueueAsync(string? targetClientId = null, CancellationToken ct = default)
    {
        if (_client is null) return null;
        using var resp = await _client.RawClient.PostAsJsonAsync(
            "api/v1/jobs/clear-queue",
            new ClearQueueRequest(targetClientId, "Quản trị viên yêu cầu dọn hàng chờ"),
            ct);
        if (!resp.IsSuccessStatusCode) return null;
        return await resp.Content.ReadFromJsonAsync<ClearQueueResponse>(cancellationToken: ct);
    }

    public async Task<bool> PauseOrResumeJobAsync(Guid jobId, bool pause, CancellationToken ct = default)
    {
        if (_client is null) return false;
        using var resp = await _client.RawClient.PostAsync($"api/v1/jobs/{jobId}/pause?pause={pause}", null, ct);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> ChangeJobPriorityAsync(Guid jobId, int priority, CancellationToken ct = default)
    {
        if (_client is null) return false;
        using var resp = await _client.RawClient.PostAsJsonAsync($"api/v1/jobs/{jobId}/priority", new ChangeJobPriorityRequest(priority), ct);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> RetryJobAsync(Guid jobId, CancellationToken ct = default)
    {
        if (_client is null) return false;
        using var resp = await _client.RawClient.PostAsync($"api/v1/jobs/{jobId}/retry", null, ct);
        return resp.IsSuccessStatusCode;
    }

    public async Task<(bool Ok, string Message)> RedirectJobAsync(Guid jobId, string targetPrinterId, CancellationToken ct = default)
    {
        if (_client is null) return (false, "Chưa kết nối Server.");
        using var resp = await _client.RawClient.PostAsJsonAsync($"api/v1/jobs/{jobId}/redirect", new RedirectJobRequest(targetPrinterId, true), ct);
        return (resp.IsSuccessStatusCode, ExtractMessage(await resp.Content.ReadAsStringAsync(ct)));
    }

    public async Task<bool> ResolveUnknownJobAsync(Guid jobId, string resolution, CancellationToken ct = default)
    {
        if (_client is null) return false;
        using var resp = await _client.RawClient.PostAsJsonAsync($"api/v1/jobs/{jobId}/resolve-unknown", new ResolveUnknownJobRequest(resolution, Environment.UserName), ct);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> SetAcceptingJobsAsync(bool accepting, CancellationToken ct = default)
    {
        if (_client is null) return false;
        using var resp = await _client.RawClient.PostAsync($"api/v1/queue/accepting?accepting={accepting}", null, ct);
        return resp.IsSuccessStatusCode;
    }

    public async Task<StatisticsSummaryDto?> GetStatisticsAsync(DateTimeOffset? fromUtc, CancellationToken ct = default)
    {
        if (_client is null) return null;
        var url = fromUtc.HasValue
            ? $"api/v1/statistics?fromUtc={Uri.EscapeDataString(fromUtc.Value.ToString("O"))}"
            : "api/v1/statistics";
        return await _client.RawClient.GetFromJsonAsync<StatisticsSummaryDto>(url, ct);
    }

    public async Task<DiagnosticReportDto?> RunDiagnosticsAsync(CancellationToken ct = default) =>
        _client is null ? null : await _client.RawClient.GetFromJsonAsync<DiagnosticReportDto>("api/v1/diagnostics", ct);

    public async Task<(bool Ok, string Message)> RestartSpoolerAsync(CancellationToken ct = default)
    {
        if (_client is null) return (false, "Chưa kết nối Server.");
        using var resp = await _client.RawClient.PostAsync("api/v1/diagnostics/restart-spooler", null, ct);
        return (resp.IsSuccessStatusCode, ExtractMessage(await resp.Content.ReadAsStringAsync(ct)));
    }

    private static string ExtractMessage(string jsonOrRaw)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonOrRaw);
            if (doc.RootElement.TryGetProperty("message", out var msg))
                return msg.GetString() ?? jsonOrRaw;
        }
        catch { }
        return jsonOrRaw;
    }

    public async ValueTask DisposeAsync()
    {
        if (_hub is not null) await _hub.DisposeAsync();
        _client?.Dispose();
    }
}
