using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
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
        // The short name only appears on the page, so the parent is a possible match, not an exact one.
        Assert.Equal(IdentityRelationshipToQuery.Possible, options[0].RelationshipToQuery);
        Assert.Equal(IdentityRelationshipToQuery.Exact, options[1].RelationshipToQuery);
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

    private sealed class ThrowingKnowledge : IIdentityKnowledgeResolver
    {
        public int Calls { get; private set; }

        public Task<IdentityTopologyResponse> ResolveAsync(IdentityResolutionRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new IdentityTopologyResponse(IdentityQueryInterpretation.Unknown, [], []));
        }
    }
}
