using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Raven.Api.Data;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Profiles;
using Raven.Api.Features.Research;
using Raven.Api.Features.Research.Sources;
using Raven.Api.Features.Verification;

namespace Raven.Api.Tests;

public sealed class VerificationTests : IDisposable
{
    private static readonly Guid CompanyId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid RunId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly SqliteConnection connection = new("Data Source=:memory:");
    private readonly RavenDbContext db;

    public VerificationTests()
    {
        connection.Open();
        db = new RavenDbContext(new DbContextOptionsBuilder<RavenDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        var company = new Company { Id = CompanyId, Name = "Example JSC", Country = "Vietnam" };
        db.Companies.Add(company);
        db.ResearchRuns.Add(new ResearchRun
        {
            Id = RunId,
            CompanyId = CompanyId,
            RequestedSearchProvider = "fake-search",
            RequestedCrawlerProvider = "fake-crawler",
            Status = ResearchRunStatus.Completed,
            Stage = ResearchStage.AwaitingProfileConfirmation
        });
        db.SaveChanges();
    }

    public void Dispose()
    {
        db.Dispose();
        connection.Dispose();
    }

    [Fact]
    public async Task Registry_snapshot_is_null_without_a_registry_source()
    {
        AddSource("https://example.com/about", SourceKind.OfficialWebsite, "Mã số thuế 0101248141\nTình trạng Ngừng hoạt động", DateTimeOffset.UtcNow);

        Assert.Null(await new RegistrySnapshotService(db).GetLatestAsync(CompanyId));
    }

    [Fact]
    public async Task Registry_snapshot_reads_the_newest_directory_page_with_the_current_parser()
    {
        AddSource("https://masothue.com/0101248141-old", SourceKind.BusinessDirectory,
            "0101248141 - CÔNG TY CỔ PHẦN EXAMPLE\nMã số thuế\t0101248141\nTình trạng\tĐang hoạt động", DateTimeOffset.UtcNow.AddDays(-30));
        AddSource("https://masothue.com/0101248141-new", SourceKind.BusinessDirectory,
            "0101248141 - CÔNG TY CỔ PHẦN EXAMPLE\nMã số thuế\t0101248141\nTình trạng\tNgừng hoạt động và đã đóng MST\nNgày hoạt động\t2002-06-06", DateTimeOffset.UtcNow);

        var snapshot = await new RegistrySnapshotService(db).GetLatestAsync(CompanyId);

        Assert.NotNull(snapshot);
        Assert.Equal(CompanyLegalStatus.Closed, snapshot.Status);
        Assert.Equal("CÔNG TY CỔ PHẦN EXAMPLE", snapshot.LegalName);
        Assert.Equal("0101248141", snapshot.TaxId);
        Assert.Equal("2002-06-06", snapshot.ActivityStartDate);
        Assert.EndsWith("-new", snapshot.SourceUrl);
    }

    private void AddSource(string url, SourceKind kind, string content, DateTimeOffset retrievedAt)
    {
        db.SourceDocuments.Add(new SourceDocument
        {
            CompanyId = CompanyId,
            ResearchRunId = RunId,
            Url = url,
            NormalizedUrl = url,
            SourceKind = kind,
            RetrievedAt = retrievedAt,
            Content = content,
            ContentHash = Guid.NewGuid().ToString("N"),
            CrawlerProvider = "fake-crawler"
        });
        db.SaveChanges();
    }
}
