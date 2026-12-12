using System.Text.Json;
using Raven.Api.Features.Companies;

namespace Raven.Api.Tests.Evaluation;

public sealed class AccuracyScorerTests
{
    private static readonly EvalDataset Dataset = EvalDataset.Load();
    private static EvalCompany Company(string query) => Dataset.Companies.Single(company => company.Query == query);

    [Fact]
    public void Dataset_is_well_formed()
    {
        Assert.InRange(Dataset.Companies.Count, 20, 40);
        Assert.Equal(Dataset.Companies.Count, Dataset.Companies.Select(company => company.Query).Distinct().Count());
        foreach (var company in Dataset.Companies)
        {
            if (company.IsForeign)
            {
                Assert.Equal("Unknown", company.RegistryStatus);
                continue;
            }

            Assert.True(VietnamTaxCode.IsValid(company.TaxCode), $"{company.Query}: {company.TaxCode} fails the checksum");
            Assert.NotNull(company.LegalName);
            Assert.Contains(company.Sources, source => source.Contains(company.TaxCode!, StringComparison.Ordinal));
            Assert.Contains(company.RegistryStatus, new[] { "Active", "Suspended", "NotAtRegisteredAddress", "Closed" });
        }

        Assert.Contains(Dataset.Companies, company => company.Category == "inactive");
        Assert.Contains(Dataset.Companies, company => company.IsForeign);
    }

    [Fact]
    public void Correct_answers_in_another_spelling_still_count()
    {
        var fpt = Company("FPT");
        var scores = AccuracyScorer.Score(fpt, new ProducedFacts(
            "FPT Corp.", "MST: 0101248141", "https://www.fpt.com/en", "Cau Giay, Hanoi, Vietnam", 1988, "Active", "Active", "0101248141"));

        Assert.All(scores, score => Assert.Equal(FieldOutcome.Correct, score.Outcome));
        Assert.Equal(FieldOutcome.Correct, AccuracyScorer.Names(Company("Vinamilk"), "Vietnam Dairy Products JSC").Outcome);
        Assert.Equal(FieldOutcome.Correct, AccuracyScorer.Headquarters(Company("Vinamilk"), "HCMC").Outcome);
    }

    [Fact]
    public void Wrong_and_missing_answers_are_told_apart()
    {
        var fpt = Company("FPT");
        var scores = AccuracyScorer.Score(fpt, new ProducedFacts("FPT Software", "0105597880", "fptshop.com.vn", "Da Nang", 1999, null, "Closed", null))
            .ToDictionary(score => score.Field, score => score.Outcome);

        Assert.Equal(FieldOutcome.Wrong, scores["legalName"]);
        Assert.Equal(FieldOutcome.Wrong, scores["taxCode"]);
        Assert.Equal(FieldOutcome.Wrong, scores["website"]);
        Assert.Equal(FieldOutcome.Wrong, scores["headquarters"]);
        Assert.Equal(FieldOutcome.Wrong, scores["foundedYear"]);
        Assert.Equal(FieldOutcome.Unknown, scores["profileLegalStatus"]);
        Assert.Equal(FieldOutcome.Wrong, scores["registryStatus"]);
    }

    [Fact]
    public void A_foreign_company_given_a_vietnamese_namesakes_facts_is_wrong()
    {
        var alphabet = Company("Alphabet Inc.");
        var scores = AccuracyScorer.Score(alphabet, new ProducedFacts("Alphabet Inc.", "0314709686", "abc.xyz", "Mountain View, California", 2015, null, "Active", "0314709686"))
            .ToDictionary(score => score.Field, score => score.Outcome);

        Assert.Equal(FieldOutcome.Correct, scores["legalName"]);
        Assert.Equal(FieldOutcome.Wrong, scores["taxCode"]);
        Assert.Equal(FieldOutcome.Wrong, scores["registryStatus"]);
        Assert.Equal(FieldOutcome.NotApplicable, scores["profileLegalStatus"]);
        Assert.Equal(FieldOutcome.NotApplicable, AccuracyScorer.TaxCode(alphabet, null).Outcome);
    }

    [Fact]
    public void Baemin_may_read_as_closed_or_suspended()
    {
        var baemin = Company("Baemin Vietnam");
        Assert.Equal(FieldOutcome.Correct, AccuracyScorer.Status("registryStatus", baemin, "Suspended").Outcome);
        Assert.Equal(FieldOutcome.Correct, AccuracyScorer.Status("registryStatus", baemin, "Closed").Outcome);
        Assert.Equal(FieldOutcome.Wrong, AccuracyScorer.Status("registryStatus", baemin, "Active").Outcome);
    }

    [Fact]
    public void Identity_outcomes_cover_top_listed_missed_and_namesakes()
    {
        static JsonElement Response(params string?[] numbers) => JsonSerializer.SerializeToElement(new
        {
            resolutionMethod = "RegistrySearch",
            entities = numbers.Select(number => new { displayName = "X", registrationNumber = number }).ToArray(),
        });

        var kiot = Company("KiotViet");
        Assert.Equal(IdentityOutcome.Top, IdentityScorer.Score(kiot, Response("0104359717", "0108035618")).Outcome);
        Assert.Equal(IdentityOutcome.Listed, IdentityScorer.Score(kiot, Response("0108035618", "0104359717")).Outcome);
        Assert.Equal(IdentityOutcome.Missed, IdentityScorer.Score(kiot, Response("0108035618")).Outcome);
        Assert.Equal(IdentityOutcome.ForeignNamesake, IdentityScorer.Score(Company("70mai"), Response("2601115400")).Outcome);
        Assert.Equal(IdentityOutcome.ForeignAvoided, IdentityScorer.Score(Company("70mai"), Response([null])).Outcome);
    }
}
