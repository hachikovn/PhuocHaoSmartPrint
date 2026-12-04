using System.Buffers.Binary;
using System.Net;
using System.Text;
using Serilog;
using Shared.Contracts;
using Shared.Core;

namespace Client.VirtualPrinter;

/// <summary>
/// Secondary RFC 8011 IPP 1.1/2.0 loopback capture provider (http://127.0.0.1:16631/ipp/print)
/// compatible with Windows's inbox "Microsoft IPP Class Driver" as a zero-driver fallback.
/// </summary>
public sealed class IppLoopbackCaptureProvider : IPrintCaptureProvider
{
    private readonly string _spoolDirectory;
    private readonly string _deviceId;
    private readonly int _port;
    private readonly ILogger _logger;
    private HttpListener? _httpListener;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public string ProviderName => "IppLoopbackCaptureProvider";
    public bool IsRunning => _cts is not null && !_cts.IsCancellationRequested;
    public event Func<CapturedJobMetadataDto, Task>? JobCaptured;

    public IppLoopbackCaptureProvider(
        string spoolDirectory,
        string deviceId,
        ILogger logger,
        int port = BrandConstants.VirtualPrinterIppPort)
    {
        _spoolDirectory = AppPaths.EnsureRestrictedDirectory(spoolDirectory);
        _deviceId = deviceId;
        _port = port;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken ct = default)
    {
        if (IsRunning) return Task.CompletedTask;

        _cts = new CancellationTokenSource();
        _httpListener = new HttpListener();
        _httpListener.Prefixes.Add($"http://127.0.0.1:{_port}/ipp/print/");
        _httpListener.Prefixes.Add($"http://localhost:{_port}/ipp/print/");
        _httpListener.Start();
        _loopTask = Task.Run(() => ListenLoopAsync(_cts.Token), CancellationToken.None);

        _logger.Information("IPP Fallback Virtual Printer đang lắng nghe tại http://127.0.0.1:{Port}/ipp/print/", _port);
        return Task.CompletedTask;
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _httpListener is { IsListening: true })
        {
            try
            {
                var context = await _httpListener.GetContextAsync().WaitAsync(ct);
                _ = Task.Run(() => HandleIppRequestAsync(context, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
            }
        }
    }

    private async Task HandleIppRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            using var ms = new MemoryStream();
            await ctx.Request.InputStream.CopyToAsync(ms, ct);
            var body = ms.ToArray();

            if (body.Length < 8)
            {
                ctx.Response.StatusCode = 400;
                ctx.Response.Close();
                return;
            }

            byte verMajor = body[0];
            byte verMinor = body[1];
            ushort opId = BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(2, 2));
            int reqId = BinaryPrimitives.ReadInt32BigEndian(body.AsSpan(4, 4));

            var (endOfAttrsOffset, jobName, userName) = ParseIppAttributes(body);

            // 0x0002 = Print-Job, 0x0006 = Send-Document
            if (opId is 0x0002 or 0x0006 && endOfAttrsOffset > 0 && endOfAttrsOffset < body.Length)
            {
                var pdfSlice = body.AsMemory(endOfAttrsOffset);
                var jobId = Guid.NewGuid();
                var pdfPath = AppPaths.EnsureSafeChildPath(_spoolDirectory, $"{jobId:N}.pdf");
                await File.WriteAllBytesAsync(pdfPath, pdfSlice, ct);

                var (valid, _) = Sha256Helper.ValidatePdfFile(pdfPath);
                if (valid)
                {
                    var sha = await Sha256Helper.ComputeFileSha256Async(pdfPath, ct);
                    var info = PdfDocumentService.InspectPdf(pdfPath);
                    var resolvedUser = string.IsNullOrWhiteSpace(userName) ? Environment.UserName : userName;

                    var captured = new CapturedJobMetadataDto(
                        jobId,
                        _deviceId,
                        resolvedUser,
                        SpoolerJobMetadataWatcher.ResolveUserSessionId(resolvedUser),
                        Environment.MachineName,
                        string.IsNullOrWhiteSpace(jobName) ? "Tài liệu IPP" : jobName,
                        pdfPath,
                        pdfSlice.Length,
                        sha,
                        info.PageCount,
                        info.FirstPageWidthMm,
                        info.FirstPageHeightMm,
                        info.SourceOrientation,
                        DateTimeOffset.UtcNow);

                    if (JobCaptured is not null)
                        await JobCaptured.Invoke(captured);
                }
            }

            var respBytes = BuildMinimalIppSuccessResponse(verMajor, verMinor, reqId, _port);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/ipp";
            ctx.Response.ContentLength64 = respBytes.Length;
            await ctx.Response.OutputStream.WriteAsync(respBytes, ct);
            ctx.Response.Close();
        }
        catch
        {
            try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
        }
    }

    private static (int EndOfAttributesOffset, string? JobName, string? RequestingUser) ParseIppAttributes(byte[] data)
    {
        int idx = 8;
        string? jobName = null;
        string? userName = null;

        while (idx < data.Length)
        {
            byte tag = data[idx++];
            if (tag == 0x03) // end-of-attributes-tag
                return (idx, jobName, userName);

            if (tag <= 0x0F) // delimiter tag
                continue;

            if (idx + 2 > data.Length) break;
            int nameLen = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(idx, 2));
            idx += 2;
            if (idx + nameLen > data.Length) break;
            var name = nameLen > 0 ? Encoding.UTF8.GetString(data, idx, nameLen) : "";
            idx += nameLen;

            if (idx + 2 > data.Length) break;
            int valLen = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(idx, 2));
            idx += 2;
            if (idx + valLen > data.Length) break;

            if (name == "job-name")
                jobName = Encoding.UTF8.GetString(data, idx, valLen);
            else if (name == "requesting-user-name")
                userName = Encoding.UTF8.GetString(data, idx, valLen);

            idx += valLen;
        }

        return (-1, jobName, userName);
    }

    private static byte[] BuildMinimalIppSuccessResponse(byte major, byte minor, int requestId, int port)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(major);
        ms.WriteByte(minor);
        Span<byte> s2 = stackalloc byte[2];
        Span<byte> s4 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(s2, 0x0000); // successful-ok
        ms.Write(s2);
        BinaryPrimitives.WriteInt32BigEndian(s4, requestId);
        ms.Write(s4);

        // Operation attributes group (0x01)
        ms.WriteByte(0x01);
        WriteIppAttr(ms, 0x47, "attributes-charset", "utf-8");
        WriteIppAttr(ms, 0x48, "attributes-natural-language", "vi-vn");

        // Printer attributes group (0x04)
        ms.WriteByte(0x04);
        WriteIppAttr(ms, 0x45, "printer-uri-supported", $"ipp://127.0.0.1:{port}/ipp/print");
        WriteIppAttr(ms, 0x42, "printer-name", BrandConstants.VirtualPrinterName);
        WriteIppAttr(ms, 0x49, "document-format-default", "application/pdf");
        WriteIppAttr(ms, 0x49, "document-format-supported", "application/pdf");
        WriteIppIntAttr(ms, 0x23, "printer-state", 3); // idle

        // End of attributes (0x03)
        ms.WriteByte(0x03);
        return ms.ToArray();
    }

    private static void WriteIppAttr(Stream s, byte valueTag, string name, string val)
    {
        s.WriteByte(valueTag);
        var nb = Encoding.UTF8.GetBytes(name);
        var vb = Encoding.UTF8.GetBytes(val);
        Span<byte> b2 = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b2, (ushort)nb.Length);
        s.Write(b2);
        s.Write(nb);
        BinaryPrimitives.WriteUInt16BigEndian(b2, (ushort)vb.Length);
        s.Write(b2);
        s.Write(vb);
    }

    private static void WriteIppIntAttr(Stream s, byte valueTag, string name, int val)
    {
        s.WriteByte(valueTag);
        var nb = Encoding.UTF8.GetBytes(name);
        Span<byte> b2 = stackalloc byte[2];
        Span<byte> b4 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(b2, (ushort)nb.Length);
        s.Write(b2);
        s.Write(nb);
        BinaryPrimitives.WriteUInt16BigEndian(b2, 4);
        s.Write(b2);
        BinaryPrimitives.WriteInt32BigEndian(b4, val);
        s.Write(b4);
    }

    public Task<(bool Healthy, string StatusVi)> CheckHealthAsync(CancellationToken ct = default) =>
        Task.FromResult((IsRunning, IsRunning ? $"Cổng IPP dự phòng {_port} đang sẵn sàng." : "Cổng IPP dự phòng đang dừng."));

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (_cts is null) return;
        await _cts.CancelAsync();
        try { _httpListener?.Stop(); _httpListener?.Close(); } catch { }
        if (_loopTask is not null)
        {
            try { await _loopTask; } catch { }
        }
        _cts.Dispose();
        _cts = null;
        _httpListener = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
