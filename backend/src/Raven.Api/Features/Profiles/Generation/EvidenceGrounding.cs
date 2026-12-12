using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Research;

namespace Raven.Api.Features.Profiles.Generation;

/// <summary>
/// Deterministic check of model-proposed evidence. The model must copy a short
/// verbatim quote from each cited source; evidence is kept only when that quote
/// really occurs in the source text and, for numeric facts, contains the value.
/// High-stakes identity facts without verified evidence are removed rather than
/// shown as if they were sourced.
/// </summary>
public static partial class EvidenceGrounding
{
    /// <summary>Fields that are cleared, not merely flagged, when no quote supports them.</summary>
    private static readonly HashSet<string> StrictFields =
        ["legalName", "registrationNumberOrTaxId", "foundedYear", "employeeCount"];

    private const int MinimumQuoteLength = 3;

    public static void Apply(
        CompanyProfileCandidate candidate,
        IReadOnlyCollection<SourceDocument> sources,
        ICollection<string> warnings)
    {
        var sourceText = sources
            .GroupBy(source => source.Id)
            .ToDictionary(group => group.Key, group => Fold(
                $"{group.First().Title}\n{group.First().Content}\n{group.First().StructuredFactsJson}"));

        foreach (var evidence in candidate.Evidence.ToArray())
        {
            var root = FieldRoot(evidence.FieldPath);
            var fragments = QuoteFragments(evidence.Quote);
            if (fragments.Count == 0)
            {
                candidate.Evidence.Remove(evidence);
                warnings.Add($"Dropped evidence for '{evidence.FieldPath}' because it had no source quote.");
                continue;
            }

            // Unknown IDs are left for CompanyProfileValidator, which reports foreign references.
            var supported = evidence.SourceDocumentIds
                .Where(id => sourceText.TryGetValue(id, out var text) && ContainsInOrder(text, fragments))
                .ToArray();
            if (supported.Length == 0)
            {
                candidate.Evidence.Remove(evidence);
                warnings.Add($"Dropped evidence for '{evidence.FieldPath}' because its quote was not found in cited source(s) {string.Join(", ", evidence.SourceDocumentIds)}.");
                continue;
            }

            if (!QuoteContainsNumericValue(root, candidate, evidence.Quote!))
            {
                candidate.Evidence.Remove(evidence);
                warnings.Add($"Dropped evidence for '{evidence.FieldPath}' because its quote does not contain the stated value.");
                continue;
            }

            foreach (var id in evidence.SourceDocumentIds.Where(id => sourceText.ContainsKey(id) && !supported.Contains(id)).ToArray())
            {
                evidence.SourceDocumentIds.Remove(id);
            }
        }

        ClearUnsupportedStrictFields(candidate, warnings);
        ClearInvalidVietnameseTaxCode(candidate, warnings);
    }

    /// <summary>True when some evidence supports the field (or collection) named by <paramref name="root"/>.</summary>
    public static bool IsSupported(CompanyProfileSnapshot profile, string root) =>
        profile.Evidence.Any(evidence => evidence.SourceDocumentIds.Count > 0 && FieldRoot(evidence.FieldPath) == root);

    /// <summary>The canonical top-level field an evidence path refers to, e.g. "productsServices" for "productsServices[0].name".</summary>
    public static string FieldRoot(string fieldPath)
    {
        var path = CompanyProfileValidator.TryNormalizeFieldPath(fieldPath, out var normalized) ? normalized : fieldPath.Trim();
        var end = path.IndexOfAny(['[', '.']);
        return end < 0 ? path : path[..end];
    }

    /// <summary>
    /// Splits a quote at ellipses ("...", "…", "[…]") into folded fragments. Models often
    /// stitch two nearby phrases this way; each fragment must still be verbatim.
    /// </summary>
    private static IReadOnlyList<string> QuoteFragments(string? quote)
    {
        if (string.IsNullOrWhiteSpace(quote)) return [];
        var fragments = EllipsisRegex().Split(quote)
            .Select(Fold)
            .Where(fragment => fragment.Length > 0)
            .ToArray();
        return fragments.Sum(fragment => fragment.Length) >= MinimumQuoteLength ? fragments : [];
    }

    private static bool ContainsInOrder(string text, IReadOnlyList<string> fragments)
    {
        var position = 0;
        foreach (var fragment in fragments)
        {
            var index = text.IndexOf(fragment, position, StringComparison.Ordinal);
            if (index < 0) return false;
            position = index + fragment.Length;
        }

        return true;
    }

    /// <summary>
    /// <see cref="Normalize"/> plus diacritic folding ("Hà Nội" = "Ha Noi", "đ" = "d"), so a
    /// quote that lost Vietnamese accents in transit still matches its source.
    /// </summary>
    public static string Fold(string? value)
    {
        var normalized = Normalize(value);
        if (normalized.Length == 0) return normalized;
        var builder = new StringBuilder(normalized.Length);
        foreach (var ch in normalized.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(ch == 'đ' ? 'd' : ch);
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"\[?(?:\.{3,}|…)\]?", RegexOptions.CultureInvariant)]
    private static partial Regex EllipsisRegex();

    /// <summary>
    /// Lowercase, NFC, and every run of non-letter/digit characters collapsed to one
    /// space, so markdown, punctuation, and line breaks do not defeat a true quote.
    /// </summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var ch in value.Normalize(NormalizationForm.FormC))
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (pendingSpace && builder.Length > 0) builder.Append(' ');
                builder.Append(char.ToLower(ch, CultureInfo.InvariantCulture));
                pendingSpace = false;
            }
            else
            {
                pendingSpace = true;
            }
        }

        return builder.ToString();
    }

    private static bool QuoteContainsNumericValue(string root, CompanyProfileCandidate candidate, string quote)
    {
        var value = root switch
        {
            "registrationNumberOrTaxId" => candidate.RegistrationNumberOrTaxId,
            "foundedYear" => candidate.FoundedYear?.ToString(CultureInfo.InvariantCulture),
            "employeeCount" => candidate.EmployeeCount?.ToString(CultureInfo.InvariantCulture),
            _ => null
        };
        if (value is null) return true;

        // "1,200" and "1.200" both support 1200; separators between digits are ignored.
        var quoteDigits = Digits(quote);
        var valueDigits = Digits(value);
        return valueDigits.Length == 0 || quoteDigits.Contains(valueDigits, StringComparison.Ordinal);
    }

    private static string Digits(string value) => new(value.Where(char.IsAsciiDigit).ToArray());

    private static void ClearUnsupportedStrictFields(CompanyProfileCandidate candidate, ICollection<string> warnings)
    {
        foreach (var field in StrictFields.Where(field => HasValue(candidate, field) && !IsSupported(candidate, field)))
        {
            switch (field)
            {
                case "legalName": candidate.LegalName = null; break;
                case "registrationNumberOrTaxId": candidate.RegistrationNumberOrTaxId = null; break;
                case "foundedYear": candidate.FoundedYear = null; break;
                case "employeeCount": candidate.EmployeeCount = null; break;
            }

            warnings.Add($"Removed '{field}' because no source quote supported it.");
        }
    }

    private static void ClearInvalidVietnameseTaxCode(CompanyProfileCandidate candidate, ICollection<string> warnings)
    {
        if (candidate.RegistrationNumberOrTaxId is not { } taxId || !VietnamTaxCode.AppliesTo(candidate.Country)) return;

        var normalized = VietnamTaxCode.Normalize(taxId);
        if (normalized is null)
        {
            candidate.RegistrationNumberOrTaxId = null;
            foreach (var evidence in candidate.Evidence.Where(e => FieldRoot(e.FieldPath) == "registrationNumberOrTaxId").ToArray())
            {
                candidate.Evidence.Remove(evidence);
            }

            warnings.Add($"Removed tax code '{taxId}' because it is not a valid Vietnamese MST.");
            return;
        }

        candidate.RegistrationNumberOrTaxId = normalized;
    }

    private static bool HasValue(CompanyProfileCandidate candidate, string field) => field switch
    {
        "legalName" => !string.IsNullOrWhiteSpace(candidate.LegalName),
        "registrationNumberOrTaxId" => !string.IsNullOrWhiteSpace(candidate.RegistrationNumberOrTaxId),
        "foundedYear" => candidate.FoundedYear.HasValue,
        "employeeCount" => candidate.EmployeeCount.HasValue,
        _ => false
    };
}
