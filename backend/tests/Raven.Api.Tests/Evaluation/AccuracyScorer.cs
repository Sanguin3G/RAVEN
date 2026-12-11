using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Raven.Api.Features.Profiles.Generation;
using Raven.Api.Features.Verification;

namespace Raven.Api.Tests.Evaluation;

/// <summary>One hand-checked company from eval/companies.json.</summary>
public sealed record EvalCompany(
    string Query,
    string Category,
    string? Country,
    string? TaxCode,
    string? LegalName,
    IReadOnlyList<string> EnglishNames,
    string RegistryStatus,
    IReadOnlyList<string> Provinces,
    string? RegisteredOn,
    IReadOnlyList<int> FoundedYears,
    IReadOnlyList<string> Websites,
    IReadOnlyList<string> Sources,
    bool HumanReviewed,
    string? SeedCompanyName = null,
    string? Note = null,
    IReadOnlyList<string>? AlsoAcceptedStatuses = null)
{
    public bool IsForeign => TaxCode is null;
}

public sealed record EvalDataset(string CheckedAt, string About, IReadOnlyList<EvalCompany> Companies)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static EvalDataset Load(string? path = null)
    {
        path ??= Path.Combine(EvalPaths.Root(), "eval", "companies.json");
        return JsonSerializer.Deserialize<EvalDataset>(File.ReadAllText(path), Json)
            ?? throw new InvalidOperationException($"{path} is empty.");
    }
}

public static class EvalPaths
{
    /// <summary>The repository root: the nearest parent folder that holds eval/companies.json.</summary>
    public static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "eval", "companies.json"))) return directory.FullName;
        }

        throw new DirectoryNotFoundException("eval/companies.json was not found above the test output folder.");
    }
}

/// <summary>Correct and Wrong are answers; Unknown means the field was left empty; NotApplicable means there is nothing to check.</summary>
public enum FieldOutcome { Correct, Wrong, Unknown, NotApplicable }

public sealed record FieldScore(string Field, FieldOutcome Outcome, string? Actual = null);

/// <summary>The facts RAVEN produced for one company, read from a profile and the verification endpoint.</summary>
public sealed record ProducedFacts(
    string? LegalName,
    string? TaxId,
    string? Website,
    string? Headquarters,
    int? FoundedYear,
    string? ProfileLegalStatus,
    string? RegistryStatus,
    string? RegistryTaxId)
{
    /// <summary>Reads camelCase profile JSON (a candidate or an accepted version) plus an optional verification response.</summary>
    public static ProducedFacts From(JsonElement profile, JsonElement? verification)
    {
        JsonElement? registry = verification is { } v && v.TryGetProperty("registry", out var r) && r.ValueKind == JsonValueKind.Object ? r : null;
        return new ProducedFacts(
            Text(profile, "legalName"),
            Text(profile, "registrationNumberOrTaxId"),
            Text(profile, "website"),
            Text(profile, "headquarters"),
            profile.TryGetProperty("foundedYear", out var year) && year.ValueKind == JsonValueKind.Number ? year.GetInt32() : null,
            Text(profile, "legalStatus"),
            registry is { } reg ? Text(reg, "status") : null,
            registry is { } reg2 ? Text(reg2, "taxId") : null);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? value.ToString()
            : null;
}

/// <summary>
/// Deterministic field-by-field comparison with the hand-checked dataset. A wrong
/// answer counts against RAVEN even when the field is optional, because a
/// confident wrong value is worse for a reviewer than an empty one.
/// </summary>
public static partial class AccuracyScorer
{
    public static IReadOnlyList<FieldScore> Score(EvalCompany truth, ProducedFacts produced) =>
    [
        Names(truth, produced.LegalName),
        TaxCode(truth, produced.TaxId),
        Website(truth, produced.Website),
        Headquarters(truth, produced.Headquarters),
        Founded(truth, produced.FoundedYear),
        Status("profileLegalStatus", truth, produced.ProfileLegalStatus),
        Status("registryStatus", truth, produced.RegistryStatus),
    ];

    public static FieldScore Names(EvalCompany truth, string? actual)
    {
        var accepted = (truth.LegalName is null ? truth.EnglishNames : truth.EnglishNames.Prepend(truth.LegalName)).Select(CanonicalName).ToHashSet();
        if (string.IsNullOrWhiteSpace(actual)) return new("legalName", accepted.Count == 0 ? FieldOutcome.NotApplicable : FieldOutcome.Unknown);
        return new("legalName", accepted.Contains(CanonicalName(actual)) ? FieldOutcome.Correct : FieldOutcome.Wrong, actual);
    }

    public static FieldScore TaxCode(EvalCompany truth, string? actual)
    {
        var digits = Digits(actual);
        if (digits is null) return new("taxCode", truth.TaxCode is null ? FieldOutcome.NotApplicable : FieldOutcome.Unknown);
        if (truth.TaxCode is null)
        {
            // A foreign company has no Vietnamese tax code, so a Vietnamese-shaped one is a namesake's
            // or invented. Its home-country ID (a US EIN, say) is not something this dataset checks.
            return new("taxCode", TaxDigitsRegex().IsMatch(digits) && digits.Length == 10 ? FieldOutcome.Wrong : FieldOutcome.NotApplicable, actual);
        }

        return new("taxCode", digits == truth.TaxCode ? FieldOutcome.Correct : FieldOutcome.Wrong, actual);
    }

    public static FieldScore Website(EvalCompany truth, string? actual)
    {
        if (truth.Websites.Count == 0) return new("website", FieldOutcome.NotApplicable, actual);
        if (string.IsNullOrWhiteSpace(actual)) return new("website", FieldOutcome.Unknown);
        var host = Uri.TryCreate(actual.Contains("://", StringComparison.Ordinal) ? actual : $"https://{actual}", UriKind.Absolute, out var uri) ? uri.Host : actual;
        var domain = RdapDomainRegistrationLookup.RegistrableDomain(host);
        return new("website", truth.Websites.Any(site => string.Equals(site, domain, StringComparison.OrdinalIgnoreCase)) ? FieldOutcome.Correct : FieldOutcome.Wrong, actual);
    }

    public static FieldScore Headquarters(EvalCompany truth, string? actual)
    {
        if (truth.Provinces.Count == 0) return new("headquarters", FieldOutcome.NotApplicable, actual);
        if (string.IsNullOrWhiteSpace(actual)) return new("headquarters", FieldOutcome.Unknown);
        var padded = $" {EvidenceGrounding.Fold(actual)} ";
        var match = truth.Provinces.SelectMany(ProvinceAliases).Any(alias => padded.Contains($" {alias} ", StringComparison.Ordinal));
        return new("headquarters", match ? FieldOutcome.Correct : FieldOutcome.Wrong, actual);
    }

    public static FieldScore Founded(EvalCompany truth, int? actual)
    {
        if (truth.FoundedYears.Count == 0) return new("foundedYear", FieldOutcome.NotApplicable, actual?.ToString());
        if (actual is null) return new("foundedYear", FieldOutcome.Unknown);
        return new("foundedYear", truth.FoundedYears.Contains(actual.Value) ? FieldOutcome.Correct : FieldOutcome.Wrong, actual.ToString());
    }

    /// <summary>For a foreign company the right answer is no Vietnamese status at all.</summary>
    public static FieldScore Status(string field, EvalCompany truth, string? actual)
    {
        var known = !string.IsNullOrWhiteSpace(actual) && !string.Equals(actual, "Unknown", StringComparison.OrdinalIgnoreCase);
        if (truth.IsForeign) return new(field, known ? FieldOutcome.Wrong : FieldOutcome.NotApplicable, actual);
        if (!known) return new(field, FieldOutcome.Unknown);
        var accepted = (truth.AlsoAcceptedStatuses ?? []).Prepend(truth.RegistryStatus);
        return new(field, accepted.Contains(actual, StringComparer.OrdinalIgnoreCase) ? FieldOutcome.Correct : FieldOutcome.Wrong, actual);
    }

    /// <summary>Folded, with common legal-form spellings made equal ("Corporation" = "Corp", "Co., Ltd." = "Company Limited").</summary>
    public static string CanonicalName(string value)
    {
        var folded = $" {EvidenceGrounding.Fold(value)} ";
        foreach (var (pattern, replacement) in Equivalents) folded = folded.Replace(pattern, replacement, StringComparison.Ordinal);
        return WhitespaceRegex().Replace(folded, " ").Trim();
    }

    private static readonly (string, string)[] Equivalents =
    [
        (" corporation ", " corp "), (" joint stock company ", " jsc "), (" company limited ", " co ltd "),
        (" limited ", " ltd "), (" company ", " co "), (" cong ty cp ", " cong ty co phan "),
    ];

    private static IEnumerable<string> ProvinceAliases(string province)
    {
        var folded = EvidenceGrounding.Fold(province);
        yield return folded;
        yield return folded.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (folded == "ho chi minh") { yield return "hcm"; yield return "hcmc"; yield return "saigon"; yield return "sai gon"; }
    }

    private static string? Digits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var match = TaxDigitsRegex().Match(value.Replace(" ", string.Empty, StringComparison.Ordinal));
        return match.Success ? match.Value : value.Trim();
    }

    [GeneratedRegex(@"\d{10}", RegexOptions.CultureInvariant)]
    private static partial Regex TaxDigitsRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}

public enum IdentityOutcome { Top, Listed, Missed, ForeignAvoided, ForeignNamesake }

public sealed record IdentityScore(IdentityOutcome Outcome, string Method, int Candidates, string? Top);

public static class IdentityScorer
{
    /// <summary>
    /// Top: the first candidate is the right company. Listed: it is offered but not first.
    /// For a foreign company, offering any Vietnamese registry entry first is a namesake error.
    /// </summary>
    public static IdentityScore Score(EvalCompany truth, JsonElement response)
    {
        var entities = response.GetProperty("entities").EnumerateArray().ToArray();
        var numbers = entities.Select(entity => entity.TryGetProperty("registrationNumber", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null).ToArray();
        var method = response.TryGetProperty("resolutionMethod", out var m) ? m.ToString() : "?";
        var top = entities.Length == 0 ? null : $"{numbers[0] ?? "-"} {entities[0].GetProperty("displayName").GetString()}";
        var outcome = truth.IsForeign
            ? numbers.FirstOrDefault() is null ? IdentityOutcome.ForeignAvoided : IdentityOutcome.ForeignNamesake
            : numbers.FirstOrDefault() == truth.TaxCode ? IdentityOutcome.Top
            : numbers.Contains(truth.TaxCode) ? IdentityOutcome.Listed
            : IdentityOutcome.Missed;
        return new IdentityScore(outcome, method, entities.Length, top);
    }
}
