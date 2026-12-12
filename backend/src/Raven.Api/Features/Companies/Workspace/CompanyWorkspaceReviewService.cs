namespace Raven.Api.Features.Companies.Workspace;

/// <summary>
/// Builds a read-only, deterministic workspace review. An optional AI provider
/// can add suggestions after deterministic analysis; it cannot mutate a Company
/// or issue merge/archive/delete commands.
/// </summary>
public sealed class CompanyWorkspaceReviewService : ICompanyWorkspaceReviewService
{
    private readonly ICompanyHealthEvaluator healthEvaluator;
    private readonly ICompanyDuplicateGroupingService duplicateGroupingService;

    public CompanyWorkspaceReviewService(
        ICompanyHealthEvaluator? healthEvaluator = null,
        ICompanyDuplicateGroupingService? duplicateGroupingService = null)
    {
        this.healthEvaluator = healthEvaluator ?? new CompanyHealthEvaluator();
        this.duplicateGroupingService = duplicateGroupingService ?? new CompanyDuplicateGroupingService();
    }

    public WorkspaceReviewResponse Review(WorkspaceReviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var records = NormalizeRecords(request);
        var duplicateGroups = duplicateGroupingService.Group(records);
        var duplicateIds = duplicateGroups
            .SelectMany(group => group.Members)
            .Select(member => member.CompanyId)
            .ToHashSet();

        var companies = records
            .Select(snapshot => new WorkspaceReviewCompany(
                snapshot.Company.Id,
                snapshot.Company.Name,
                healthEvaluator.Evaluate(snapshot, duplicateIds.Contains(snapshot.Company.Id), request.AsOf)))
            .OrderBy(company => company.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(company => company.CompanyId)
            .ToArray();

        var recommendations = BuildRecommendations(companies, duplicateGroups);
        return new WorkspaceReviewResponse(companies, duplicateGroups, recommendations);
    }

    private static IReadOnlyList<CompanyWorkspaceSnapshot> NormalizeRecords(WorkspaceReviewRequest request)
    {
        return request.Companies
            .Where(snapshot => snapshot is not null)
            .Where(snapshot => request.IncludeArchived || !snapshot.IsArchived)
            .GroupBy(snapshot => snapshot.Company.Id)
            .Select(group => group
                .OrderByDescending(snapshot => snapshot.AcceptedProfile is not null)
                .ThenByDescending(snapshot => snapshot.Company.UpdatedAt)
                .First())
            .OrderBy(snapshot => snapshot.Company.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(snapshot => snapshot.Company.Id)
            .ToArray();
    }

    private static IReadOnlyList<WorkspaceReviewRecommendation> BuildRecommendations(
        IReadOnlyList<WorkspaceReviewCompany> companies,
        IReadOnlyList<CompanyDuplicateGroup> duplicateGroups)
    {
        var recommendations = new List<WorkspaceReviewRecommendation>();
        foreach (var group in duplicateGroups)
        {
            var company = group.Members[0];
            recommendations.Add(new WorkspaceReviewRecommendation(
                WorkspaceReviewRecommendationKind.PossibleDuplicate,
                company.CompanyId,
                "Possible duplicate records",
                $"RAVEN found {group.Members.Count} records with matching company identity signals.",
                group.Members.Select(member => member.CompanyId).ToArray(),
                [group.Rationale]));
        }

        foreach (var company in companies)
        {
            var health = company.Health;
            var recommendation = health.BaseStatus switch
            {
                CompanyHealthStatus.Unresearched => CreateHealthRecommendation(
                    WorkspaceReviewRecommendationKind.Unresearched,
                    company,
                    "Company has not been researched",
                    "No accepted profile or research evidence is recorded."),
                CompanyHealthStatus.Sparse => CreateHealthRecommendation(
                    WorkspaceReviewRecommendationKind.SparseProfile,
                    company,
                    "Sparse company profile",
                    "The accepted dossier has too little supported coverage for a healthy workspace record."),
                _ => null
            };

            if (recommendation is not null)
            {
                recommendations.Add(recommendation);
            }

            if (health.Flags.Contains(CompanyHealthStatus.Stale))
            {
                recommendations.Add(CreateHealthRecommendation(
                    WorkspaceReviewRecommendationKind.Stale,
                    company,
                    "Profile may be outdated",
                    "The last research run is outside the configured freshness window."));
            }

            if (health.Flags.Contains(CompanyHealthStatus.PendingUpdate))
            {
                recommendations.Add(CreateHealthRecommendation(
                    WorkspaceReviewRecommendationKind.PendingUpdate,
                    company,
                    "Pending research update",
                    "A refresh or monitoring run is ready for review."));
            }
        }

        return recommendations
            .OrderBy(recommendation => recommendation.Kind)
            .ThenBy(recommendation => recommendation.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(recommendation => recommendation.CompanyId)
            .ToArray();
    }

    private static WorkspaceReviewRecommendation CreateHealthRecommendation(
        WorkspaceReviewRecommendationKind kind,
        WorkspaceReviewCompany company,
        string title,
        string summary) => new(
        kind,
        company.CompanyId,
        title,
        summary,
        [],
        company.Health.Reasons,
        company.Health.Status);

    private static string Bound(string? value, int maxLength, string fallback)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        return normalized[..Math.Min(maxLength, normalized.Length)];
    }
}
