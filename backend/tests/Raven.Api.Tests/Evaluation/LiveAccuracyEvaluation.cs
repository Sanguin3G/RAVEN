using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Raven.Api.Tests.Evaluation;

/// <summary>
/// Runs eval/companies.json against a running RAVEN API with real providers and writes
/// a report to eval/results. Explicit only: it spends search, crawl and model credits.
///
///   RAVEN_EVAL_API       API origin (default http://localhost:5180)
///   RAVEN_EVAL_EMAIL     workspace user
///   RAVEN_EVAL_PASSWORD  that user's password
///   RAVEN_EVAL_ONLY      optional comma-separated queries to limit the run
///
/// dotnet test --solution Raven.sln -c Release --filter-class "*LiveAccuracyEvaluation" --explicit only
/// </summary>
public sealed class LiveAccuracyEvaluation
{
    private static readonly TimeSpan StageTimeout = TimeSpan.FromMinutes(6);

    /// <summary>Identity lookup only: one search per company, a model call only when the registry has nothing.</summary>
    [Fact(Explicit = true)]
    public async Task Identity()
    {
        await using var api = await EvalApi.ConnectAsync();
        var rows = new List<string>();
        var scores = new List<IdentityScore>();
        foreach (var company in Companies())
        {
            var response = await api.PostAsync("/api/research/identity/resolve", new { name = company.Query });
            var score = IdentityScorer.Score(company, response);
            scores.Add(score);
            rows.Add($"| {company.Query} | {company.TaxCode ?? "none"} | {score.Outcome} | {score.Method} | {score.Candidates} | {score.Top} |");
        }

        var summary = scores.GroupBy(score => score.Outcome).OrderBy(group => group.Key).Select(group => $"{group.Key}: {group.Count()}");
        EvalReport.Write("identity", [
            $"Identity lookup for {scores.Count} companies. {string.Join(" · ", summary)}.", "",
            "| Query | Expected tax code | Outcome | Method | Candidates | First candidate |",
            "|---|---|---|---|---|---|", .. rows]);
    }

    /// <summary>Scores the accepted profiles already in the database (the seed), without new provider calls.</summary>
    [Fact(Explicit = true)]
    public async Task Existing()
    {
        await using var api = await EvalApi.ConnectAsync();
        var companies = (await api.GetAsync("/api/companies")).EnumerateArray().ToArray();
        var results = new List<CompanyResult>();
        foreach (var truth in Companies().Where(company => company.SeedCompanyName is not null))
        {
            var match = companies.FirstOrDefault(company => company.GetProperty("name").GetString() == truth.SeedCompanyName);
            if (match.ValueKind == JsonValueKind.Undefined) continue;
            var id = match.GetProperty("id").GetString();
            var profile = await api.TryGetAsync($"/api/companies/{id}/profile");
            if (profile is null) continue;
            var verification = await api.TryGetAsync($"/api/companies/{id}/verification");
            results.Add(new CompanyResult(truth, null, AccuracyScorer.Score(truth, ProducedFacts.From(profile.Value, verification)), "accepted profile"));
        }

        EvalReport.Write("existing", EvalReport.Profiles("Accepted profiles already in the database", results));
    }

    /// <summary>Full research for each company: identity, discovery, acquisition of recommended sources, profile generation.</summary>
    [Fact(Explicit = true)]
    public async Task Full()
    {
        await using var api = await EvalApi.ConnectAsync();
        var spendBefore = await api.GetAsync("/api/ai/spend");
        var results = new List<CompanyResult>();
        // The API researches one run at a time; running more in parallel only queues them.
        using var gate = new SemaphoreSlim(1);
        var tasks = Companies().Select(async company =>
        {
            await gate.WaitAsync();
            try { return await ResearchAsync(api, company); }
            finally { gate.Release(); }
        });
        results.AddRange(await Task.WhenAll(tasks));
        var spendAfter = await api.GetAsync("/api/ai/spend");
        var cost = spendAfter.GetProperty("costUsd").GetDecimal() - spendBefore.GetProperty("costUsd").GetDecimal();
        var calls = spendAfter.GetProperty("calls").GetInt32() - spendBefore.GetProperty("calls").GetInt32();
        EvalReport.Write("full", [.. EvalReport.Profiles("Fresh research with the current pipeline", results), "",
            FormattableString.Invariant($"Gemini: {calls} calls, about ${cost:0.000} estimated. Search and crawl charges are not included.")]);
    }

    private static async Task<CompanyResult> ResearchAsync(EvalApi api, EvalCompany truth)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            var identity = await api.PostAsync("/api/research/identity/resolve", new { name = truth.Query });
            var identityScore = IdentityScorer.Score(truth, identity);
            // Act like a careful user: pick the right registry entry when it is offered, otherwise the first choice.
            var entities = identity.GetProperty("entities").EnumerateArray().ToArray();
            if (entities.Length == 0) return CompanyResult.Failed(truth, identityScore, "no identity candidates");
            var chosen = entities.FirstOrDefault(entity => entity.TryGetProperty("registrationNumber", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() == truth.TaxCode);
            if (chosen.ValueKind == JsonValueKind.Undefined) chosen = entities[0];

            string? Text(string name) => chosen.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var company = await api.PostAsync("/api/companies", new
            {
                name = truth.Query,
                country = Text("country"),
                legalName = Text("legalName"),
                registrationNumber = Text("registrationNumber"),
            });
            var companyId = company.GetProperty("id").GetString();
            var run = await api.PostAsync($"/api/companies/{companyId}/research/start", new
            {
                resolvedIdentity = new
                {
                    displayName = Text("displayName") ?? truth.Query,
                    country = Text("country"),
                    legalNameHint = Text("legalName"),
                    officialDomainHint = Text("officialDomain"),
                    entityType = Text("entityType") ?? "Unknown",
                    resolutionMethod = identity.GetProperty("resolutionMethod").GetString(),
                },
            });
            var runId = run.GetProperty("id").GetString();

            var stage = await api.WaitForStageAsync(runId!, ["AwaitingSourceSelection"], StageTimeout);
            if (stage != "AwaitingSourceSelection") return await GiveUpAsync(api, runId!, truth, identityScore, $"discovery ended at {stage}");
            var candidates = (await api.GetAsync($"/api/research-runs/{runId}/candidates")).EnumerateArray().ToArray();
            var selected = candidates.Where(candidate => candidate.GetProperty("recommended").GetBoolean()).Select(candidate => candidate.GetProperty("id").GetString()).ToArray();
            if (selected.Length == 0) selected = candidates.Take(3).Select(candidate => candidate.GetProperty("id").GetString()).ToArray();
            if (selected.Length == 0) return CompanyResult.Failed(truth, identityScore, "no source candidates");

            await api.PostAsync($"/api/research-runs/{runId}/acquire", new { candidateIds = selected });
            stage = await api.WaitForStageAsync(runId!, ["EvidenceReady", "AwaitingProfileConfirmation"], StageTimeout);
            if (stage is not ("EvidenceReady" or "AwaitingProfileConfirmation")) return await GiveUpAsync(api, runId!, truth, identityScore, $"acquisition ended at {stage}");

            // Gemini answers 503 under load; the user would press Generate again.
            var generated = await api.PostAsync($"/api/research-runs/{runId}/profile/generate", new { });
            for (var attempt = 1; attempt < 4 && IsRetryable(generated); attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(20 * attempt));
                generated = await api.PostAsync($"/api/research-runs/{runId}/profile/generate", new { });
            }

            if (!generated.TryGetProperty("candidate", out var candidate) || candidate.ValueKind != JsonValueKind.Object)
            {
                var failure = generated.TryGetProperty("failure", out var f) && f.ValueKind == JsonValueKind.Object ? f.GetProperty("message").GetString() : "no candidate";
                return CompanyResult.Failed(truth, identityScore, $"profile generation failed: {failure}");
            }

            var verification = await api.TryGetAsync($"/api/companies/{companyId}/verification");
            return new CompanyResult(truth, identityScore, AccuracyScorer.Score(truth, ProducedFacts.From(candidate, verification)),
                $"{selected.Length} sources, {clock.Elapsed.TotalSeconds:0}s");
        }
        catch (Exception exception)
        {
            return CompanyResult.Failed(truth, null, $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>A run left behind would keep searching and crawling after the evaluation moved on.</summary>
    private static async Task<CompanyResult> GiveUpAsync(EvalApi api, string runId, EvalCompany truth, IdentityScore identity, string reason)
    {
        try { await api.PostAsync($"/api/research-runs/{runId}/cancel", new { }); }
        catch (HttpRequestException) { }
        return CompanyResult.Failed(truth, identity, reason);
    }

    private static bool IsRetryable(JsonElement generated) =>
        generated.TryGetProperty("failure", out var failure) && failure.ValueKind == JsonValueKind.Object &&
        failure.TryGetProperty("retryable", out var retryable) && retryable.ValueKind == JsonValueKind.True;

    private static IEnumerable<EvalCompany> Companies()
    {
        var only = Environment.GetEnvironmentVariable("RAVEN_EVAL_ONLY")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return EvalDataset.Load().Companies.Where(company => only is null || only.Contains(company.Query, StringComparer.OrdinalIgnoreCase));
    }
}

public sealed record CompanyResult(EvalCompany Truth, IdentityScore? Identity, IReadOnlyList<FieldScore> Fields, string Note)
{
    public static CompanyResult Failed(EvalCompany truth, IdentityScore? identity, string reason) => new(truth, identity, [], reason);
}

public static class EvalReport
{
    private static readonly string[] Fields = ["legalName", "taxCode", "website", "headquarters", "foundedYear", "profileLegalStatus", "registryStatus"];

    public static IReadOnlyList<string> Profiles(string title, IReadOnlyList<CompanyResult> results)
    {
        var scored = results.Where(result => result.Fields.Count > 0).ToArray();
        var lines = new List<string> { $"{title}: {scored.Length} of {results.Count} companies produced a profile.", "",
            "| Field | Correct | Wrong | Left unknown | Accuracy when answered |", "|---|---|---|---|---|" };
        foreach (var field in Fields)
        {
            var outcomes = scored.SelectMany(result => result.Fields).Where(score => score.Field == field).ToArray();
            int correct = outcomes.Count(o => o.Outcome == FieldOutcome.Correct), wrong = outcomes.Count(o => o.Outcome == FieldOutcome.Wrong), unknown = outcomes.Count(o => o.Outcome == FieldOutcome.Unknown);
            lines.Add($"| {field} | {correct} | {wrong} | {unknown} | {(correct + wrong == 0 ? "-" : $"{100.0 * correct / (correct + wrong):0}%")} |");
        }

        var all = scored.SelectMany(result => result.Fields).ToArray();
        int totalCorrect = all.Count(o => o.Outcome == FieldOutcome.Correct), totalWrong = all.Count(o => o.Outcome == FieldOutcome.Wrong);
        lines.Add("");
        lines.Add($"Overall: {totalCorrect} correct, {totalWrong} wrong ({(totalCorrect + totalWrong == 0 ? 0 : 100.0 * totalWrong / (totalCorrect + totalWrong)):0}% of answers wrong), {all.Count(o => o.Outcome == FieldOutcome.Unknown)} left unknown.");
        if (results.Any(result => result.Identity is not null))
        {
            lines.Add($"Identity: {string.Join(" · ", results.Where(r => r.Identity is not null).GroupBy(r => r.Identity!.Outcome).OrderBy(g => g.Key).Select(g => $"{g.Key}: {g.Count()}"))}.");
        }

        lines.Add("");
        lines.Add("Wrong answers and failures:");
        lines.Add("");
        foreach (var result in results)
        {
            var wrong = result.Fields.Where(score => score.Outcome == FieldOutcome.Wrong).Select(score => $"{score.Field} = \"{score.Actual}\"").ToArray();
            if (result.Fields.Count == 0) lines.Add($"- **{result.Truth.Query}**: no profile ({result.Note})");
            else if (wrong.Length > 0) lines.Add($"- **{result.Truth.Query}**: {string.Join("; ", wrong)}");
        }

        return lines;
    }

    public static void Write(string mode, IEnumerable<string> lines)
    {
        var folder = Path.Combine(EvalPaths.Root(), "eval", "results");
        Directory.CreateDirectory(folder);
        var dataset = EvalDataset.Load();
        var header = new[] { $"# RAVEN accuracy: {mode}", "", $"Run {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC against eval/companies.json (checked {dataset.CheckedAt}).", "" };
        File.WriteAllText(Path.Combine(folder, $"{DateTime.UtcNow:yyyy-MM-dd}-{mode}.md"), string.Join('\n', header.Concat(lines)) + "\n", new UTF8Encoding(false));
    }
}

/// <summary>A signed-in client for the RAVEN API: Identity cookie plus the antiforgery header on unsafe requests.</summary>
public sealed class EvalApi : IAsyncDisposable
{
    private readonly HttpClient http;
    private string csrf = string.Empty;

    private EvalApi(HttpClient http) => this.http = http;

    public static async Task<EvalApi> ConnectAsync()
    {
        var email = Environment.GetEnvironmentVariable("RAVEN_EVAL_EMAIL") ?? throw new InvalidOperationException("Set RAVEN_EVAL_EMAIL.");
        var password = Environment.GetEnvironmentVariable("RAVEN_EVAL_PASSWORD") ?? throw new InvalidOperationException("Set RAVEN_EVAL_PASSWORD.");
        var handler = new HttpClientHandler { CookieContainer = new CookieContainer() };
        var api = new EvalApi(new HttpClient(handler)
        {
            BaseAddress = new Uri(Environment.GetEnvironmentVariable("RAVEN_EVAL_API") ?? "http://localhost:5180"),
            Timeout = TimeSpan.FromMinutes(10),
        });
        await api.RefreshCsrfAsync();
        await api.PostAsync("/api/auth/login", new { email, password });
        await api.RefreshCsrfAsync();
        return api;
    }

    public async Task<JsonElement> GetAsync(string path) => (await TryGetAsync(path)) ?? throw new HttpRequestException($"GET {path} returned 404.");

    public async Task<JsonElement?> TryGetAsync(string path)
    {
        using var response = await http.GetAsync(path);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        return await ReadAsync(response, $"GET {path}");
    }

    public async Task<JsonElement> PostAsync(string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-RAVEN-CSRF", csrf);
        using var response = await http.SendAsync(request);
        return await ReadAsync(response, $"POST {path}");
    }

    public async Task<string> WaitForStageAsync(string runId, string[] stages, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var stage = (await GetAsync($"/api/research-runs/{runId}")).GetProperty("stage").GetString()!;
            if (stages.Contains(stage) || stage is "Failed" or "Cancelled" or "AwaitingIdentitySelection" || DateTime.UtcNow > deadline) return stage;
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }

    private async Task RefreshCsrfAsync() =>
        csrf = (await GetAsync("/api/auth/csrf")).GetProperty("requestToken").GetString() ?? string.Empty;

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, string what)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"{what} returned {(int)response.StatusCode}: {text[..Math.Min(text.Length, 300)]}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public ValueTask DisposeAsync()
    {
        http.Dispose();
        return ValueTask.CompletedTask;
    }
}
