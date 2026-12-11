using System.Text.Json;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Profiles;
using Raven.Api.Features.Profiles.Generation;
using Raven.Api.Features.Research;
using Raven.Api.Features.Research.Identity;
using Raven.Api.Features.Research.Parsing;
using Raven.Api.Features.Research.Sources;

namespace Raven.Api.Tests;

/// <summary>Deterministic checks that keep model output honest: tax codes, quotes, and registry facts.</summary>
public sealed class TrustLayerTests
{
    [Theory]
    [InlineData("0101248141", "0101248141")]       // FPT Corporation
    [InlineData("0100109106", "0100109106")]       // Viettel
    [InlineData("0300588569", "0300588569")]       // Vinamilk
    [InlineData("0101248141-001", "0101248141-001")]
    [InlineData("0101248141001", "0101248141-001")]
    [InlineData(" 0101 248 141 ", "0101248141")]
    public void Vietnam_tax_code_accepts_valid_codes(string input, string expected) =>
        Assert.Equal(expected, VietnamTaxCode.Normalize(input));

    [Theory]
    [InlineData("0101248142")]     // wrong check digit
    [InlineData("010124814")]      // too short
    [InlineData("0101248141-000")] // branch suffix 000 is not issued
    [InlineData("MST0101248141")]
    [InlineData("")]
    public void Vietnam_tax_code_rejects_invalid_codes(string input) =>
        Assert.Null(VietnamTaxCode.Normalize(input));

    [Fact]
    public async Task Identity_resolution_rejects_an_invalid_vietnamese_tax_code()
    {
        var service = new IdentityResolutionService(new ThrowingKnowledgeResolver(), new IdentityResolutionPolicy());

        var result = await service.ResolveAsync(new IdentityResolutionRequest(
            "Example", Country: "Vietnam", RegistrationNumber: "0101248142"));

        Assert.False(result.IsValid);
        Assert.Contains(nameof(IdentityResolutionRequest.RegistrationNumber), result.ValidationErrors.Keys);
    }

    [Fact]
    public void Grounding_keeps_a_true_quote_and_drops_an_invented_one()
    {
        var source = Source("Founded in 2005, **Example JSC** builds payment software.");
        var candidate = new CompanyProfileCandidate { Summary = "Payments", FoundedYear = 2005 };
        candidate.Evidence.Add(Evidence("summary", source.Id, "builds payment software"));
        candidate.Evidence.Add(Evidence("foundedYear", source.Id, "Founded in 1999"));
        var warnings = new List<string>();

        EvidenceGrounding.Apply(candidate, [source], warnings);

        Assert.Equal("summary", Assert.Single(candidate.Evidence).FieldPath);
        Assert.Null(candidate.FoundedYear);
        Assert.Contains(warnings, w => w.Contains("foundedYear") && w.Contains("not found"));
        Assert.Contains(warnings, w => w.Contains("Removed 'foundedYear'"));
    }

    [Theory]
    [InlineData("Trụ sở tại Ha Noi, Viet Nam", true)]                  // accents lost in transit
    [InlineData("Trụ sở tại Hà Nội … khách hàng tại 12 quốc gia", true)] // stitched with an ellipsis
    [InlineData("khách hàng tại 12 quốc gia ... Trụ sở tại Hà Nội", false)] // fragments out of order
    [InlineData("Trụ sở tại Đà Nẵng", false)]                           // folding must not invent a match
    public void Grounding_tolerates_lost_accents_and_ellipses_but_not_invention(string quote, bool kept)
    {
        var source = Source("Trụ sở tại Hà Nội, Việt Nam. Công ty phục vụ khách hàng tại 12 quốc gia.");
        var candidate = new CompanyProfileCandidate { Headquarters = "Hà Nội" };
        candidate.Evidence.Add(Evidence("headquarters", source.Id, quote));

        EvidenceGrounding.Apply(candidate, [source], new List<string>());

        Assert.Equal(kept, candidate.Evidence.Count == 1);
    }

    [Fact]
    public void Grounding_requires_numeric_values_to_appear_in_their_quote()
    {
        var source = Source("The company has 1,200 employees and was founded in 2005.");
        var candidate = new CompanyProfileCandidate { EmployeeCount = 5000 };
        candidate.Evidence.Add(Evidence("employeeCount", source.Id, "has 1,200 employees"));
        var warnings = new List<string>();

        EvidenceGrounding.Apply(candidate, [source], warnings);

        Assert.Null(candidate.EmployeeCount);
        Assert.Empty(candidate.Evidence);
        Assert.Contains(warnings, w => w.Contains("does not contain the stated value"));
    }

    [Fact]
    public void Grounding_removes_an_invalid_vietnamese_tax_code_even_when_quoted()
    {
        var source = Source("Mã số thuế: 0101248142");
        var candidate = new CompanyProfileCandidate { Country = "Việt Nam", RegistrationNumberOrTaxId = "0101248142" };
        candidate.Evidence.Add(Evidence("registrationNumberOrTaxId", source.Id, "Mã số thuế: 0101248142"));
        var warnings = new List<string>();

        EvidenceGrounding.Apply(candidate, [source], warnings);

        Assert.Null(candidate.RegistrationNumberOrTaxId);
        Assert.Empty(candidate.Evidence);
    }

    [Theory]
    [InlineData("Đang hoạt động (đã được cấp GCN ĐKT)", CompanyLegalStatus.Active)]
    [InlineData("Tạm ngừng kinh doanh có thời hạn", CompanyLegalStatus.Suspended)]
    [InlineData("NNT tạm nghỉ kinh doanh có thời hạn", CompanyLegalStatus.Suspended)]
    [InlineData("NNT ngừng hoạt động nhưng chưa hoàn thành thủ tục đóng MST", CompanyLegalStatus.Closed)]
    [InlineData("Đang hoạt động", CompanyLegalStatus.Active)]
    [InlineData("Ngừng hoạt động và đã đóng MST", CompanyLegalStatus.Closed)]
    [InlineData("Ngừng HĐ nhưng chưa hoàn thành thủ tục chấm dứt hiệu lực MST", CompanyLegalStatus.Closed)]
    [InlineData("NNT không hoạt động tại địa chỉ đã đăng ký", CompanyLegalStatus.NotAtRegisteredAddress)]
    [InlineData("Dissolved", CompanyLegalStatus.Closed)]
    [InlineData("Inactive", CompanyLegalStatus.Closed)]
    [InlineData("Something else", CompanyLegalStatus.Unknown)]
    public void Registry_status_text_maps_to_a_legal_status(string text, CompanyLegalStatus expected) =>
        Assert.Equal(expected, RegistryFacts.ParseStatus(text));

    [Fact]
    public void Registry_facts_replace_model_values_and_record_the_conflict()
    {
        var registry = Registry(new MaSoThueParsedFacts("CÔNG TY CỔ PHẦN FPT", "0101248141", null, null,
            "Số 10 Phạm Văn Bạch, Hà Nội", "Đang hoạt động (đã được cấp GCN ĐKT)", []));
        var candidate = new CompanyProfileCandidate { LegalName = "FPT Group", RegistrationNumberOrTaxId = "0101248149" };
        var warnings = new List<string>();

        RegistryFacts.Apply(candidate, new ProfileIdentityHints(), [registry], warnings);

        Assert.Equal("CÔNG TY CỔ PHẦN FPT", candidate.LegalName);
        Assert.Equal("0101248141", candidate.RegistrationNumberOrTaxId);
        Assert.Equal(CompanyLegalStatus.Active, candidate.LegalStatus);
        Assert.Equal(registry.RetrievedAt, candidate.LegalStatusAsOf);
        Assert.Equal("Số 10 Phạm Văn Bạch, Hà Nội", candidate.Headquarters);
        Assert.True(EvidenceGrounding.IsSupported(candidate, "legalStatus"));
        Assert.Contains(warnings, w => w.Contains("replaced the model's 0101248149"));
        Assert.Contains(warnings, w => w.Contains("replaced the model's \"FPT Group\""));
    }

    [Fact]
    public void Registry_page_for_a_different_tax_code_is_not_used()
    {
        var registry = Registry(new MaSoThueParsedFacts("Other Company", "0100109106", null, null, null, "Ngừng hoạt động", []));
        var candidate = new CompanyProfileCandidate();
        var warnings = new List<string>();

        RegistryFacts.Apply(candidate, new ProfileIdentityHints(RegistrationNumberOrTaxId: "0101248141"), [registry], warnings);

        Assert.Null(candidate.LegalName);
        Assert.Null(candidate.LegalStatus);
        Assert.Contains(warnings, w => w.Contains("not the supplied 0101248141"));
    }

    [Fact]
    public void Registry_page_is_not_used_when_a_sourced_tax_code_disagrees()
    {
        var registry = Registry(new MaSoThueParsedFacts("Công ty luật TNHH Alphabet", "0107364225", null, null, null, "Đang hoạt động", []));
        var candidate = new CompanyProfileCandidate { LegalName = "Alphabet Inc.", RegistrationNumberOrTaxId = "61-1767919" };
        var warnings = new List<string>();

        RegistryFacts.Apply(candidate, new ProfileIdentityHints(), [registry], warnings);

        Assert.Equal("Alphabet Inc.", candidate.LegalName);
        Assert.Equal("61-1767919", candidate.RegistrationNumberOrTaxId);
        Assert.Null(candidate.LegalStatus);
        Assert.Contains(warnings, w => w.Contains("may describe a different company"));
    }

    [Fact]
    public void Registry_page_for_a_namesake_is_not_used_without_a_tax_code()
    {
        // Seen live: "70mai" found CÔNG TY CỔ PHẦN TAIMAI VIỆT NAM, a 2025 company in Phú Thọ.
        var registry = Registry(new MaSoThueParsedFacts("CÔNG TY CỔ PHẦN TAIMAI VIỆT NAM", "2601115400", "TAIMAI VIET NAM JSC", null, null, "Đang hoạt động", []));
        var candidate = new CompanyProfileCandidate { LegalName = "70mai Co., Ltd." };
        var warnings = new List<string>();

        RegistryFacts.Apply(candidate, new ProfileIdentityHints(DisplayName: "70mai"), [registry], warnings);

        Assert.Null(candidate.RegistrationNumberOrTaxId);
        Assert.Null(candidate.LegalStatus);
        Assert.Contains(warnings, w => w.Contains("probably a namesake"));
    }

    private static SourceDocument Source(string content, SourceKind kind = SourceKind.OfficialWebsite, string? facts = null) => new()
    {
        Url = "https://example.com/page",
        NormalizedUrl = "https://example.com/page",
        Content = content,
        ContentHash = "hash",
        CrawlerProvider = "test",
        SourceKind = kind,
        StructuredFactsJson = facts,
        RetrievedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)
    };

    private static SourceDocument Registry(MaSoThueParsedFacts facts) =>
        Source("registry page", SourceKind.BusinessDirectory, JsonSerializer.Serialize(facts));

    private static ProfileEvidence Evidence(string field, Guid sourceId, string quote)
    {
        var evidence = new ProfileEvidence { FieldPath = field, Quote = quote };
        evidence.SourceDocumentIds.Add(sourceId);
        return evidence;
    }

    private sealed class ThrowingKnowledgeResolver : IIdentityKnowledgeResolver
    {
        public Task<IdentityTopologyResponse> ResolveAsync(IdentityResolutionRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Invalid input must be rejected before any model call.");
    }
}
