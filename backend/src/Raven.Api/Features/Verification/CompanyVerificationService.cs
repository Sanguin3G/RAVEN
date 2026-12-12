using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Raven.Api.Data;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Profiles;
using Raven.Api.Features.Profiles.Generation;
using Raven.Api.Features.Profiles.Persistence;
using Raven.Api.Features.Research.Sources;

namespace Raven.Api.Features.Verification;

[JsonConverter(typeof(JsonStringEnumConverter<VerificationOutcome>))]
public enum VerificationOutcome
{
    /// <summary>The check could not run, usually because a source is missing.</summary>
    Unknown,
    Pass,
    Warn,
    Fail
}

public sealed record VerificationCheck(
    string Key,
    string Label,
    VerificationOutcome Outcome,
    string Detail,
    string? SourceUrl = null);

public sealed record CompanyVerificationResponse(
    RegistrySnapshot? Registry,
    IReadOnlyList<VerificationCheck> Checks,
    DateTimeOffset CheckedAt);

public interface ICompanyVerificationService
{
    Task<CompanyVerificationResponse?> VerifyAsync(Guid companyId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Rule-based legitimacy checks over the company record, its stored sources and public
/// registries. No model is involved, so the same inputs always give the same verdicts.
/// The checks flag risk; passing them does not prove a company is genuine.
/// </summary>
public sealed partial class CompanyVerificationService(
    RavenDbContext db,
    IRegistrySnapshotService registry,
    ICompanyProfilePersistenceService profiles,
    IDomainRegistrationLookup domains,
    TimeProvider clock) : ICompanyVerificationService
{
    public const int IndependentSourcesWanted = 3;
    private static readonly TimeSpan YoungAge = TimeSpan.FromDays(365);

    private static readonly SourceKind[] IndependentKinds =
        [SourceKind.News, SourceKind.ExternalWebsite, SourceKind.TopCv, SourceKind.LinkedIn];

    public async Task<CompanyVerificationResponse?> VerifyAsync(Guid companyId, CancellationToken cancellationToken = default)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(item => item.Id == companyId, cancellationToken);
        if (company is null) return null;

        // The accepted profile fills identifiers the user never typed into the company record.
        var profile = await profiles.GetCurrentProfileAsync(companyId, cancellationToken);
        var identity = new IdentityFacts(
            FirstOf(company.RegistrationNumber, profile?.RegistrationNumberOrTaxId),
            FirstOf(company.LegalName, profile?.LegalName),
            FirstOf(company.Website, profile?.Website),
            FirstOf(company.Country, profile?.Country),
            company.Name);
        var snapshot = await registry.GetLatestAsync(companyId, cancellationToken);

        // A registry page for another tax code describes another company (search often
        // returns a namesake). Report the conflict, then ignore that page's facts.
        var conflict = RegistryMatch(identity, snapshot);
        if (conflict.Outcome == VerificationOutcome.Fail) snapshot = null;
        var missingRegistry = conflict.Outcome == VerificationOutcome.Fail
            ? "The stored registry page is for a different company, so its facts were not used."
            : "No registry or business-directory page is stored. Research tax registration to check.";
        var sources = await db.SourceDocuments.AsNoTracking()
            .Where(source => source.CompanyId == companyId)
            .Select(source => new SourceFacts(source.Url, source.SourceDomain, source.SourceKind, source.Content))
            .ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var taxId = snapshot?.TaxId ?? identity.TaxId;
        var websiteDomain = RdapDomainRegistrationLookup.RegistrableDomain(identity.Website);

        DomainRegistration? domain = websiteDomain is null ? null : await domains.LookupAsync(websiteDomain, cancellationToken);

        return new CompanyVerificationResponse(snapshot,
        [
            RegistryStatus(snapshot, missingRegistry),
            TaxCode(identity.Country, taxId, snapshot),
            conflict,
            OperatingHistory(snapshot, missingRegistry, now),
            DomainAge(identity.Website, domain, now),
            WebsiteShowsTaxCode(sources, taxId),
            IndependentCoverage(sources, websiteDomain)
        ], now);
    }

    private static VerificationCheck RegistryStatus(RegistrySnapshot? snapshot, string missing)
    {
        const string key = "registry-status", label = "Registry status";
        if (snapshot is null) return new(key, label, VerificationOutcome.Unknown, missing);

        var detail = $"Reported as \"{snapshot.StatusDetail ?? snapshot.Status.ToString()}\".";
        return snapshot.Status switch
        {
            CompanyLegalStatus.Active => new(key, label, VerificationOutcome.Pass, detail, snapshot.SourceUrl),
            CompanyLegalStatus.Closed => new(key, label, VerificationOutcome.Fail, $"{detail} The company is closed.", snapshot.SourceUrl),
            CompanyLegalStatus.NotAtRegisteredAddress => new(key, label, VerificationOutcome.Fail,
                $"{detail} Tax authorities could not find it at its registered address, a common sign of a shell company.", snapshot.SourceUrl),
            CompanyLegalStatus.Suspended => new(key, label, VerificationOutcome.Warn, $"{detail} Business is suspended.", snapshot.SourceUrl),
            _ => new(key, label, VerificationOutcome.Unknown, $"{detail} The wording was not recognised.", snapshot.SourceUrl)
        };
    }

    private static string? FirstOf(params string?[] values) =>
        values.Select(value => value?.Trim()).FirstOrDefault(value => !string.IsNullOrEmpty(value));

    private static VerificationCheck TaxCode(string? country, string? taxId, RegistrySnapshot? snapshot)
    {
        const string key = "tax-code", label = "Tax code format";
        if (string.IsNullOrWhiteSpace(taxId))
        {
            return new(key, label, VerificationOutcome.Unknown, "No tax code on record.");
        }

        if (!VietnamTaxCode.AppliesTo(country) && snapshot is null)
        {
            return new(key, label, VerificationOutcome.Unknown, $"No format rule for {country ?? "this country"}.");
        }

        return VietnamTaxCode.IsValid(taxId)
            ? new(key, label, VerificationOutcome.Pass, $"{taxId} has a valid check digit.")
            : new(key, label, VerificationOutcome.Fail, $"{taxId} is not a valid Vietnamese tax code.");
    }

    private static VerificationCheck RegistryMatch(IdentityFacts company, RegistrySnapshot? snapshot)
    {
        const string key = "registry-match", label = "Matches the registry";
        if (snapshot is null) return new(key, label, VerificationOutcome.Unknown, "No registry page to compare with.");

        var entered = VietnamTaxCode.Normalize(company.TaxId) ?? company.TaxId;
        if (!string.IsNullOrWhiteSpace(entered) && snapshot.TaxId is not null && entered != snapshot.TaxId)
        {
            return new(key, label, VerificationOutcome.Fail,
                $"The registry page lists tax code {snapshot.TaxId}, but this company's tax ID on record is {entered}. It may describe a different company.", snapshot.SourceUrl);
        }

        // Without a tax code, a page whose names share no distinctive word with this
        // company is a namesake found by search ("70mai" and CÔNG TY CỔ PHẦN TAIMAI VIỆT NAM).
        string?[] ours = [company.Name, company.LegalName], theirs = [snapshot.LegalName, snapshot.InternationalName];
        if (string.IsNullOrWhiteSpace(entered) && CompanyNames.HasDistinctiveWord(ours) && CompanyNames.HasDistinctiveWord(theirs) &&
            !CompanyNames.ShareDistinctiveWord(ours, theirs))
        {
            return new(key, label, VerificationOutcome.Fail,
                $"The registry page is for \"{snapshot.LegalName}\" ({snapshot.TaxId}), whose name shares nothing with this company's. It is probably a namesake.", snapshot.SourceUrl);
        }

        if (!string.IsNullOrWhiteSpace(company.LegalName) && snapshot.LegalName is not null &&
            EvidenceGrounding.Fold(company.LegalName) != EvidenceGrounding.Fold(snapshot.LegalName))
        {
            return new(key, label, VerificationOutcome.Warn,
                $"Legal name on record is \"{company.LegalName}\"; the registry says \"{snapshot.LegalName}\".", snapshot.SourceUrl);
        }

        var compared = new[] { entered is null ? null : "tax code", company.LegalName is null ? null : "legal name" }.OfType<string>().ToArray();
        return compared.Length == 0
            ? new(key, label, VerificationOutcome.Unknown, "Add the tax code or legal name to compare with the registry.", snapshot.SourceUrl)
            : new(key, label, VerificationOutcome.Pass, $"The {string.Join(" and ", compared)} match the registry.", snapshot.SourceUrl);
    }

    private static VerificationCheck OperatingHistory(RegistrySnapshot? snapshot, string missing, DateTimeOffset now)
    {
        const string key = "operating-history", label = "Operating history";
        if (snapshot is null) return new(key, label, VerificationOutcome.Unknown, missing);
        if (snapshot.ActivityStartDate is not { } started ||
            !DateTimeOffset.TryParse(started, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var since))
        {
            return new(key, label, VerificationOutcome.Unknown, "The registry page gives no start date.", snapshot?.SourceUrl);
        }

        var age = now - since;
        return age < YoungAge
            ? new(key, label, VerificationOutcome.Warn, $"Registered on {started}, less than a year ago.", snapshot.SourceUrl)
            : new(key, label, VerificationOutcome.Pass, $"Operating since {started} ({(int)(age.TotalDays / 365.25)} years).", snapshot.SourceUrl);
    }

    private static VerificationCheck DomainAge(string? website, DomainRegistration? domain, DateTimeOffset now)
    {
        const string key = "domain-age", label = "Website domain age";
        if (domain is null) return new(key, label, VerificationOutcome.Unknown, "No website on record.");
        if (domain.RegisteredAt is not { } registeredAt)
        {
            return new(key, label, VerificationOutcome.Unknown, $"{domain.Domain}: {domain.Problem ?? "the registry gives no registration date."}");
        }

        var registered = registeredAt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return now - registeredAt < YoungAge
            ? new(key, label, VerificationOutcome.Warn, $"{domain.Domain} was registered on {registered}, less than a year ago.", website)
            : new(key, label, VerificationOutcome.Pass, $"{domain.Domain} was registered on {registered}.", website);
    }

    private static VerificationCheck WebsiteShowsTaxCode(IReadOnlyCollection<SourceFacts> sources, string? taxId)
    {
        const string key = "website-tax-code", label = "Website shows the tax code";
        var pages = sources.Where(source => source.Kind == SourceKind.OfficialWebsite).ToArray();
        if (pages.Length == 0) return new(key, label, VerificationOutcome.Unknown, "No pages from the company's website are stored.");
        var digits = taxId is null ? null : new string(taxId.Where(char.IsAsciiDigit).ToArray());
        if (string.IsNullOrEmpty(digits) || digits.Length < 10) return new(key, label, VerificationOutcome.Unknown, "No tax code on record to look for.");

        // Vietnamese business sites normally print the tax code ("MST") in the footer,
        // sometimes grouped as "0101 248 141"; it must stand alone, not inside a longer number.
        var code = new Regex($@"(?<!\d){digits[..10]}(?!\d)", RegexOptions.CultureInvariant);
        var withCode = pages.FirstOrDefault(page => page.Content is not null &&
                                                    code.IsMatch(DigitSeparatorRegex().Replace(page.Content, string.Empty)));
        return withCode is not null
            ? new(key, label, VerificationOutcome.Pass, $"Tax code {taxId} appears on the company's own website.", withCode.Url)
            : new(key, label, VerificationOutcome.Warn,
                $"None of the {pages.Length} stored website page(s) shows tax code {taxId}. Check the site's footer or contact page.");
    }

    private static VerificationCheck IndependentCoverage(IReadOnlyCollection<SourceFacts> sources, string? websiteDomain)
    {
        const string key = "independent-sources", label = "Independent coverage";
        var domains = sources
            .Where(source => IndependentKinds.Contains(source.Kind))
            .Select(source => RdapDomainRegistrationLookup.RegistrableDomain(source.Domain ?? source.Url))
            .OfType<string>()
            .Where(domain => domain != websiteDomain)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var detail = domains.Length == 0
            ? "No stored news, job or third-party page mentions the company; only its own site and directories do."
            : $"{domains.Length} independent site(s) among stored sources: {string.Join(", ", domains.Take(5))}.";
        return new(key, label, domains.Length >= IndependentSourcesWanted ? VerificationOutcome.Pass : VerificationOutcome.Warn, detail);
    }

    private sealed record IdentityFacts(string? TaxId, string? LegalName, string? Website, string? Country, string? Name = null);

    private sealed record SourceFacts(string Url, string? Domain, SourceKind Kind, string? Content);

    [GeneratedRegex(@"(?<=\d)[ .\-](?=\d)", RegexOptions.CultureInvariant)]
    private static partial Regex DigitSeparatorRegex();
}
