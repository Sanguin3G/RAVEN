using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Raven.Api.Data;
using Raven.Api.Features.Ai;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Profiles;
using Raven.Api.Features.Profiles.Generation;
using Raven.Api.Features.Profiles.Persistence;
using Raven.Api.Features.Research;
using Raven.Api.Features.Research.Events;
using Raven.Api.Features.Research.Sources;

namespace Raven.Api.Tests;

public sealed class ProfileWorkflowRetryTests : IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly RavenDbContext db;
    private readonly Guid runId = Guid.NewGuid();

    public ProfileWorkflowRetryTests()
    {
        connection.Open();
        db = new RavenDbContext(new DbContextOptionsBuilder<RavenDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        var company = new Company { Name = "Example JSC" };
        db.Companies.Add(company);
        db.ResearchRuns.Add(new ResearchRun
        {
            Id = runId,
            CompanyId = company.Id,
            RequestedSearchProvider = "fake-search",
            RequestedCrawlerProvider = "fake-crawler",
            Status = ResearchRunStatus.Completed,
            Stage = ResearchStage.EvidenceReady,
        });
        db.SourceDocuments.Add(new SourceDocument
        {
            CompanyId = company.Id,
            ResearchRunId = runId,
            Url = "https://example.com/about",
            NormalizedUrl = "https://example.com/about",
            SourceKind = SourceKind.OfficialWebsite,
            RetrievedAt = DateTimeOffset.UtcNow,
            Content = "Example JSC makes examples.",
            ContentHash = "hash",
            CrawlerProvider = "fake-crawler",
        });
        db.SaveChanges();
    }

    public void Dispose()
    {
        db.Dispose();
        connection.Dispose();
    }

    [Theory]
    [InlineData("unavailable", true, ResearchStage.EvidenceReady)]
    [InlineData("ai_spending_limit_reached", false, ResearchStage.EvidenceReady)]
    [InlineData("invalid_request", false, ResearchStage.Failed)]
    public async Task A_temporary_model_failure_keeps_the_evidence_ready_to_generate_again(string code, bool retryable, ResearchStage expected)
    {
        var failure = new AiFailure(code, "Gemini could not answer.", retryable, 503);
        var service = new CompanyProfileWorkflowService(db, new FailingGenerator(failure), new CompanyProfilePersistenceService(db),
            new EfResearchEventWriter(db), new ResearchExecutionContext());

        var response = await service.GenerateAsync(runId, CancellationToken.None);

        Assert.Null(response!.Candidate);
        Assert.Equal(retryable, response.Failure!.Retryable);
        var run = await db.ResearchRuns.AsNoTracking().SingleAsync(item => item.Id == runId);
        Assert.Equal(expected, run.Stage);
        Assert.Equal(failure.Message, run.Error);
    }

    private sealed class FailingGenerator(AiFailure failure) : IProfileGenerationService
    {
        public Task<ProfileGenerationResult> GenerateAsync(ProfileGenerationInput input, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileGenerationResult(null, [], "gemini", "test-model", "v1", TimeSpan.Zero, Failure: failure));
    }
}
