using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Raven.Api.Data;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Profiles;
using Raven.Api.Features.Profiles.Persistence;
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
        var company = new Company { Id = CompanyId, Name = "Example JSC", Country = "Vietnam", RegistrationNumber = "0101248141", Website = "https://www.example.com" };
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

    private static readonly DateTimeOffset Now = new(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);

    private const string ActivePage = "0101248141 - CÔNG TY CỔ PHẦN EXAMPLE\nMã số thuế\t0101248141\nTình trạng\tĐang hoạt động\nNgày hoạt động\t2002-06-06";

    [Fact]
    public async Task Established_company_passes_every_check()
    {
        AddSource("https://masothue.com/0101248141", SourceKind.BusinessDirectory, ActivePage, Now);
        AddSource("https://www.example.com/contact", SourceKind.OfficialWebsite, "Liên hệ. MST: 0101 248 141. Hà Nội", Now);
        AddSource("https://vnexpress.net/a", SourceKind.News, "Example JSC", Now);
        AddSource("https://cafef.vn/b", SourceKind.News, "Example JSC", Now);
        AddSource("https://www.topcv.vn/c", SourceKind.TopCv, "Example JSC", Now);

        var result = await Verify(new DateTimeOffset(1999, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.All(result.Checks, check => Assert.Equal(VerificationOutcome.Pass, check.Outcome));
    }

    [Fact]
    public async Task Ghost_company_signals_fail_or_warn()
    {
        AddSource("https://masothue.com/0109999999", SourceKind.BusinessDirectory,
            "Mã số thuế\t0101248141\nTình trạng\tNNT không hoạt động tại địa chỉ đã đăng ký\nNgày hoạt động\t2026-10-01", Now);
        AddSource("https://www.example.com/", SourceKind.OfficialWebsite, "Welcome. Call 0901234567890.", Now);

        var result = await Verify(Now.AddMonths(-2));
        var outcome = result.Checks.ToDictionary(check => check.Key, check => check.Outcome);

        Assert.Equal(VerificationOutcome.Fail, outcome["registry-status"]);
        Assert.Equal(VerificationOutcome.Pass, outcome["registry-match"]);
        Assert.Equal(VerificationOutcome.Warn, outcome["operating-history"]);
        Assert.Equal(VerificationOutcome.Warn, outcome["domain-age"]);
        Assert.Equal(VerificationOutcome.Warn, outcome["website-tax-code"]);
        Assert.Equal(VerificationOutcome.Warn, outcome["independent-sources"]);
    }

    [Fact]
    public async Task Registry_page_for_a_namesake_is_reported_and_then_ignored()
    {
        // Seen in the demo data: "Alphabet Inc." picked up a page for a Vietnamese law firm named Alphabet.
        AddSource("https://masothue.com/0107364225-cong-ty-luat-tnhh-alphabet", SourceKind.BusinessDirectory,
            "0107364225 - Công ty luật TNHH Alphabet\nMã số thuế\t0107364225\nTình trạng\tĐang hoạt động\nNgày hoạt động\t2016-03-21", Now);

        var result = await Verify(registeredAt: null);
        var checks = result.Checks.ToDictionary(check => check.Key);

        Assert.Null(result.Registry);
        Assert.Equal(VerificationOutcome.Fail, checks["registry-match"].Outcome);
        Assert.Contains("0107364225", checks["registry-match"].Detail);
        Assert.Equal(VerificationOutcome.Unknown, checks["registry-status"].Outcome);
        Assert.Contains("different company", checks["registry-status"].Detail);
        Assert.Equal(VerificationOutcome.Unknown, checks["operating-history"].Outcome);
    }

    [Fact]
    public async Task Registry_page_whose_name_shares_nothing_is_a_namesake_even_without_a_tax_code()
    {
        var company = db.Companies.Single();
        company.Name = "70mai";
        company.RegistrationNumber = null;
        db.SaveChanges();
        AddSource("https://masothue.com/2601115400-cong-ty-co-phan-taimai-viet-nam", SourceKind.BusinessDirectory,
            "2601115400 - CÔNG TY CỔ PHẦN TAIMAI VIỆT NAM\nMã số thuế\t2601115400\nTình trạng\tĐang hoạt động\nNgày hoạt động\t2025-03-04", Now);

        var result = await Verify(registeredAt: null);
        var checks = result.Checks.ToDictionary(check => check.Key);

        Assert.Null(result.Registry);
        Assert.Equal(VerificationOutcome.Fail, checks["registry-match"].Outcome);
        Assert.Contains("namesake", checks["registry-match"].Detail);
    }

    [Fact]
    public async Task Checks_without_inputs_report_unknown_instead_of_guessing()
    {
        var result = await Verify(registeredAt: null);
        var outcome = result.Checks.ToDictionary(check => check.Key, check => check.Outcome);

        Assert.Null(result.Registry);
        Assert.Equal(VerificationOutcome.Unknown, outcome["registry-status"]);
        Assert.Equal(VerificationOutcome.Unknown, outcome["registry-match"]);
        Assert.Equal(VerificationOutcome.Unknown, outcome["domain-age"]);
        Assert.Equal(VerificationOutcome.Unknown, outcome["website-tax-code"]);
        Assert.Equal(VerificationOutcome.Pass, outcome["tax-code"]);
    }

    [Theory]
    [InlineData("https://www.fpt.com.vn/about", "fpt.com.vn")]
    [InlineData("shop.example.com", "example.com")]
    [InlineData("EXAMPLE.COM.", "example.com")]
    [InlineData("localhost", null)]
    [InlineData("10.0.0.1", null)]
    public void Registrable_domain_keeps_the_part_a_registry_sells(string host, string? expected)
    {
        Assert.Equal(expected, RdapDomainRegistrationLookup.RegistrableDomain(host));
    }

    [Fact]
    public async Task Rdap_lookup_uses_the_bootstrap_server_and_explains_unsupported_tlds()
    {
        var requested = new List<string>();
        var handler = new StubHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            requested.Add(url);
            return url.EndsWith("dns.json")
                ? """{"services":[[["com","net"],["https://rdap.example-registry.test/v1/"]]]}"""
                : """{"events":[{"eventAction":"registration","eventDate":"1995-02-28T05:00:00Z"}]}""";
        });
        var lookup = new RdapDomainRegistrationLookup(new HttpClient(handler), new MemoryCache(new MemoryCacheOptions()), NullLogger<RdapDomainRegistrationLookup>.Instance);

        var com = await lookup.LookupAsync("www.fpt.com");
        var vn = await lookup.LookupAsync("fpt.com.vn");
        await lookup.LookupAsync("fpt.com"); // cached

        Assert.Equal(new DateTimeOffset(1995, 2, 28, 5, 0, 0, TimeSpan.Zero), com.RegisteredAt);
        Assert.Null(vn.RegisteredAt);
        Assert.Contains(".vn registry offers no public RDAP", vn.Problem);
        Assert.Equal(["https://data.iana.org/rdap/dns.json", "https://rdap.example-registry.test/v1/domain/fpt.com"], requested);
    }

    private Task<CompanyVerificationResponse> Verify(DateTimeOffset? registeredAt) =>
        new CompanyVerificationService(db, new RegistrySnapshotService(db), new CompanyProfilePersistenceService(db), new FakeDomains(registeredAt), new FixedClock(Now))
            .VerifyAsync(CompanyId)!;

    private sealed class FakeDomains(DateTimeOffset? registeredAt) : IDomainRegistrationLookup
    {
        public Task<DomainRegistration> LookupAsync(string host, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DomainRegistration(RdapDomainRegistrationLookup.RegistrableDomain(host)!, registeredAt,
                registeredAt is null ? "No record." : null));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request)) });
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
