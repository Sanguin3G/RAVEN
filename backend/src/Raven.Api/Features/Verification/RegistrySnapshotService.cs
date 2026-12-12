using Microsoft.EntityFrameworkCore;
using Raven.Api.Data;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Profiles;
using Raven.Api.Features.Profiles.Generation;
using Raven.Api.Features.Research.Sources;

namespace Raven.Api.Features.Verification;

/// <summary>What the newest registry or business-directory source says about a company.</summary>
public sealed record RegistrySnapshot(
    CompanyLegalStatus Status,
    string? StatusDetail,
    string? LegalName,
    string? TaxId,
    string? Address,
    string? ActivityStartDate,
    DateTimeOffset RetrievedAt,
    Guid SourceDocumentId,
    string SourceUrl,
    SourceKind SourceKind,
    string? InternationalName = null);

public interface IRegistrySnapshotService
{
    Task<RegistrySnapshot?> GetLatestAsync(Guid companyId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads the company's stored registry sources directly. Accepted profile versions are
/// immutable, so this is how an older profile still gets a current registry status.
/// </summary>
public sealed class RegistrySnapshotService(RavenDbContext db) : IRegistrySnapshotService
{
    private const int MaxSourcesExamined = 10;

    public async Task<RegistrySnapshot?> GetLatestAsync(Guid companyId, CancellationToken cancellationToken = default)
    {
        var sources = await db.SourceDocuments
            .AsNoTracking()
            .Where(source => source.CompanyId == companyId &&
                             (source.SourceKind == SourceKind.OfficialBusinessRegistry ||
                              source.SourceKind == SourceKind.BusinessDirectory ||
                              source.SourceKind == SourceKind.BusinessRegistry))
            .Select(source => new { source.Id, source.Url, source.Content, source.StructuredFactsJson, source.RetrievedAt, source.SourceKind })
            .ToListAsync(cancellationToken);

        // SQLite cannot order by DateTimeOffset server-side, so order the bounded set here.
        foreach (var source in sources
                     .OrderByDescending(source => source.SourceKind == SourceKind.OfficialBusinessRegistry)
                     .ThenByDescending(source => source.RetrievedAt)
                     .Take(MaxSourcesExamined))
        {
            var facts = RegistryFacts.Read(source.Content, source.StructuredFactsJson);
            if (facts is null) continue;

            return new RegistrySnapshot(
                RegistryFacts.ParseStatus(facts.Status),
                facts.Status?.Trim(),
                facts.LegalName?.Trim(),
                facts.TaxId is null ? null : VietnamTaxCode.Normalize(facts.TaxId) ?? facts.TaxId.Trim(),
                facts.RegisteredAddress?.Trim(),
                facts.ActivityStartDate,
                source.RetrievedAt,
                source.Id,
                source.Url,
                source.SourceKind,
                facts.InternationalName?.Trim());
        }

        return null;
    }
}
