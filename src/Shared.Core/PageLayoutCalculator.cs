using Shared.Contracts;

namespace Shared.Core;

public sealed record ComputedPagePlacement(
    double PaperWidthMm,
    double PaperHeightMm,
    double PrintableLeftMm,
    double PrintableTopMm,
    double PrintableWidthMm,
    double PrintableHeightMm,
    double DestLeftMm,
    double DestTopMm,
    double DestWidthMm,
    double DestHeightMm,
    bool RotateSource90Degrees,
    double EffectiveScaleRatio,
    bool HasClippingRisk,
    string? ClippingWarningVi);

public static class PageLayoutCalculator
{
    public static ComputedPagePlacement ComputePlacement(
        double sourceWidthMm,
        double sourceHeightMm,
        double targetPaperWidthMm,
        double targetPaperHeightMm,
        PrintableAreaMmDto? hardwareMargins,
        PageOrientationMode outputOrientation,
        PageFitMode fitMode,
        double customScalePercent = 100.0,
        bool centerOnPage = true,
        bool autoRotate = false)
    {
        sourceWidthMm = Math.Max(10.0, sourceWidthMm);
        sourceHeightMm = Math.Max(10.0, sourceHeightMm);

        var minDim = Math.Min(Math.Max(20.0, targetPaperWidthMm), Math.Max(20.0, targetPaperHeightMm));
        var maxDim = Math.Max(Math.Max(20.0, targetPaperWidthMm), Math.Max(20.0, targetPaperHeightMm));

        var paperW = outputOrientation == PageOrientationMode.Landscape ? maxDim : minDim;
        var paperH = outputOrientation == PageOrientationMode.Landscape ? minDim : maxDim;

        double marginLeft = 4.2, marginTop = 4.2, printableW = paperW - 8.4, printableH = paperH - 8.4;
        if (hardwareMargins is not null && hardwareMargins.PhysicalWidthMm > 10 && hardwareMargins.PhysicalHeightMm > 10)
        {
            var hwLandscape = hardwareMargins.PhysicalWidthMm > hardwareMargins.PhysicalHeightMm;
            var outLandscape = outputOrientation == PageOrientationMode.Landscape;
            if (hwLandscape == outLandscape)
            {
                marginLeft = Math.Max(0, hardwareMargins.OffsetLeftMm);
                marginTop = Math.Max(0, hardwareMargins.OffsetTopMm);
                printableW = Math.Max(10, Math.Min(paperW - marginLeft, hardwareMargins.PrintableWidthMm));
                printableH = Math.Max(10, Math.Min(paperH - marginTop, hardwareMargins.PrintableHeightMm));
            }
            else
            {
                marginLeft = Math.Max(0, hardwareMargins.OffsetTopMm);
                marginTop = Math.Max(0, hardwareMargins.OffsetLeftMm);
                printableW = Math.Max(10, Math.Min(paperW - marginLeft, hardwareMargins.PrintableHeightMm));
                printableH = Math.Max(10, Math.Min(paperH - marginTop, hardwareMargins.PrintableWidthMm));
            }
        }

        bool srcLandscape = sourceWidthMm > sourceHeightMm * 1.02;
        bool dstLandscape = paperW > paperH * 1.02;
        bool rotate90 = autoRotate && (srcLandscape != dstLandscape);

        double effSrcW = rotate90 ? sourceHeightMm : sourceWidthMm;
        double effSrcH = rotate90 ? sourceWidthMm : sourceHeightMm;

        double fitRatio = Math.Min(printableW / effSrcW, printableH / effSrcH);
        double scale = fitMode switch
        {
            PageFitMode.FitToPrintableArea => fitRatio,
            PageFitMode.ShrinkOversize => Math.Min(1.0, fitRatio),
            PageFitMode.ActualSize => 1.0,
            PageFitMode.CustomScale => Math.Clamp(customScalePercent, 10.0, 400.0) / 100.0,
            _ => fitRatio
        };

        double destW = effSrcW * scale;
        double destH = effSrcH * scale;

        double destLeft = centerOnPage
            ? marginLeft + (printableW - destW) / 2.0
            : marginLeft;
        double destTop = centerOnPage
            ? marginTop + (printableH - destH) / 2.0
            : marginTop;

        bool clipsWidth = destW > printableW + 0.5;
        bool clipsHeight = destH > printableH + 0.5;
        bool hasClipping = clipsWidth || clipsHeight;

        string? warning = hasClipping
            ? $"Nội dung tài liệu ({destW:F0}×{destH:F0} mm) vượt ngoài vùng in của máy in ({printableW:F0}×{printableH:F0} mm) và có thể bị cắt lề. Khuyến nghị chọn 'Vừa vùng in' hoặc 'Thu nhỏ trang quá khổ'."
            : null;

        return new ComputedPagePlacement(
            paperW,
            paperH,
            marginLeft,
            marginTop,
            printableW,
            printableH,
            destLeft,
            destTop,
            destW,
            destH,
            rotate90,
            scale,
            hasClipping,
            warning);
    }
}

public static class PageRangeParser
{
    public static (bool IsValid, string? ErrorVi, IReadOnlyList<int> ZeroBasedPageIndices) Parse(
        string? expression,
        int totalPages,
        PageSubsetMode subset = PageSubsetMode.AllPages)
    {
        if (totalPages <= 0)
            return (false, "Tài liệu không có trang nào.", Array.Empty<int>());

        List<int> oneBasedPages;
        if (string.IsNullOrWhiteSpace(expression))
        {
            oneBasedPages = Enumerable.Range(1, totalPages).ToList();
        }
        else
        {
            oneBasedPages = new List<int>();
            var tokens = expression.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0)
                return (false, "Phạm vi trang không hợp lệ.", Array.Empty<int>());

            foreach (var token in tokens)
            {
                if (token.Contains('-'))
                {
                    var parts = token.Split('-', StringSplitOptions.TrimEntries);
                    if (parts.Length != 2 ||
                        !int.TryParse(parts[0], out var start) ||
                        !int.TryParse(parts[1], out var end))
                    {
                        return (false, $"Cú pháp khoảng trang '{token}' không hợp lệ (Ví dụ đúng: 1,3,5-7).", Array.Empty<int>());
                    }

                    if (start < 1 || end < 1 || start > totalPages || end > totalPages || start > end)
                    {
                        return (false, $"Khoảng trang '{token}' vượt ngoài phạm vi tài liệu (1 - {totalPages}).", Array.Empty<int>());
                    }

                    for (int p = start; p <= end; p++)
                        oneBasedPages.Add(p);
                }
                else
                {
                    if (!int.TryParse(token, out var single))
                        return (false, $"Số trang '{token}' không hợp lệ.", Array.Empty<int>());

                    if (single < 1 || single > totalPages)
                        return (false, $"Trang '{single}' vượt ngoài phạm vi tài liệu (1 - {totalPages}).", Array.Empty<int>());

                    oneBasedPages.Add(single);
                }
            }
        }

        var filtered = subset switch
        {
            PageSubsetMode.OddPagesOnly => oneBasedPages.Where(p => p % 2 == 1).ToList(),
            PageSubsetMode.EvenPagesOnly => oneBasedPages.Where(p => p % 2 == 0).ToList(),
            _ => oneBasedPages
        };

        if (filtered.Count == 0)
            return (false, "Không có trang nào khớp với bộ lọc Chẵn/Lẻ đã chọn.", Array.Empty<int>());

        return (true, null, filtered.Select(p => p - 1).ToList());
    }
}
