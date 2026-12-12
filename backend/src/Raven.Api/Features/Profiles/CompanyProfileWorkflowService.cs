using Microsoft.EntityFrameworkCore;
using Raven.Api.Data;
using Raven.Api.Features.Profiles.Generation;
using Raven.Api.Features.Profiles.Persistence;
using Raven.Api.Features.Research;
using Raven.Api.Features.Research.Coverage;
using Raven.Api.Features.Research.Events;

namespace Raven.Api.Features.Profiles;

/// <summary>Coordinates evidence-grounded generation and server-owned confirmation.</summary>
public sealed class CompanyProfileWorkflowService(
    RavenDbContext dbContext,
    IProfileGenerationService generationService,
    ICompanyProfilePersistenceService persistenceService,
    IResearchEventWriter eventWriter,
    IResearchExecutionContext executionContext,
    IResearchTelemetryFlusher? telemetryFlusher = null,
    ILogger<CompanyProfileWorkflowService>? logger = null) : ICompanyProfileWorkflowService
{
    public async Task<ProfileGenerationResponse?> GenerateAsync(Guid researchRunId, CancellationToken cancellationToken)
    {
        var run = await dbContext.ResearchRuns
            .SingleOrDefaultAsync(item => item.Id == researchRunId, cancellationToken);
        if (run is null)
        {
            return null;
        }

        if (run.Stage is not ResearchStage.EvidenceReady and not ResearchStage.AwaitingProfileConfirmation)
        {
            return Failed("invalid_stage", "Acquire evidence before generating a Company Profile.");
        }

        var company = await dbContext.Companies
            .SingleAsync(item => item.Id == run.CompanyId, cancellationToken);
        // A first-profile strengthening pass is a target-scoped normal run, but
        // it has no accepted base profile to patch. Generate that first profile
        // from the original approved evidence plus the newly acquired gap
        // evidence; otherwise the strengthening pass would discard the dossier
        // the user had already reviewed.
        var useCompanyEvidence = run.Mode == ResearchMode.TargetedEnrichment && run.BaseProfileVersionId is null;
        var sources = await dbContext.SourceDocuments
            .Where(item => useCompanyEvidence ? item.CompanyId == run.CompanyId : item.ResearchRunId == run.Id)
            .ToListAsync(cancellationToken);
        if (sources.Count == 0)
        {
            return Failed("no_evidence", "This research run has no acquired evidence to generate from.");
        }

        run.Stage = ResearchStage.GeneratingProfile;
        run.Status = ResearchRunStatus.Searching;
        run.Error = null;
        await dbContext.SaveChangesAsync(cancellationToken);
        var companySourceIds = await dbContext.SourceDocuments
            .AsNoTracking()
            .Where(item => item.CompanyId == company.Id)
            .Select(item => item.Id)
            .ToHashSetAsync(cancellationToken);
        var runSourceIds = sources.Select(item => item.Id).ToHashSet();
        using var telemetryScope = executionContext.Push(run.Id, stage: run.Stage);
        var result = await generationService.GenerateAsync(new ProfileGenerationInput(
            company.Id,
            run.Id,
            new ProfileIdentityHints(
                company.Name,
                company.LegalName,
                company.Website,
                company.Country,
                company.Headquarters,
                company.RegistrationNumber,
                run.ResearchHint),
            sources,
            new ProfileValidationContext(company.Id, run.Id, companySourceIds, runSourceIds, useCompanyEvidence)), cancellationToken);

        if (result.Failure is { Retryable: true } or { Code: Raven.Api.Features.Ai.Spend.BudgetedAiModelProvider.LimitReachedCode })
        {
            // A busy model or a reached spending limit is not a research failure: keep the acquired
            // evidence ready so the user can generate again without searching and crawling again.
            run.Status = ResearchRunStatus.Completed;
            run.Stage = ResearchStage.EvidenceReady;
            run.Error = result.Failure.Message;
            await dbContext.SaveChangesAsync(cancellationToken);
            await FlushTelemetryAsync(cancellationToken);
            return Failed(result.Failure.Code, result.Failure.Message, result);
        }

        if (!result.Succeeded || result.Candidate is null)
        {
            run.Status = ResearchRunStatus.Failed;
            run.Stage = ResearchStage.Failed;
            run.CompletedAt = DateTimeOffset.UtcNow;
            run.Error = result.Failure?.Message ?? "Profile generation did not return a valid candidate.";
            await dbContext.SaveChangesAsync(cancellationToken);
            await FlushTelemetryAsync(cancellationToken);
            return Failed(result.Failure?.Code ?? "profile_generation_failed", run.Error, result);
        }

        if (!CompanyProfileReadiness.IsConfirmableCandidate(result.Candidate))
        {
            run.Status = ResearchRunStatus.Failed;
            run.Stage = ResearchStage.Failed;
            run.CompletedAt = DateTimeOffset.UtcNow;
            run.Error = "RAVEN returned an identity-only profile preview without enough supported evidence to create a Company Profile.";
            await dbContext.SaveChangesAsync(cancellationToken);
            await FlushTelemetryAsync(cancellationToken);
            return Failed("profile_incomplete", run.Error, result);
        }

        var candidate = await persistenceService.SaveCandidateAsync(result.Candidate, cancellationToken);
        if (candidate is null)
        {
            run.Status = ResearchRunStatus.Failed;
            run.Stage = ResearchStage.Failed;
            run.CompletedAt = DateTimeOffset.UtcNow;
            run.Error = "The generated profile candidate could not be validated for this evidence set.";
            await dbContext.SaveChangesAsync(cancellationToken);
            await FlushTelemetryAsync(cancellationToken);
            return Failed("candidate_validation_failed", run.Error, result);
        }

        run.Status = ResearchRunStatus.Completed;
        run.Stage = ResearchStage.AwaitingProfileConfirmation;
        run.CompletedAt = DateTimeOffset.UtcNow;
        run.Error = null;
        await dbContext.SaveChangesAsync(cancellationToken);
        await WriteEventAsync(run, ResearchEventCategory.Profile, "profile_validation", ResearchEventStatus.Completed,
            $"Validated {candidate.Evidence.Count} evidence groups; candidate is ready for human confirmation.", cancellationToken);
        await FlushTelemetryAsync(cancellationToken);

        return ToResponse(result, candidate);
    }

    public async Task<CompanyProfileCandidate?> GetCandidateAsync(Guid researchRunId, CancellationToken cancellationToken)
    {
        if (!await dbContext.ResearchRuns.AnyAsync(run => run.Id == researchRunId, cancellationToken))
        {
            return null;
        }

        return await persistenceService.GetLatestCandidateForRunAsync(researchRunId, cancellationToken);
    }

    public async Task<CompanyProfileVersion?> ConfirmAsync(Guid researchRunId, Guid candidateId, CancellationToken cancellationToken)
    {
        var run = await dbContext.ResearchRuns
            .SingleOrDefaultAsync(item => item.Id == researchRunId, cancellationToken);
        if (run is null)
        {
            return null;
        }

        if (run.Status != ResearchRunStatus.Completed || run.Stage != ResearchStage.AwaitingProfileConfirmation)
        {
            throw new BadHttpRequestException("This research run is not waiting for your profile confirmation. No Company Profile was created.");
        }

        var candidate = await persistenceService.GetCandidateAsync(candidateId, cancellationToken);
        if (candidate is null || candidate.ResearchRunId != researchRunId)
        {
            return null;
        }

        if (!CompanyProfileReadiness.IsConfirmableCandidate(candidate))
        {
            throw new BadHttpRequestException("This profile preview is incomplete and has not created a Company Profile. Start or restore RAVEN Research to produce supported profile evidence.");
        }

        var profile = await persistenceService.ConfirmCandidateAsync(candidateId, cancellationToken);
        if (profile is null)
        {
            return null;
        }
        await WriteEventAsync(run, ResearchEventCategory.Profile, "profile_confirmation", ResearchEventStatus.Completed,
            $"Confirmed Company Profile version {profile.Version}.", cancellationToken);
        await FlushTelemetryAsync(cancellationToken);
        return profile;
    }

    public Task<CompanyProfileVersion?> GetCurrentAsync(Guid companyId, CancellationToken cancellationToken) =>
        persistenceService.GetCurrentProfileAsync(companyId, cancellationToken);

    public Task<IReadOnlyList<CompanyProfileVersion>> ListVersionsAsync(Guid companyId, CancellationToken cancellationToken) =>
        persistenceService.ListProfileVersionsAsync(companyId, cancellationToken);

    public Task<CompanyProfileVersion?> GetVersionAsync(Guid companyId, int version, CancellationToken cancellationToken) =>
        persistenceService.GetProfileVersionAsync(companyId, version, cancellationToken);

    private async Task WriteEventAsync(ResearchRun run, ResearchEventCategory category, string operation, ResearchEventStatus status, string? summary, CancellationToken cancellationToken) =>
        await eventWriter.WriteAsync(new ResearchEvent
        {
            ResearchRunId = run.Id,
            Stage = run.Stage,
            Category = category,
            Operation = operation,
            Status = status,
            Provider = "gemini",
            OutputSummary = summary
        }, cancellationToken);

    private async Task FlushTelemetryAsync(CancellationToken cancellationToken)
    {
        if (telemetryFlusher is null) return;
        try
        {
            await telemetryFlusher.FlushAsync(cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning(exception, "Could not flush profile execution telemetry; the workflow remains successful.");
        }
    }

    private static ProfileGenerationResponse Failed(string code, string message, ProfileGenerationResult? result = null) =>
        new(null, result?.Warnings ?? [message], result?.Provider ?? "gemini", result?.Model ?? Raven.Api.Features.Ai.GeminiModels.FlashLite,
            result?.PromptTemplateVersion ?? ProfileGenerationService.ProfilePromptTemplateVersion,
            (long)(result?.Duration.TotalMilliseconds ?? 0), result?.Usage,
            result?.Failure ?? new Raven.Api.Features.Ai.AiFailure(code, message, false));

    private static ProfileGenerationResponse ToResponse(ProfileGenerationResult result, CompanyProfileCandidate? candidate = null) =>
        new(candidate ?? result.Candidate, result.Warnings, result.Provider, result.Model, result.PromptTemplateVersion,
            (long)result.Duration.TotalMilliseconds, result.Usage, result.Failure);
}
