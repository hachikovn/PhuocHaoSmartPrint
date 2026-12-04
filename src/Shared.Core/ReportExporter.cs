using System.Text;
using MiniExcelLibs;
using Serilog;
using Shared.Contracts;

namespace Shared.Core;

public static class ReportExporter
{
    public static void ExportJobsToCsv(string filePath, IEnumerable<PrintJobDto> jobs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var sb = new StringBuilder();
        sb.AppendLine("JobId,ThoiGianGui,TaiLieu,MayGui,NguoiDung,PhongBan,MayInDich,SoTrangNguon,TrangDuKienIn,TrangThucTe,SoBan,KhoGiay,TrangThai,MoTaLoi");

        foreach (var j in jobs)
        {
            sb.AppendLine(string.Join(",",
                EscapeCsv(j.JobId.ToString()),
                EscapeCsv(j.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")),
                EscapeCsv(j.DocumentName),
                EscapeCsv(j.MachineName),
                EscapeCsv(j.UserName),
                EscapeCsv(j.Department),
                EscapeCsv(j.TargetPrinterName),
                j.SourcePageCount,
                j.ExpectedRenderedPages,
                j.ActualPagesPrinted?.ToString() ?? "N/A",
                j.Copies,
                EscapeCsv(j.PaperName),
                EscapeCsv(j.StatusTextVi),
                EscapeCsv(j.ErrorMessageVi ?? "")));
        }

        // UTF8 with BOM so Excel on Windows renders Vietnamese diacritics properly
        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static void ExportJobsToExcel(string filePath, IEnumerable<PrintJobDto> jobs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var rows = jobs.Select(j => new
        {
            MaLenh = j.JobId.ToString(),
            ThoiGianGui = j.CreatedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss"),
            TenTaiLieu = j.DocumentName,
            MayKhach = j.MachineName,
            NguoiGui = j.UserName,
            PhongBan = j.Department,
            MayInDich = j.TargetPrinterName,
            SoTrangGoc = j.SourcePageCount,
            SoTrangDuKien = j.ExpectedRenderedPages,
            SoTrangThucTe = j.ActualPagesPrinted.HasValue ? j.ActualPagesPrinted.Value.ToString() : "Phần cứng không báo cáo",
            SoBanIn = j.Copies,
            KhoGiay = j.PaperName,
            HuongGiay = j.Orientation == PageOrientationMode.Landscape ? "Ngang" : "Dọc",
            CheDoMau = j.ColorMode == ColorOutputMode.Color ? "In màu" : "Đen trắng",
            TrangThai = j.StatusTextVi,
            GhiChuLoi = j.ErrorMessageVi ?? ""
        }).ToList();

        MiniExcel.SaveAs(filePath, rows, overwriteFile: true);
    }

    private static string EscapeCsv(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}

public static class LoggingConfigurator
{
    public static Serilog.ILogger CreateLogger(string dataRoot, string componentName)
    {
        var logDir = Path.Combine(dataRoot, "Logs");
        Directory.CreateDirectory(logDir);
        var logPath = Path.Combine(logDir, $"{componentName}-.log");

        return new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.AspNetCore.Hosting", Serilog.Events.LogEventLevel.Warning)
            .Enrich.WithProperty("Component", componentName)
            .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] [{Component}] {Message:lj}{NewLine}{Exception}")
            .WriteTo.File(
                logPath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true,
                encoding: Encoding.UTF8,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{Component}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }
}
