using System.Text.RegularExpressions;
using Raven.Api.Features.Profiles.Generation;

namespace Raven.Api.Features.Companies;

/// <summary>
/// Compares company names across Vietnamese and English legal forms, so
/// "CÔNG TY CỔ PHẦN TẬP ĐOÀN MASAN" and "Masan Group" are recognised as one name.
/// </summary>
public static partial class CompanyNames
{
    // Longest phrases first: "co phan" must go before "co".
    private static readonly string[] LegalForms =
    [
        "ngan hang thuong mai co phan", "trach nhiem huu han", "mot thanh vien", "tong cong ty", "joint stock company",
        "company limited", "cong ty", "co phan", "tap doan", "viet nam", "tnhh", "mtv", "tmcp", "cp", "corporation",
        "corp", "jsc", "company", "co", "ltd", "limited", "inc", "llc", "plc", "group", "holdings", "vietnam",
    ];

    /// <summary>Words too common in company names to tell two companies apart.</summary>
    private static readonly HashSet<string> CommonWords =
    [
        "thuong", "mai", "dich", "vu", "dau", "tu", "xay", "dung", "cong", "nghe", "san", "xuat", "nhap", "khau", "quoc", "te",
        "va", "phat", "trien", "technology", "technologies", "services", "service", "trading", "investment", "international",
        "development", "solutions", "the", "and", "of",
    ];

    /// <summary>The folded name without legal-form words: "Công ty TNHH Uber Việt Nam" becomes "uber".</summary>
    public static string Core(string? name)
    {
        var padded = $" {EvidenceGrounding.Fold(name)} ";
        foreach (var form in LegalForms) padded = padded.Replace($" {form} ", " ", StringComparison.Ordinal);
        return WhitespaceRegex().Replace(padded, " ").Trim();
    }

    public static bool SameCore(string? left, string? right)
    {
        var core = Core(left);
        return core.Length > 0 && core == Core(right);
    }

    /// <summary>
    /// True when some distinctive word (not a legal form or a common trade word) appears in
    /// a name from each side. False when either side has no distinctive word to compare.
    /// </summary>
    public static bool ShareDistinctiveWord(IEnumerable<string?> left, IEnumerable<string?> right)
    {
        var words = DistinctiveWords(left);
        return words.Count > 0 && DistinctiveWords(right).Overlaps(words);
    }

    public static bool HasDistinctiveWord(IEnumerable<string?> names) => DistinctiveWords(names).Count > 0;

    private static HashSet<string> DistinctiveWords(IEnumerable<string?> names) =>
        names.SelectMany(name => Core(name).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(word => word.Length >= 2 && !CommonWords.Contains(word))
            .ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
