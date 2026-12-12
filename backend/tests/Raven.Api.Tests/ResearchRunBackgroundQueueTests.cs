using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Raven.Api.Data;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Research;

namespace Raven.Api.Tests;

public sealed class ResearchRunBackgroundQueueTests
{
    [Fact]
    public async Task A_run_whose_research_crashes_is_marked_failed_instead_of_running_forever()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var services = new ServiceCollection()
            .AddLogging()
            .AddDbContext<RavenDbContext>(options => options.UseSqlite(connection))
            .AddScoped(_ => DispatchProxy.Create<IResearchCompanyService, CrashingResearch>())
            .BuildServiceProvider();
        var company = new Company { Name = "Example JSC" };
        var run = new ResearchRun
        {
            CompanyId = company.Id,
            RequestedSearchProvider = "fake-search",
            RequestedCrawlerProvider = "fake-crawler",
            Status = ResearchRunStatus.Searching,
            Stage = ResearchStage.Identifying,
        };
        using (var scope = services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RavenDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Companies.Add(company);
            db.ResearchRuns.Add(run);
            await db.SaveChangesAsync();
        }

        var queue = new ResearchRunBackgroundQueue(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<ResearchRunBackgroundQueue>.Instance);
        await queue.StartAsync(CancellationToken.None);
        await queue.EnqueueAsync(run.Id, company.Id, new DiscoverResearchRequest());

        ResearchRun? stored = null;
        for (var attempt = 0; attempt < 50 && stored?.Stage != ResearchStage.Failed; attempt++)
        {
            await Task.Delay(50);
            using var scope = services.CreateScope();
            stored = await scope.ServiceProvider.GetRequiredService<RavenDbContext>().ResearchRuns.AsNoTracking().SingleAsync();
        }

        await queue.StopAsync(CancellationToken.None);
        Assert.Equal(ResearchStage.Failed, stored!.Stage);
        Assert.Equal(ResearchRunStatus.Failed, stored.Status);
        Assert.Contains("stopped unexpectedly", stored.Error);
    }

    /// <summary>Every call fails the way a locked database does.</summary>
    public class CrashingResearch : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new DbUpdateException("SQLite Error 5: 'database is locked'.");
    }
}
