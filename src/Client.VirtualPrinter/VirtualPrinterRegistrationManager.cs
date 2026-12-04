using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Shared.Contracts;

namespace Client.VirtualPrinter;

public sealed record VirtualPrinterStatusReport(
    bool IsRegistered,
    bool SpoolerRunning,
    bool DriverInstalled,
    bool PortConfigured,
    string CurrentPortName,
    string DriverName,
    string MessageVi);

public static class VirtualPrinterRegistrationManager
{
    public const string InboxPdfDriverName = "Microsoft Print To PDF";

    public static VirtualPrinterStatusReport InspectRegistration(
        string printerName = BrandConstants.VirtualPrinterName,
        string expectedPortName = BrandConstants.VirtualPrinterTcpPortName)
    {
        bool spoolerRunning = IsSpoolerRunning();
        if (!spoolerRunning)
        {
            return new VirtualPrinterStatusReport(
                false, false, false, false, "", "",
                "Dịch vụ Windows Print Spooler đang dừng. Vui lòng bật lại Print Spooler.");
        }

        if (!OpenPrinterW(printerName, out var hPrinter, IntPtr.Zero) || hPrinter == IntPtr.Zero)
        {
            return new VirtualPrinterStatusReport(
                false, true, false, false, "", "",
                $"Máy in ảo '{printerName}' chưa được đăng ký trong Windows.");
        }

        try
        {
            GetPrinterW(hPrinter, 2, IntPtr.Zero, 0, out var needed);
            if (needed == 0)
            {
                return new VirtualPrinterStatusReport(false, true, false, false, "", "", "Không thể đọc cấu hình máy in ảo.");
            }

            var buf = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!GetPrinterW(hPrinter, 2, buf, needed, out _))
                {
                    return new VirtualPrinterStatusReport(false, true, false, false, "", "", "Lỗi khi truy vấn thông tin máy in ảo.");
                }

                var info = Marshal.PtrToStructure<PRINTER_INFO_2_MIN>(buf);
                bool portOk = string.Equals(info.pPortName, expectedPortName, StringComparison.OrdinalIgnoreCase);
                bool drvOk = !string.IsNullOrWhiteSpace(info.pDriverName);
                string msg = portOk
                    ? $"Máy in ảo '{printerName}' đã đăng ký hợp lệ ({info.pDriverName} -> {info.pPortName})."
                    : $"Máy in ảo '{printerName}' đang trỏ sai cổng ({info.pPortName} thay vì {expectedPortName}).";

                return new VirtualPrinterStatusReport(portOk && drvOk, true, drvOk, portOk, info.pPortName ?? "", info.pDriverName ?? "", msg);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        finally
        {
            ClosePrinter(hPrinter);
        }
    }

    public static async Task<(bool Success, string MessageVi)> EnsureRegisteredAsync(
        string printerName = BrandConstants.VirtualPrinterName,
        string portName = BrandConstants.VirtualPrinterTcpPortName,
        int tcpPort = BrandConstants.VirtualPrinterTcpPort,
        CancellationToken ct = default)
    {
        var current = InspectRegistration(printerName, portName);
        if (current.IsRegistered)
            return (true, current.MessageVi);

        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $portName = '{{portName}}'
            $printerName = '{{printerName}}'
            $driverName = '{{InboxPdfDriverName}}'

            if (-not (Get-PrinterDriver -Name $driverName -ErrorAction SilentlyContinue)) {
                Add-PrinterDriver -Name $driverName -ErrorAction Stop
            }

            if (-not (Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue)) {
                Add-PrinterPort -Name $portName -PrinterHostAddress '127.0.0.1' -PortNumber {{tcpPort}} -ErrorAction Stop
            }

            $existing = Get-Printer -Name $printerName -ErrorAction SilentlyContinue
            if ($existing) {
                Set-Printer -Name $printerName -PortName $portName -Shared:$false -ErrorAction Stop
            } else {
                Add-Printer -Name $printerName -DriverName $driverName -PortName $portName -Shared:$false -ErrorAction Stop
            }
            """;

        var (exitCode, output) = await RunPowerShellAsync(script, ct);
        if (exitCode != 0)
            return (false, $"Không thể đăng ký máy in ảo '{printerName}': {output}");

        var after = InspectRegistration(printerName, portName);
        return (after.IsRegistered, after.MessageVi);
    }

    public static async Task<(bool Success, string MessageVi)> UninstallVirtualPrinterOnlyAsync(
        string printerName = BrandConstants.VirtualPrinterName,
        string portName = BrandConstants.VirtualPrinterTcpPortName,
        CancellationToken ct = default)
    {
        // Strictly removes ONLY Phước Hào's virtual printer queue and dedicated port; never touches any driver or other printer!
        var script = $$"""
            $ErrorActionPreference = 'SilentlyContinue'
            if (Get-Printer -Name '{{printerName}}') {
                Remove-Printer -Name '{{printerName}}' -Confirm:$false
            }
            if (Get-PrinterPort -Name '{{portName}}') {
                Remove-PrinterPort -Name '{{portName}}' -Confirm:$false
            }
            """;

        var (exitCode, output) = await RunPowerShellAsync(script, ct);
        return exitCode == 0
            ? (true, $"Đã gỡ sạch máy in ảo '{printerName}' và cổng '{portName}', giữ nguyên toàn bộ máy in khác của Windows.")
            : (false, output);
    }

    public static bool SetAsWindowsDefaultPrinter(string printerName = BrandConstants.VirtualPrinterName) =>
        SetDefaultPrinterW(printerName);

    public static bool IsSpoolerRunning()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var sc = new ServiceController("Spooler");
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunPowerShellAsync(string script, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);

        using var proc = Process.Start(psi)!;
        var stdOut = await proc.StandardOutput.ReadToEndAsync(ct);
        var stdErr = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        var combined = string.IsNullOrWhiteSpace(stdErr) ? stdOut.Trim() : $"{stdOut} {stdErr}".Trim();
        return (proc.ExitCode, combined);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PRINTER_INFO_2_MIN
    {
        public string? pServerName;
        public string? pPrinterName;
        public string? pShareName;
        public string? pPortName;
        public string? pDriverName;
        public string? pComment;
        public string? pLocation;
        public IntPtr pDevMode;
        public string? pSepFile;
        public string? pPrintProcessor;
        public string? pDatatype;
        public string? pParameters;
        public IntPtr pSecurityDescriptor;
        public uint Attributes;
        public uint Priority;
        public uint DefaultPriority;
        public uint StartTime;
        public uint UntilTime;
        public uint Status;
        public uint cJobs;
        public uint AveragePPM;
    }

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinterW(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

    [DllImport("winspool.drv", EntryPoint = "GetPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetPrinterW(IntPtr hPrinter, uint level, IntPtr pPrinter, uint cbBuf, out uint pcbNeeded);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", EntryPoint = "SetDefaultPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDefaultPrinterW(string pszPrinter);
}
