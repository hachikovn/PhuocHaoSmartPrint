using Shared.Contracts;

namespace Client.VirtualPrinter;

public interface IPrintCaptureProvider : IAsyncDisposable
{
    string ProviderName { get; }
    bool IsRunning { get; }
    event Func<CapturedJobMetadataDto, Task>? JobCaptured;

    Task StartAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task<(bool Healthy, string StatusVi)> CheckHealthAsync(CancellationToken ct = default);
}
