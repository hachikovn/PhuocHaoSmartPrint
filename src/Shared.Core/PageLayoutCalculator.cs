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
        bool autoRotate = false,
        double targetEdgeMarginMm = 0.0)
    {
        sourceWidthMm = Math.Max(10.0, sourceWidthMm);
        sourceHeightMm = Math.Max(10.0, sourceHeightMm);

        var nativeW = Math.Max(20.0, targetPaperWidthMm);
        var nativeH = Math.Max(20.0, targetPaperHeightMm);

        // Preserve the printer form's true native Portrait (DMORIENT_PORTRAIT = 1) Width & Height!
        // Tractor-feed dot-matrix forms like Epson LQ-310 Half-A4 (210 x 148.5 mm) have Width > Height in Portrait;
        // swapping only happens when DMORIENT_LANDSCAPE (2) is explicitly chosen.
        var paperW = outputOrientation == PageOrientationMode.Landscape ? nativeH : nativeW;
        var paperH = outputOrientation == PageOrientationMode.Landscape ? nativeW : nativeH;

        double marginLeft = 3.5, marginTop = 3.5;
        double printableW = Math.Max(10.0, paperW - 7.0);
        double printableH = Math.Max(10.0, paperH - 7.0);

        if (hardwareMargins is not null && hardwareMargins.PhysicalWidthMm > 10 && hardwareMargins.PhysicalHeightMm > 10)
        {
            bool sameDimensions =
                Math.Abs(hardwareMargins.PhysicalWidthMm - paperW) <= 4.0 &&
                Math.Abs(hardwareMargins.PhysicalHeightMm - paperH) <= 4.0;

            bool swappedDimensions =
                Math.Abs(hardwareMargins.PhysicalWidthMm - paperH) <= 4.0 &&
                Math.Abs(hardwareMargins.PhysicalHeightMm - paperW) <= 4.0;

            if (sameDimensions)
            {
                marginLeft = Math.Max(0, hardwareMargins.OffsetLeftMm);
                marginTop = Math.Max(0, hardwareMargins.OffsetTopMm);
                printableW = Math.Max(10, Math.Min(paperW - marginLeft, hardwareMargins.PrintableWidthMm));
                printableH = Math.Max(10, Math.Min(paperH - marginTop, hardwareMargins.PrintableHeightMm));
            }
            else if (swappedDimensions)
            {
                marginLeft = Math.Max(0, hardwareMargins.OffsetTopMm);
                marginTop = Math.Max(0, hardwareMargins.OffsetLeftMm);
                printableW = Math.Max(10, Math.Min(paperW - marginLeft, hardwareMargins.PrintableHeightMm));
                printableH = Math.Max(10, Math.Min(paperH - marginTop, hardwareMargins.PrintableWidthMm));
            }
            else
            {
                // Hardware margins came from the printer's default paper (e.g. A4), while user selected a custom form (e.g. 210x148.5mm):
                // preserve the hardware edge margin thicknesses on the selected paper dimensions!
                double leftM = Math.Clamp(hardwareMargins.OffsetLeftMm, 0.0, 12.0);
                double topM = Math.Clamp(hardwareMargins.OffsetTopMm, 0.0, 12.0);
                double rightM = Math.Clamp(hardwareMargins.PhysicalWidthMm - hardwareMargins.OffsetLeftMm - hardwareMargins.PrintableWidthMm, 0.0, 12.0);
                double bottomM = Math.Clamp(hardwareMargins.PhysicalHeightMm - hardwareMargins.OffsetTopMm - hardwareMargins.PrintableHeightMm, 0.0, 12.0);

                marginLeft = leftM;
                marginTop = topM;
                printableW = Math.Max(10.0, paperW - leftM - rightM);
                printableH = Math.Max(10.0, paperH - topM - bottomM);
            }
        }

        bool srcLandscape = sourceWidthMm > sourceHeightMm * 1.02;
        bool dstLandscape = paperW > paperH * 1.02;
        bool rotate90 = autoRotate && (srcLandscape != dstLandscape);

        double effSrcW = rotate90 ? sourceHeightMm : sourceWidthMm;
        double effSrcH = rotate90 ? sourceWidthMm : sourceHeightMm;

        double fitRatio = Math.Min(printableW / effSrcW, printableH / effSrcH);
        double sheetRatio = Math.Min(paperW / effSrcW, paperH / effSrcH);
        bool fitsPhysicalSheet = effSrcW <= paperW + 2.0 && effSrcH <= paperH + 2.0;
        bool samePhysicalSheet = Math.Abs(effSrcW - paperW) <= 2.5 && Math.Abs(effSrcH - paperH) <= 2.5;

        double hwRightMargin = Math.Max(0.0, paperW - marginLeft - printableW);
        double hwBottomMargin = Math.Max(0.0, paperH - marginTop - printableH);
        double userMargin = Math.Clamp(targetEdgeMarginMm, 0.0, 40.0);
        double edgeLeft = Math.Max(marginLeft, userMargin);
        double edgeTop = Math.Max(marginTop, userMargin);
        double edgeRight = Math.Max(hwRightMargin, userMargin);
        double edgeBottom = Math.Max(hwBottomMargin, userMargin);
        double edgeBoxW = Math.Max(10.0, paperW - edgeLeft - edgeRight);
        double edgeBoxH = Math.Max(10.0, paperH - edgeTop - edgeBottom);

        double scale;
        double destW;
        double destH;
        double destLeft;
        double destTop;
        bool hasClipping;

        switch (fitMode)
        {
            case PageFitMode.PhysicalSheetMatch:
            {
                // 1:1 physical paper mapping (no double margin!).
                // Same-size sheets (A4->A4, Half-A4->Half-A4) map (0,0)-(paperW,paperH) directly to physical paper origin.
                // Smaller sheets stay 100% scale; oversized sheets (e.g. A3->A4) auto-shrink into printable area.
                if (samePhysicalSheet)
                {
                    scale = sheetRatio;
                    destW = effSrcW * scale;
                    destH = effSrcH * scale;
                    destLeft = (paperW - destW) / 2.0;
                    destTop = (paperH - destH) / 2.0;
                }
                else if (fitsPhysicalSheet)
                {
                    scale = 1.0;
                    destW = effSrcW;
                    destH = effSrcH;
                    destLeft = centerOnPage
                        ? (paperW - destW) / 2.0
                        : marginLeft;
                    destTop = centerOnPage
                        ? (paperH - destH) / 2.0
                        : marginTop;
                }
                else
                {
                    scale = fitRatio;
                    destW = effSrcW * scale;
                    destH = effSrcH * scale;
                    destLeft = (centerOnPage && destW < printableW)
                        ? marginLeft + (printableW - destW) / 2.0
                        : marginLeft;
                    destTop = (centerOnPage && destH < printableH)
                        ? marginTop + (printableH - destH) / 2.0
                        : marginTop;
                }

                hasClipping = false;
                break;
            }

            case PageFitMode.StretchFillEdgeToEdge:
            {
                // Expands cropped 4-side content right to all 4 edges (eliminating 2cm side margins on Word/PDF pages!),
                // while guarding short partial pages (e.g. half-page receipts) against excessive >1.45x vertical distortion.
                double rawScaleX = edgeBoxW / effSrcW;
                double rawScaleY = edgeBoxH / effSrcH;

                if (rawScaleY <= rawScaleX * 1.45 && rawScaleX <= rawScaleY * 1.45)
                {
                    destW = edgeBoxW;
                    destH = edgeBoxH;
                    destLeft = edgeLeft;
                    destTop = edgeTop;
                    scale = (rawScaleX + rawScaleY) / 2.0;
                }
                else if (rawScaleY > rawScaleX * 1.45)
                {
                    // Partial-height content: fill 100% left-to-right and anchor flush to top edge!
                    destW = edgeBoxW;
                    double cappedScaleY = Math.Min(rawScaleY, rawScaleX * 1.25);
                    destH = Math.Min(edgeBoxH, effSrcH * cappedScaleY);
                    destLeft = edgeLeft;
                    destTop = edgeTop;
                    scale = rawScaleX;
                }
                else
                {
                    // Narrow tall content: fill 100% top-to-bottom
                    destH = edgeBoxH;
                    double cappedScaleX = Math.Min(rawScaleX, rawScaleY * 1.25);
                    destW = Math.Min(edgeBoxW, effSrcW * cappedScaleX);
                    destTop = edgeTop;
                    destLeft = centerOnPage ? edgeLeft + (edgeBoxW - destW) / 2.0 : edgeLeft;
                    scale = rawScaleY;
                }

                hasClipping = false;
                break;
            }

            case PageFitMode.TightEdgeToEdge:
            {
                // Proportional 1:1 aspect edge-to-edge (ideal for photos/drawings after 4-side white margin crop).
                scale = Math.Min(edgeBoxW / effSrcW, edgeBoxH / effSrcH);
                destW = effSrcW * scale;
                destH = effSrcH * scale;
                destLeft = (centerOnPage && destW < edgeBoxW)
                    ? edgeLeft + (edgeBoxW - destW) / 2.0
                    : edgeLeft;
                destTop = (centerOnPage && destH < edgeBoxH)
                    ? edgeTop + (edgeBoxH - destH) / 2.0
                    : edgeTop;
                hasClipping = false;
                break;
            }

            case PageFitMode.ActualSize:
            {
                scale = 1.0;
                destW = effSrcW;
                destH = effSrcH;
                if (samePhysicalSheet)
                {
                    destLeft = (paperW - destW) / 2.0;
                    destTop = (paperH - destH) / 2.0;
                }
                else
                {
                    destLeft = (centerOnPage && destW < paperW) ? (paperW - destW) / 2.0 : 0.0;
                    destTop = (centerOnPage && destH < paperH) ? (paperH - destH) / 2.0 : 0.0;
                }

                hasClipping = destW > paperW + 1.5 || destH > paperH + 1.5;
                break;
            }

            case PageFitMode.CustomScale:
            {
                scale = Math.Clamp(customScalePercent, 10.0, 400.0) / 100.0;
                destW = effSrcW * scale;
                destH = effSrcH * scale;
                // Symmetrical physical-sheet placement allows >100% scale to bleed evenly toward all 4 edges
                destLeft = centerOnPage ? (paperW - destW) / 2.0 : 0.0;
                destTop = centerOnPage ? (paperH - destH) / 2.0 : 0.0;
                hasClipping = destW > paperW + 2.0 || destH > paperH + 2.0;
                break;
            }

            case PageFitMode.ShrinkOversize:
            case PageFitMode.FitToPrintableArea:
            default:
            {
                scale = fitMode == PageFitMode.ShrinkOversize ? Math.Min(1.0, fitRatio) : fitRatio;
                destW = effSrcW * scale;
                destH = effSrcH * scale;
                destLeft = (centerOnPage && destW < printableW)
                    ? marginLeft + (printableW - destW) / 2.0
                    : marginLeft;
                destTop = (centerOnPage && destH < printableH)
                    ? marginTop + (printableH - destH) / 2.0
                    : marginTop;
                hasClipping = destW > printableW + 0.5 || destH > printableH + 0.5;
                break;
            }
        }

        string? warning = hasClipping
            ? $"Nội dung tài liệu ({destW:F0}×{destH:F0} mm) vượt ngoài khổ giấy đích ({paperW:F0}×{paperH:F0} mm) và có thể bị cắt lề. Khuyến nghị chọn 'Chuẩn 1:1 theo trang giấy' hoặc 'In sát viền tối đa'."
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
