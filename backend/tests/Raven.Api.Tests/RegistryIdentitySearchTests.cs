using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Research.Identity;
using Raven.Api.Features.Search;

namespace Raven.Api.Tests;

public sealed class RegistryIdentitySearchTests
{
    // Result shapes captured from Brave for site:masothue.com "Vinamilk" on 2026-12-11.
    private static readonly SearchResult[] VinamilkResults =
    [
        new("0300588569 - CÔNG TY CỔ PHẦN SỮA VIỆT NAM - MaSoThue", "https://masothue.com/0300588569-cong-ty-co-phan-sua-viet-nam",
            "CÔNG TY CỔ PHẦN SỮA VIỆT NAM ⭐ tra cứu mã số thuế 0300588569 - 10 Tân Trào, Phường Tân Mỹ", 1),
        new("0300588569-015 - CHI NHÁNH CÔNG TY CỔ PHẦN SỮA VIỆT NAM - NHÀ MÁY NƯỚC GIẢI KHÁT VIỆT NAM - MaSoThue",
            "https://masothue.com/0300588569-015-chi-nhanh-cong-ty-co-phan-sua-viet-nam-nha-may-nuoc-giai-khat-viet-nam", null, 2),
        new("Tra cứu mã số thuế cá nhân", "https://masothue.com/tra-cuu-ma-so-thue-ca-nhan/", null, 3),
        new("3604003432 - CÔNG TY TNHH SỮA VINAMILK HN VIET NAM - MaSoTh", "https://masothue.com/3604003432-cong-ty-tnhh-sua-vinamilk-hn-viet-nam", null, 4),
        new("0300588560 - FAKE CHECKSUM COMPANY", "https://masothue.com/0300588560-fake", null, 5),
        new("0300588569 - CÔNG TY CỔ PHẦN SỮA VIỆT NAM", "https://example.com/0300588569", null, 6),
    ];

    [Fact]
    public void Match_keeps_registered_companies_and_drops_branches_noise_and_bad_codes()
    {
        var options = RegistryIdentitySearch.Match("Vinamilk", VinamilkResults);

        Assert.Equal(["0300588569", "3604003432"], options.Select(option => option.RegistrationNumber));
        Assert.Equal("CÔNG TY CỔ PHẦN SỮA VIỆT NAM", options[0].LegalName);
        Assert.Equal("CÔNG TY TNHH SỮA VINAMILK HN VIET NAM", options[1].LegalName);
        // The short name only appears on the page, and "Sữa Vinamilk HN" is a different name: both are possible matches.
        Assert.All(options, option => Assert.Equal(IdentityRelationshipToQuery.Possible, option.RelationshipToQuery));
        Assert.StartsWith("https://masothue.com/0300588569", options[0].SourceUrl);
        Assert.Equal("Tax code 0300588569. 10 Tân Trào, Phường Tân Mỹ", options[0].ShortDescription);
    }

    [Fact]
    public async Task Resolution_uses_the_registry_before_the_model()
    {
        var knowledge = new ThrowingKnowledge();
        var service = Service(knowledge, new SearchResult("0101248141 - CÔNG TY CỔ PHẦN FPT - MaSoThue", "https://masothue.com/0101248141-cong-ty-co-phan-fpt", null, 1));

        var single = await service.ResolveAsync(new IdentityResolutionRequest("Công ty cổ phần FPT", Country: "Vietnam"));
        var oneWord = await service.ResolveAsync(new IdentityResolutionRequest("FPT"));

        Assert.Equal(IdentityResolutionStatus.Resolved, single.Response!.Status);
        Assert.Equal(IdentityResolutionMethod.RegistrySearch, single.Response.ResolutionMethod);
        Assert.Equal("0101248141", single.Response.Entities.Single().RegistrationNumber);
        // A one-word name is never auto-selected: groups like FPT have many companies.
        Assert.Equal(IdentityResolutionStatus.Ambiguous, oneWord.Response!.Status);
        Assert.Equal(0, knowledge.Calls);
    }

    [Fact]
    public async Task Resolution_falls_back_to_the_model_when_the_registry_has_nothing_or_does_not_apply()
    {
        var knowledge = new ThrowingKnowledge();
        var search = new CountingSearch([]);
        var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new IdentityResolutionService(knowledge, new IdentityResolutionPolicy(),
            new RegistryIdentitySearch(search, cache, NullLogger<RegistryIdentitySearch>.Instance), cache);

        await service.ResolveAsync(new IdentityResolutionRequest("Unknown Startup"));
        await service.ResolveAsync(new IdentityResolutionRequest("Unknown Startup")); // both answers cached
        await service.ResolveAsync(new IdentityResolutionRequest("Zepp Health", Country: "China"));

        Assert.Equal(1, search.Calls);
        Assert.Equal(2, knowledge.Calls);
    }

    [Fact]
    public void Match_drops_contractor_registrations_and_moves_tax_only_entries_last()
    {
        // Seen live for "Công ty cổ phần FPT" and "KiotViet" on 2026-12-11.
        var options = RegistryIdentitySearch.Match("KiotViet",
        [
            new("0108035618 - Công ty cổ phần công nghệ KiotViet", "https://masothue.com/0108035618-cong-ty-co-phan-cong-nghe-kiotviet", null, 1),
            new("0105597880 - CÔNG TY CỔ PHẦN KIOTVIET (NTNN)", "https://masothue.com/0105597880-ntnn", null, 2),
            new("0104359717 - CÔNG TY CỔ PHẦN PHẦN MỀM CITIGO", "https://masothue.com/0104359717-cong-ty-co-phan-phan-mem-citigo", null, 3),
        ]);

        Assert.Equal(["0104359717", "0108035618"], options.Select(option => option.RegistrationNumber));
    }

    [Theory]
    [InlineData("Công ty cổ phần FPT", "CÔNG TY CỔ PHẦN FPT", true)]
    [InlineData("Uber Vietnam", "CÔNG TY TNHH UBER VIỆT NAM", true)]
    [InlineData("Masan Group", "CÔNG TY CỔ PHẦN TẬP ĐOÀN MASAN", true)]
    [InlineData("Uber Vietnam", "CÔNG TY TNHH CROWN EQUIPMENT VIỆT NAM", false)]
    [InlineData("FPT", "CÔNG TY TNHH FPT IS", false)]
    public void Exact_means_the_same_name_once_legal_forms_are_removed(string query, string legalName, bool exact) =>
        Assert.Equal(exact, CompanyNames.SameCore(query, legalName));

    [Fact]
    public async Task The_registry_confirms_a_brand_name_the_model_resolves()
    {
        // "MoMo" matches only loosely ("CÔNG TY TNHH NHÀ CỦA MOMO"), so the model names the
        // company and a second registry search for its legal name supplies the tax code.
        var knowledge = new ThrowingKnowledge(new IdentityOption("momo", "MoMo", "Công ty Cổ phần Dịch vụ Di Động Trực Tuyến", "Vietnam",
            null, "momo.vn", IdentityEntityType.Company, null, IdentityRelationshipToQuery.Exact, IdentityConfidence.High, null));
        var search = new QuerySearch(new Dictionary<string, SearchResult[]>
        {
            ["MoMo"] = [new("0108672857 - CÔNG TY TNHH NHÀ CỦA MOMO", "https://masothue.com/0108672857-cong-ty-tnhh-nha-cua-momo", null, 1)],
            ["Công ty Cổ phần Dịch vụ Di Động Trực Tuyến"] =
                [new("0305289153 - CÔNG TY CỔ PHẦN DỊCH VỤ DI ĐỘNG TRỰC TUYẾN", "https://masothue.com/0305289153-cong-ty-co-phan-dich-vu-di-dong-truc-tuyen", null, 1)],
        });
        var service = new IdentityResolutionService(knowledge, new IdentityResolutionPolicy(),
            new RegistryIdentitySearch(search, new MemoryCache(new MemoryCacheOptions()), NullLogger<RegistryIdentitySearch>.Instance));

        var response = (await service.ResolveAsync(new IdentityResolutionRequest("MoMo"))).Response!;

        Assert.Equal(1, knowledge.Calls);
        Assert.Equal(["0305289153", "0108672857"], response.Entities.Select(entity => entity.RegistrationNumber));
        Assert.Equal("CÔNG TY CỔ PHẦN DỊCH VỤ DI ĐỘNG TRỰC TUYẾN", response.Entities[0].LegalName);
        Assert.Equal("momo.vn", response.Entities[0].OfficialDomain);
    }

    private static IdentityResolutionService Service(ThrowingKnowledge knowledge, params SearchResult[] results) =>
        new(knowledge, new IdentityResolutionPolicy(),
            new RegistryIdentitySearch(new CountingSearch(results), new MemoryCache(new MemoryCacheOptions()), NullLogger<RegistryIdentitySearch>.Instance));

    private sealed class CountingSearch(IReadOnlyList<SearchResult> results) : ISearchProvider
    {
        public int Calls { get; private set; }
        public string Id => "fake";

        public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            Assert.StartsWith("site:masothue.com", request.Query);
            return Task.FromResult(new SearchResponse(Id, results));
        }
    }

    private sealed class QuerySearch(IReadOnlyDictionary<string, SearchResult[]> results) : ISearchProvider
    {
        public string Id => "fake";

        public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SearchResponse(Id, results.FirstOrDefault(pair => request.Query.EndsWith($"\"{pair.Key}\"", StringComparison.Ordinal)).Value ?? []));
    }

    /// <summary>A model stand-in: names the given entity, or nothing.</summary>
    private sealed class ThrowingKnowledge(IdentityOption? entity = null) : IIdentityKnowledgeResolver
    {
        public int Calls { get; private set; }

        public Task<IdentityTopologyResponse> ResolveAsync(IdentityResolutionRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(entity is null
                ? new IdentityTopologyResponse(IdentityQueryInterpretation.Unknown, [], [])
                : new IdentityTopologyResponse(IdentityQueryInterpretation.SpecificEntity, [entity], []));
        }
    }
}
