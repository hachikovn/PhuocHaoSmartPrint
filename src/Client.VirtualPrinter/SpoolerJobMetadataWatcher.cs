using System.Diagnostics;
using System.Runtime.InteropServices;
using Shared.Contracts;

namespace Client.VirtualPrinter;

public sealed record SpooledJobHint(
    int WindowsJobId,
    string UserName,
    int SessionId,
    string DocumentName,
    DateTimeOffset ObservedAtUtc);

public sealed class SpoolerJobMetadataWatcher
{
    private readonly string _printerName;

    public SpoolerJobMetadataWatcher(string printerName = BrandConstants.VirtualPrinterName)
    {
        _printerName = printerName;
    }

    public SpooledJobHint? TryReadActiveOrRecentJob()
    {
        if (!OpenPrinterW(_printerName, out var hPrinter, IntPtr.Zero) || hPrinter == IntPtr.Zero)
            return null;

        try
        {
            EnumJobsW(hPrinter, 0, 32, 1, IntPtr.Zero, 0, out var needed, out _);
            if (needed == 0)
                return null;

            var buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!EnumJobsW(hPrinter, 0, 32, 1, buffer, needed, out _, out var returned) || returned == 0)
                    return null;

                int stride = Marshal.SizeOf<JOB_INFO_1W>();
                JOB_INFO_1W? chosen = null;

                for (int i = 0; i < returned; i++)
                {
                    var item = Marshal.PtrToStructure<JOB_INFO_1W>(IntPtr.Add(buffer, i * stride));
                    // Prefer the job currently printing (0x00000010 = JOB_STATUS_PRINTING) or spooling (0x00000008)
                    if ((item.Status & 0x10) != 0)
                    {
                        chosen = item;
                        break;
                    }
                    chosen ??= item;
                }

                if (chosen is null)
                    return null;

                var user = string.IsNullOrWhiteSpace(chosen.Value.pUserName)
                    ? Environment.UserName
                    : chosen.Value.pUserName;

                var doc = string.IsNullOrWhiteSpace(chosen.Value.pDocument)
                    ? "Tài liệu in"
                    : CleanDocumentTitle(chosen.Value.pDocument);

                int sessionId = ResolveUserSessionId(user);
                return new SpooledJobHint((int)chosen.Value.JobId, user, sessionId, doc, DateTimeOffset.UtcNow);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            ClosePrinter(hPrinter);
        }
    }

    public static string CleanDocumentTitle(string rawTitle)
    {
        var trimmed = rawTitle.Trim();
        string[] suffixes =
        {
            " - Microsoft Word", " - Word",
            " - Microsoft Excel", " - Excel",
            " - Microsoft PowerPoint", " - PowerPoint",
            " - Google Chrome", " - Microsoft Edge",
            " - Notepad"
        };
        foreach (var suffix in suffixes)
        {
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && trimmed.Length > suffix.Length)
            {
                trimmed = trimmed[..^suffix.Length].Trim();
                break;
            }
        }
        return string.IsNullOrWhiteSpace(trimmed) ? "Tài liệu in" : trimmed;
    }

    public static int ResolveUserSessionId(string userName)
    {
        try
        {
            if (WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out var pSessionInfo, out var count) && pSessionInfo != IntPtr.Zero)
            {
                try
                {
                    int dataSize = Marshal.SizeOf<WTS_SESSION_INFOW>();
                    for (int i = 0; i < count; i++)
                    {
                        var si = Marshal.PtrToStructure<WTS_SESSION_INFOW>(IntPtr.Add(pSessionInfo, i * dataSize));
                        if (si.State != 0) // 0 = WTSActive
                            continue;

                        if (WTSQuerySessionInformationW(IntPtr.Zero, si.SessionId, 5, out var pBuffer, out _) && pBuffer != IntPtr.Zero)
                        {
                            try
                            {
                                var sessionUser = Marshal.PtrToStringUni(pBuffer);
                                if (string.Equals(sessionUser, userName, StringComparison.OrdinalIgnoreCase))
                                    return si.SessionId;
                            }
                            finally
                            {
                                WTSFreeMemory(pBuffer);
                            }
                        }
                    }
                }
                finally
                {
                    WTSFreeMemory(pSessionInfo);
                }
            }
        }
        catch
        {
            // Fallback to current process session ID
        }

        using var current = Process.GetCurrentProcess();
        return current.SessionId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct JOB_INFO_1W
    {
        public uint JobId;
        public string pPrinterName;
        public string pMachineName;
        public string pUserName;
        public string pDocument;
        public string pDatatype;
        public string pStatus;
        public uint Status;
        public uint Priority;
        public uint Position;
        public uint TotalPages;
        public uint PagesPrinted;
        public SYSTEMTIME Submitted;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WTS_SESSION_INFOW
    {
        public int SessionId;
        public string pWinStationName;
        public int State;
    }

    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinterW(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", EntryPoint = "EnumJobsW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumJobsW(IntPtr hPrinter, uint firstJob, uint noJobs, uint level, IntPtr pJob, uint cbBuf, out uint pcbNeeded, out uint pcReturned);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr hServer, int reserved, int version, out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(IntPtr hServer, int sessionId, int wtsInfoClass, out IntPtr ppBuffer, out uint pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);
}
