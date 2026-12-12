using System.Collections.ObjectModel;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Raven.Api.Features.Companies;

namespace Raven.Api.Features.Research.Identity;

/// <summary>
/// Coordinates the identity preflight boundary. The knowledge resolver only
/// describes identity topology; <see cref="IdentityResolutionPolicy"/> owns
/// the workflow decision.
/// </summary>
public interface IIdentityResolutionService
{
    Task<IdentityResolutionServiceResult> ResolveAsync(
        IdentityResolutionRequest? request,
        CancellationToken cancellationToken = default);
}

public sealed record IdentityResolutionServiceResult(
    IdentityResolutionResponse? Response,
    IReadOnlyDictionary<string, string[]> ValidationErrors)
{
    public bool IsValid => ValidationErrors.Count == 0;

    public static IdentityResolutionServiceResult Valid(IdentityResolutionResponse response) =>
        new(response, EmptyErrors());

    public static IdentityResolutionServiceResult Invalid(
        IReadOnlyDictionary<string, string[]> errors) =>
        new(null, errors);

    private static IReadOnlyDictionary<string, string[]> EmptyErrors() =>
        new ReadOnlyDictionary<string, string[]>(new Dictionary<string, string[]>());
}

public sealed class IdentityResolutionService(
    IIdentityKnowledgeResolver knowledgeResolver,
    IdentityResolutionPolicy policy,
    IRegistryIdentitySearch? registrySearch = null,
    IMemoryCache? cache = null) : IIdentityResolutionService
{
    private static readonly TimeSpan KnowledgeCacheLifetime = TimeSpan.FromHours(12);
    private const int MaxRegistryConfirmations = 3;
    private const string ManualTemporaryId = "user-exact";
    private const int MaxNameLength = 240;
    private const int MaxOptionalHintLength = 240;
    private const int MaxResearchHintLength = 1_000;
    private const int MaxGuidanceContextLength = 1_200;

    public async Task<IdentityResolutionServiceResult> ResolveAsync(
        IdentityResolutionRequest? request,
        CancellationToken cancellationToken = default)
    {
        var errors = Validate(request);
        if (errors.Count > 0)
        {
            return IdentityResolutionServiceResult.Invalid(errors);
        }

        var normalized = Normalize(request!);

        // This is an explicit user action: the user is confirming the exact
        // supplied identity string, not claiming that model knowledge verified
        // any company fact.
        if (normalized.ConfirmExactName)
        {
            return IdentityResolutionServiceResult.Valid(CreateExactNameResponse(normalized));
        }

        if (!normalized.GuidedRefinement && TryResolveExplicit(normalized, out var explicitResponse))
        {
            return IdentityResolutionServiceResult.Valid(explicitResponse);
        }

        // Registry first: candidates found there carry a tax code and a source page,
        // and finding them costs one search instead of a model call. An exact name match
        // settles it. Brand names that differ from the legal name ("MoMo", "Vinamilk")
        // only match loosely, so the model is asked and its answer checked below.
        IReadOnlyList<IdentityOption> registered = [];
        var useRegistry = !normalized.GuidedRefinement && registrySearch is not null && RegistryIdentitySearch.AppliesTo(normalized);
        if (useRegistry)
        {
            registered = await registrySearch!.FindAsync(normalized.Name!, cancellationToken);
            if (registered.Any(option => option.RelationshipToQuery == IdentityRelationshipToQuery.Exact) ||
                (registered.Count > 0 && !normalized.AllowModelKnowledge))
            {
                return IdentityResolutionServiceResult.Valid(FromRegistry(normalized, registered));
            }
        }

        if (!normalized.AllowModelKnowledge)
        {
            return IdentityResolutionServiceResult.Valid(new IdentityResolutionResponse(
                IdentityResolutionStatus.NeedsMoreInfo,
                IdentityAmbiguityType.Unclear,
                null,
                [],
                [IdentityHintKind.Website, IdentityHintKind.Country],
                "Add a website or country, or confirm the exact name to continue.",
                IdentityResolutionMethod.ModelKnowledge));
        }

        IdentityTopologyResponse topology;
        try
        {
            // One logical knowledge call per attempt. Search and crawl are not
            // dependencies of this service and therefore cannot run here.
            // Identical requests get the cached answer: retrying the same name
            // should not pay for the same model call twice.
            var key = $"identity-knowledge:{JsonSerializer.Serialize(normalized)}";
            if (cache is null || !cache.TryGetValue(key, out IdentityTopologyResponse? cached) || cached is null)
            {
                topology = await knowledgeResolver.ResolveAsync(normalized, cancellationToken);
                if (topology.Failure is null) cache?.Set(key, topology, KnowledgeCacheLifetime);
            }
            else
            {
                topology = cached;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            topology = new IdentityTopologyResponse(
                IdentityQueryInterpretation.Unknown,
                [],
                [],
                Message: "RAVEN couldn't confidently resolve this organization right now.",
                Failure: new AiFailureInfo(
                    "identity_resolution_failed",
                    "The identity resolver was unavailable or returned an invalid result.",
                    Retryable: true));
        }

        var derived = policy.Derive(topology, normalized);
        if (!normalized.GuidedRefinement)
        {
            return IdentityResolutionServiceResult.Valid(useRegistry
                ? await ConfirmWithRegistryAsync(derived, registered, cancellationToken)
                : derived);
        }

        // Guided help is advice only. Even if the model happened to describe a
        // specific entity, this user-initiated call can never resolve or select
        // it; the user must edit the original form and submit a new attempt.
        return IdentityResolutionServiceResult.Valid(derived with
        {
            Status = IdentityResolutionStatus.NeedsMoreInfo,
            AmbiguityType = IdentityAmbiguityType.Unclear,
            RecommendedEntityId = null,
            Entities = [],
            Message = derived.Message ?? "Add a detail that distinguishes the organization from the choices already shown."
        });
    }

    /// <summary>
    /// One exact match for a multi-word name is taken as the company. Otherwise the user picks:
    /// a one-word name such as "FPT" usually matches a whole group of companies.
    /// </summary>
    private static IdentityResolutionResponse FromRegistry(IdentityResolutionRequest request, IReadOnlyList<IdentityOption> registered)
    {
        var multiWord = request.Name!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 1;
        return registered.Count == 1 && multiWord && registered[0].RelationshipToQuery == IdentityRelationshipToQuery.Exact
            ? new IdentityResolutionResponse(
                IdentityResolutionStatus.Resolved,
                IdentityAmbiguityType.None,
                registered[0].TemporaryId,
                registered, [],
                "Found in the business registry.",
                IdentityResolutionMethod.RegistrySearch)
            : new IdentityResolutionResponse(
                IdentityResolutionStatus.Ambiguous,
                IdentityAmbiguityType.NameCollision,
                null,
                registered, [],
                registered.Count == 1
                    ? "Found one registered company with this name. Confirm it is the one to research."
                    : $"Found {registered.Count} registered companies with this name. Choose the one to research.",
                IdentityResolutionMethod.RegistrySearch);
    }

    /// <summary>
    /// The model names the company; the registry confirms it. A suggestion whose legal or
    /// display name matches exactly one registry entry gains that entry's tax code and link.
    /// Entries with a tax code come first: confirmed suggestions, then the loose registry
    /// matches from the first search, then unconfirmed suggestions (the model often gives an
    /// English legal name the Vietnamese registry cannot match). Unless the model's pick was
    /// confirmed, the user chooses.
    /// </summary>
    private async Task<IdentityResolutionResponse> ConfirmWithRegistryAsync(
        IdentityResolutionResponse response,
        IReadOnlyList<IdentityOption> registered,
        CancellationToken cancellationToken)
    {
        var entities = new List<IdentityOption>();
        foreach (var (entity, index) in response.Entities.Select((entity, index) => (entity, index)))
        {
            var match = index < MaxRegistryConfirmations ? await FindRegisteredAsync(entity, cancellationToken) : null;
            entities.Add(match is null ? entity : entity with
            {
                LegalName = match.LegalName,
                Country = entity.Country ?? match.Country,
                RegistrationNumber = match.RegistrationNumber,
                SourceUrl = match.SourceUrl,
            });
        }

        var confirmed = entities.Select(entity => entity.RegistrationNumber).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var extra = registered.Where(option => !confirmed.Contains(option.RegistrationNumber ?? string.Empty)).ToArray();
        var all = entities.Where(entity => entity.RegistrationNumber is not null)
            .Concat(extra)
            .Concat(entities.Where(entity => entity.RegistrationNumber is null))
            .ToArray();
        var pickConfirmed = response.Status == IdentityResolutionStatus.Resolved &&
                            entities.Any(entity => entity.TemporaryId == response.RecommendedEntityId && entity.RegistrationNumber is not null);
        if (pickConfirmed || extra.Length == 0) return response with { Entities = all };

        return response with
        {
            Status = IdentityResolutionStatus.Ambiguous,
            AmbiguityType = response.AmbiguityType == IdentityAmbiguityType.None ? IdentityAmbiguityType.NameCollision : response.AmbiguityType,
            RecommendedEntityId = null,
            Entities = all,
            Message = "Choose the company to research. Entries with a tax code were found in the business registry.",
        };
    }

    private async Task<IdentityOption?> FindRegisteredAsync(IdentityOption entity, CancellationToken cancellationToken)
    {
        // A one-word name ("Sun Group" is "sun" once legal forms are removed) is shared by
        // too many registered companies to confirm anything.
        foreach (var name in new[] { entity.LegalName, entity.DisplayName }
                     .Where(name => CompanyNames.Core(name).Contains(' ', StringComparison.Ordinal)).Distinct())
        {
            var exact = (await registrySearch!.FindAsync(name!, cancellationToken))
                .Where(option => option.RelationshipToQuery == IdentityRelationshipToQuery.Exact)
                .ToArray();
            if (exact.Length == 1) return exact[0];
        }

        return null;
    }

    private static IdentityResolutionResponse CreateExactNameResponse(
        IdentityResolutionRequest request)
    {
        var option = new IdentityOption(
            ManualTemporaryId,
            request.Name!,
            request.LegalName,
            request.Country,
            request.Headquarters,
            NormalizeDomain(request.Website),
            IdentityEntityType.Company,
            ParentTemporaryId: null,
            IdentityRelationshipToQuery.Exact,
            IdentityConfidence.High,
            "The exact name and hints supplied by the user.");

        return new IdentityResolutionResponse(
            IdentityResolutionStatus.Resolved,
            IdentityAmbiguityType.None,
            ManualTemporaryId,
            [option],
            [],
            "Researching the exact name you provided.",
            IdentityResolutionMethod.UserConfirmedExactInput);
    }

    private static bool TryResolveExplicit(IdentityResolutionRequest request, out IdentityResolutionResponse response)
    {
        var domain = NormalizeDomain(request.Website);
        var scopedRegistration = !string.IsNullOrWhiteSpace(request.RegistrationNumber) &&
                                 (!string.IsNullOrWhiteSpace(request.Country) || !string.IsNullOrWhiteSpace(request.Headquarters));
        if (domain is null && !scopedRegistration)
        {
            response = null!;
            return false;
        }

        var option = new IdentityOption(
            "explicit-identifier",
            request.Name!,
            request.LegalName,
            request.Country,
            request.Headquarters,
            domain,
            IdentityEntityType.Company,
            null,
            IdentityRelationshipToQuery.Exact,
            IdentityConfidence.High,
            "Identity supplied directly by the user.");
        response = new IdentityResolutionResponse(
            IdentityResolutionStatus.Resolved,
            IdentityAmbiguityType.None,
            option.TemporaryId,
            [option], [],
            "Company identity supplied directly.",
            IdentityResolutionMethod.ExplicitIdentifier);
        return true;
    }

    private static IdentityResolutionRequest Normalize(IdentityResolutionRequest request) =>
        request with
        {
            Name = request.Name!.Trim(),
            LegalName = NormalizeOptional(request.LegalName),
            Website = NormalizeOptional(request.Website),
            Country = NormalizeOptional(request.Country),
            RegistrationNumber = NormalizeOptional(request.RegistrationNumber),
            Headquarters = NormalizeOptional(request.Headquarters),
            ResearchHint = NormalizeOptional(request.ResearchHint),
            ConfirmExactName = request.ConfirmExactName,
            AllowModelKnowledge = request.AllowModelKnowledge,
            GuidedRefinement = request.GuidedRefinement,
            GuidanceContext = NormalizeOptional(request.GuidanceContext)
        };

    private static Dictionary<string, string[]> Validate(IdentityResolutionRequest? request)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        if (request is null)
        {
            errors["request"] = ["An identity request is required."];
            return errors;
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            errors[nameof(request.Name)] = ["A company name is required."];
        }
        else if (request.Name.Trim().Length > MaxNameLength)
        {
            errors[nameof(request.Name)] = [$"Company name must be {MaxNameLength} characters or fewer."];
        }

        ValidateOptionalLength(errors, nameof(request.LegalName), request.LegalName, MaxOptionalHintLength);
        ValidateOptionalLength(errors, nameof(request.Website), request.Website, MaxOptionalHintLength);
        ValidateOptionalLength(errors, nameof(request.Country), request.Country, MaxOptionalHintLength);
        ValidateOptionalLength(errors, nameof(request.RegistrationNumber), request.RegistrationNumber, MaxOptionalHintLength);
        ValidateOptionalLength(errors, nameof(request.Headquarters), request.Headquarters, MaxOptionalHintLength);
        ValidateOptionalLength(errors, nameof(request.ResearchHint), request.ResearchHint, MaxResearchHintLength);
        ValidateOptionalLength(errors, nameof(request.GuidanceContext), request.GuidanceContext, MaxGuidanceContextLength);

        if (!string.IsNullOrWhiteSpace(request.Website) && NormalizeDomain(request.Website) is null)
        {
            errors[nameof(request.Website)] = ["Website must be a valid HTTP(S) URL or domain."];
        }

        if (!string.IsNullOrWhiteSpace(request.RegistrationNumber) &&
            VietnamTaxCode.AppliesTo(request.Country) &&
            !VietnamTaxCode.IsValid(request.RegistrationNumber))
        {
            errors[nameof(request.RegistrationNumber)] =
                ["This is not a valid Vietnamese tax code (MST): expected 10 digits, or 13 for a branch, with a correct check digit."];
        }

        return errors;
    }

    private static void ValidateOptionalLength(
        IDictionary<string, string[]> errors,
        string property,
        string? value,
        int maxLength)
    {
        if (!string.IsNullOrWhiteSpace(value) && value.Trim().Length > maxLength)
        {
            errors[property] = [$"{property} must be {maxLength} characters or fewer."];
        }
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeDomain(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var candidate = value.Trim();
        if (!candidate.Contains("://", StringComparison.Ordinal))
        {
            candidate = $"https://{candidate}";
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            uri.Host.Contains(' ', StringComparison.Ordinal))
        {
            return null;
        }

        var host = uri.Host.TrimEnd('.').ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }
}
