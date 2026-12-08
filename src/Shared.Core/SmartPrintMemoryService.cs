using System.Text.Json;
using System.Text.RegularExpressions;
using Shared.Contracts;

namespace Shared.Core;

public enum SmartMatchKind
{
    ExactContentHash = 0,
    ExactDocumentName = 1,
    TemplatePattern = 2
}

public sealed record SavedDocumentPrintProfile(
    string ExactKey,
    string TemplateKey,
    string LastDocumentName,
    string? LastSha256Checksum,
    double SourceWidthMm,
    double SourceHeightMm,
    PrintTicketDto Ticket,
    int PrintCount,
    DateTimeOffset LastPrintedAtUtc);

public sealed record SmartDocumentMatchResult(
    SavedDocumentPrintProfile Profile,
    SmartMatchKind MatchKind);

public static partial class SmartPrintMemoryService
{
    private static readonly string[] AppPrefixMarkers =
    {
        "microsoft word - ",
        "microsoft excel - ",
        "microsoft powerpoint - ",
        "foxit pdf reader - ",
        "foxit reader - ",
        "adobe acrobat - ",
        "notepad - "
    };

    private static readonly string[] AppSuffixMarkers =
    {
        " - word",
        " - excel",
        " - powerpoint",
        " - google chrome",
        " - microsoft edge",
        " - mozilla firefox",
        " - notepad",
        " - adobe acrobat reader",
        " - foxit pdf editor",
        " - foxit pdf reader"
    };

    private static readonly HashSet<string> GenericPlaceholderBases = new(StringComparer.OrdinalIgnoreCase)
    {
        "document",
        "untitled",
        "print",
        "page",
        "book",
        "sheet",
        "presentation",
        "new tab",
        "about:blank",
        "tai_lieu_in",
        "print document"
    };

    public static PrintResolutionOptionDto? SelectNormalDefaultResolution(IReadOnlyList<PrintResolutionOptionDto>? resolutions)
    {
        if (resolutions is null || resolutions.Count == 0)
            return null;

        // Prefer Normal standard tier (300..600 DPI with Y >= 180: e.g. 600x600 Laser, 360x360 Inkjet, 360x180 LQ-310, 300x300)
        // NEVER pick < 300 DPI Economy/Draft as default unless the printer has nothing >= 300 DPI!
        var normalCandidates = resolutions
            .Where(r => r.DpiX is >= 300 and <= 600 && r.DpiY is >= 180 and <= 600)
            .OrderByDescending(r => r.DpiY)
            .ThenByDescending(r => r.DpiX)
            .ToList();

        if (normalCandidates.Count > 0)
            return normalCandidates[0];

        var highCandidates = resolutions
            .Where(r => r.DpiX >= 300 && r.DpiY >= 180)
            .OrderBy(r => r.DpiX)
            .ThenBy(r => r.DpiY)
            .ToList();

        if (highCandidates.Count > 0)
            return highCandidates[0];

        return resolutions
            .OrderByDescending(r => r.DpiX * r.DpiY)
            .First();
    }

    public static PrintResolutionOptionDto NormalizeResolutionLabel(PrintResolutionOptionDto raw)
    {
        string tier = (raw.DpiX < 300 || raw.DpiY < 180)
            ? "Tiết kiệm / Nháp"
            : (raw.DpiX > 600 || raw.DpiY > 600)
                ? "Chất lượng cao"
                : "Bình thường";

        return new PrintResolutionOptionDto(raw.DpiX, raw.DpiY, $"{tier} ({raw.DpiX} × {raw.DpiY} DPI)");
    }

    public static SmartDocumentMatchResult? FindBestMatch(
        string? profilesJson,
        string? documentName,
        string? sha256Checksum,
        double sourceWidthMm,
        double sourceHeightMm)
    {
        var profiles = DeserializeProfiles(profilesJson);
        if (profiles.Count == 0)
            return null;

        // Tier 1: Exact file content SHA-256 match (even if file was renamed!)
        if (!string.IsNullOrWhiteSpace(sha256Checksum))
        {
            var byHash = profiles
                .Where(p => string.Equals(p.LastSha256Checksum, sha256Checksum, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.LastPrintedAtUtc)
                .FirstOrDefault();

            if (byHash is not null)
                return new SmartDocumentMatchResult(byHash, SmartMatchKind.ExactContentHash);
        }

        var exactKey = BuildExactKey(documentName);
        if (!string.IsNullOrWhiteSpace(exactKey))
        {
            // Tier 2: Exact document name match (e.g. same Excel workbook / Word file edited and printed again)
            var byExactName = profiles
                .Where(p => string.Equals(p.ExactKey, exactKey, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.LastPrintedAtUtc)
                .FirstOrDefault();

            if (byExactName is not null)
                return new SmartDocumentMatchResult(byExactName, SmartMatchKind.ExactDocumentName);
        }

        var templateKey = BuildTemplateKey(documentName);
        if (!string.IsNullOrWhiteSpace(templateKey))
        {
            // Tier 3: Smart document template/series match (e.g. Phieu_Giao_Hang_00125.pdf -> Phieu_Giao_Hang_00126.pdf)
            var byTemplate = profiles
                .Where(p =>
                    !string.IsNullOrWhiteSpace(p.TemplateKey) &&
                    string.Equals(p.TemplateKey, templateKey, StringComparison.OrdinalIgnoreCase) &&
                    AreDimensionsCompatible(p.SourceWidthMm, p.SourceHeightMm, sourceWidthMm, sourceHeightMm))
                .OrderByDescending(p => p.LastPrintedAtUtc)
                .FirstOrDefault();

            if (byTemplate is not null)
                return new SmartDocumentMatchResult(byTemplate, SmartMatchKind.TemplatePattern);
        }

        return null;
    }

    public static string UpsertProfile(
        string? existingJson,
        string? documentName,
        string? sha256Checksum,
        double sourceWidthMm,
        double sourceHeightMm,
        PrintTicketDto confirmedTicket,
        int maxProfiles = 300)
    {
        var profiles = DeserializeProfiles(existingJson);
        var exactKey = BuildExactKey(documentName);
        if (string.IsNullOrWhiteSpace(exactKey) && string.IsNullOrWhiteSpace(sha256Checksum))
            return existingJson ?? "[]";

        var templateKey = BuildTemplateKey(documentName);
        var cleanTicket = confirmedTicket with
        {
            Copies = 1,
            PageRangeExpression = "",
            PageSubset = PageSubsetMode.AllPages
        };

        var existingIdx = profiles.FindIndex(p =>
            (!string.IsNullOrWhiteSpace(exactKey) && string.Equals(p.ExactKey, exactKey, StringComparison.OrdinalIgnoreCase)) ||
            (string.IsNullOrWhiteSpace(exactKey) && !string.IsNullOrWhiteSpace(sha256Checksum) &&
             string.Equals(p.LastSha256Checksum, sha256Checksum, StringComparison.OrdinalIgnoreCase)));

        int nextCount = existingIdx >= 0 ? profiles[existingIdx].PrintCount + 1 : 1;
        var updated = new SavedDocumentPrintProfile(
            exactKey,
            templateKey,
            (documentName ?? "").Trim(),
            string.IsNullOrWhiteSpace(sha256Checksum) ? null : sha256Checksum.Trim().ToLowerInvariant(),
            Math.Round(sourceWidthMm, 1),
            Math.Round(sourceHeightMm, 1),
            cleanTicket,
            nextCount,
            DateTimeOffset.UtcNow);

        if (existingIdx >= 0)
            profiles[existingIdx] = updated;
        else
            profiles.Add(updated);

        var pruned = profiles
            .OrderByDescending(p => p.LastPrintedAtUtc)
            .Take(Math.Max(20, maxProfiles))
            .ToList();

        return JsonSerializer.Serialize(pruned);
    }

    public static int CountSavedProfiles(string? json) =>
        DeserializeProfiles(json).Count;

    public static string BuildExactKey(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return "";

        var s = MultiSpaceRegex().Replace(rawName.Trim().Trim('"', '\''), " ").ToLowerInvariant();
        return s;
    }

    public static string BuildTemplateKey(string? rawName)
    {
        var s = BuildExactKey(rawName);
        if (string.IsNullOrWhiteSpace(s))
            return "";

        foreach (var pre in AppPrefixMarkers)
        {
            if (s.StartsWith(pre, StringComparison.OrdinalIgnoreCase))
            {
                s = s[pre.Length..].Trim();
                break;
            }
        }

        foreach (var suf in AppSuffixMarkers)
        {
            if (s.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
            {
                s = s[..^suf.Length].Trim();
                break;
            }
        }

        // Separate file extension if present
        string ext = "";
        int dot = s.LastIndexOf('.');
        if (dot > 0 && dot >= s.Length - 6)
        {
            ext = s[dot..];
            s = s[..dot];
        }

        // Strip trailing copy markers like "(1)", " - copy"
        s = CopySuffixRegex().Replace(s, "").Trim();

        // Extract pure alphabetic letters to ensure this is NOT a generic "Document1" / "Untitled2"
        var lettersOnly = NonLetterRegex().Replace(s, "");
        if (lettersOnly.Length < 4 || GenericPlaceholderBases.Contains(lettersOnly) || GenericPlaceholderBases.Contains(s))
            return "";

        // Normalize variable numbers / dates / invoice IDs into '#'
        var pattern = DigitSequenceRegex().Replace(s, "#");
        pattern = RepeatedHashSeparatorRegex().Replace(pattern, "#");
        return $"{pattern}{ext}";
    }

    private static bool AreDimensionsCompatible(double w1, double h1, double w2, double h2)
    {
        if (w1 <= 0 || h1 <= 0 || w2 <= 0 || h2 <= 0)
            return true;

        bool sameSize = Math.Abs(w1 - w2) <= 18.0 && Math.Abs(h1 - h2) <= 18.0;
        if (sameSize)
            return true;

        bool wide1 = w1 > h1 * 1.02;
        bool wide2 = w2 > h2 * 1.02;
        return wide1 == wide2;
    }

    private static List<SavedDocumentPrintProfile> DeserializeProfiles(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new List<SavedDocumentPrintProfile>();

        try
        {
            return JsonSerializer.Deserialize<List<SavedDocumentPrintProfile>>(json)
                   ?? new List<SavedDocumentPrintProfile>();
        }
        catch
        {
            return new List<SavedDocumentPrintProfile>();
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"(\s*\(\d+\)|\s*-\s*copy)$", RegexOptions.IgnoreCase)]
    private static partial Regex CopySuffixRegex();

    [GeneratedRegex(@"[^\p{L}]+")]
    private static partial Regex NonLetterRegex();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitSequenceRegex();

    [GeneratedRegex(@"#([\s_\-/\.]+#)+")]
    private static partial Regex RepeatedHashSeparatorRegex();
}
