using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Shared.Contracts;

namespace Shared.Networking;

public sealed class NamedPipeIpcServer : IDisposable
{
    private readonly string _pipeName;
    private readonly Func<IpcEnvelopeDto, Task<IpcEnvelopeDto?>> _handler;
    private readonly List<NamedPipeServerStream> _connectedClients = new();
    private readonly object _clientsLock = new();
    private CancellationTokenSource? _cts;

    public NamedPipeIpcServer(string pipeName, Func<IpcEnvelopeDto, Task<IpcEnvelopeDto?>> handler)
    {
        _pipeName = pipeName;
        _handler = handler;
    }

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        for (int i = 0; i < 4; i++)
        {
            _ = Task.Run(() => AcceptWorkerLoopAsync(_cts.Token));
        }
    }

    private async Task AcceptWorkerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? serverStream = null;
            try
            {
                serverStream = CreateSecureServerPipe(_pipeName);
                await serverStream.WaitForConnectionAsync(ct);

                lock (_clientsLock)
                {
                    _connectedClients.Add(serverStream);
                }

                await HandleClientLoopAsync(serverStream, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
            finally
            {
                if (serverStream is not null)
                {
                    lock (_clientsLock)
                    {
                        _connectedClients.Remove(serverStream);
                    }
                    try { serverStream.Dispose(); } catch { }
                }
            }
        }
    }

    private async Task HandleClientLoopAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
        while (pipe.IsConnected && !ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break;

            var req = JsonSerializer.Deserialize<IpcEnvelopeDto>(line);
            if (req is null) continue;

            var resp = await _handler(req);
            if (resp is not null && pipe.IsConnected)
            {
                await WriteEnvelopeAsync(pipe, resp, ct);
            }
        }
    }

    public async Task BroadcastAsync(IpcEnvelopeDto envelope, CancellationToken ct = default)
    {
        List<NamedPipeServerStream> snapshot;
        lock (_clientsLock)
        {
            snapshot = _connectedClients.Where(c => c.IsConnected).ToList();
        }

        foreach (var pipe in snapshot)
        {
            try
            {
                await WriteEnvelopeAsync(pipe, envelope, ct);
            }
            catch
            {
                // Disconnected subscriber will be cleaned up by its reader loop
            }
        }
    }

    private static async Task WriteEnvelopeAsync(PipeStream pipe, IpcEnvelopeDto envelope, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope) + "\n");
        await pipe.WriteAsync(bytes, ct);
        await pipe.FlushAsync(ct);
    }

    private static NamedPipeServerStream CreateSecureServerPipe(string pipeName)
    {
        if (OperatingSystem.IsWindows())
        {
            var ps = new PipeSecurity();
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            ps.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));

            return NamedPipeServerStreamAcl.Create(
                pipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                inBufferSize: 16384,
                outBufferSize: 16384,
                ps);
        }

        return new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        lock (_clientsLock)
        {
            foreach (var c in _connectedClients)
            {
                try { c.Dispose(); } catch { }
            }
            _connectedClients.Clear();
        }
        _cts?.Dispose();
        _cts = null;
    }
}

public static class NamedPipeIpcClient
{
    public static async Task<IpcEnvelopeDto?> SendRequestAsync(
        string pipeName,
        IpcEnvelopeDto request,
        int timeoutMs = 2500,
        CancellationToken ct = default)
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(timeoutMs, ct);

        var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request) + "\n");
        await client.WriteAsync(payload, ct);
        await client.FlushAsync(ct);

        using var reader = new StreamReader(client, Encoding.UTF8, false, 8192, leaveOpen: true);
        var line = await reader.ReadLineAsync(ct);
        return line is null ? null : JsonSerializer.Deserialize<IpcEnvelopeDto>(line);
    }
}
