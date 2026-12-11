using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Raven.Api.Data;
using Raven.Api.Features.Ai;
using Raven.Api.Features.Ai.Spend;

namespace Raven.Api.Tests;

public sealed class AiSpendTests
{
    [Fact]
    public void Cost_bills_cached_input_and_thinking_at_their_own_rates()
    {
        // 1M fresh input at $1.50 + 1M cached at $0.075 + (1M output + 1M thinking) at $7.50.
        var cost = AiPricing.Cost(GeminiModels.Hydrogen, new AiUsage(PromptTokens: 2_000_000, OutputTokens: 1_000_000, ThinkingTokens: 1_000_000, CachedInputTokens: 1_000_000));

        Assert.Equal(1.50m + 0.075m + 15.00m, cost);
        Assert.Equal(0m, AiPricing.Cost(GeminiModels.Hydrogen, null));
        // An unlisted model is charged at the highest listed rate.
        Assert.Equal(AiPricing.Cost(GeminiModels.Hydrogen, new AiUsage(1000, 1000)), AiPricing.Cost("gemini-unknown", new AiUsage(1000, 1000)));
    }

    [Fact]
    public async Task Calls_are_recorded_and_refused_once_the_monthly_limit_is_reached()
    {
        await using var fixture = await Fixture.CreateAsync(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));
        var inner = new CountingAi(new AiUsage(PromptTokens: 200_000, OutputTokens: 100_000));
        var provider = new BudgetedAiModelProvider(inner, fixture.Ledger, NullLogger<BudgetedAiModelProvider>.Instance);
        await fixture.Ledger.SetLimitAsync(1.50m);

        // Each call costs 0.2 × $1.50 + 0.1 × $7.50 = $1.05.
        Assert.True((await provider.GenerateStructuredAsync(Request())).Succeeded);
        Assert.True((await provider.GenerateStructuredAsync(Request())).Succeeded);
        var refused = await provider.GenerateStructuredAsync(Request());

        Assert.Equal(BudgetedAiModelProvider.LimitReachedCode, refused.Failure?.Code);
        Assert.Equal(2, inner.Calls);
        var spend = await fixture.Ledger.GetAsync();
        Assert.Equal(("2026-12", 2, 400_000L, 200_000L, 2.10m, true), (spend.Month, spend.Calls, spend.InputTokens, spend.OutputTokens, spend.CostUsd, spend.LimitReached));

        // Raising or clearing the limit lets calls through again.
        await fixture.Ledger.SetLimitAsync(null);
        Assert.True((await provider.GenerateStructuredAsync(Request())).Succeeded);
    }

    [Fact]
    public async Task Concurrent_records_are_not_lost_and_a_new_month_starts_at_zero()
    {
        await using var fixture = await Fixture.CreateAsync(new DateTimeOffset(2026, 12, 31, 23, 0, 0, TimeSpan.Zero));

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => fixture.Ledger.RecordAsync(GeminiModels.FlashLite, new AiUsage(1000, 100))));
        Assert.Equal(20, (await fixture.Ledger.GetAsync()).Calls);

        fixture.Clock.Now = new DateTimeOffset(2027, 1, 1, 0, 30, 0, TimeSpan.Zero);
        var january = await fixture.Ledger.GetAsync();
        Assert.Equal(("2027-01", 0, 0m), (january.Month, january.Calls, january.CostUsd));
    }

    [Fact]
    public async Task Limit_must_be_a_sensible_amount()
    {
        await using var fixture = await Fixture.CreateAsync(DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.Ledger.SetLimitAsync(-1m));
        Assert.Equal(12.35m, (await fixture.Ledger.SetLimitAsync(12.345m)).MonthlyLimitUsd);
    }

    private static AiModelRequest Request() =>
        new(GeminiModels.Hydrogen, "system", "prompt", "test-v1", AiEvidencePayload.Empty, JsonDocument.Parse("{}").RootElement);

    private sealed class CountingAi(AiUsage usage) : IAiModelProvider
    {
        public int Calls { get; private set; }
        public string Id => "fake";

        public Task<AiModelResult> GenerateStructuredAsync(AiModelRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new AiModelResult(Id, request.Model, JsonDocument.Parse("{}").RootElement, TimeSpan.Zero, usage));
        }
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private SqliteConnection connection = null!;
        private ServiceProvider services = null!;
        public MutableClock Clock { get; private init; } = null!;
        public AiSpendLedger Ledger { get; private init; } = null!;

        public static async Task<Fixture> CreateAsync(DateTimeOffset now)
        {
            // A shared-cache database so that each ledger scope opens its own connection, as in the app.
            var name = $"Data Source=ai-spend-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            var keepAlive = new SqliteConnection(name);
            await keepAlive.OpenAsync();
            var collection = new ServiceCollection();
            collection.AddDbContext<RavenDbContext>(options => options.UseSqlite(name));
            var provider = collection.BuildServiceProvider();
            await using (var scope = provider.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<RavenDbContext>().Database.EnsureCreatedAsync();
            }

            var clock = new MutableClock(now);
            return new Fixture
            {
                connection = keepAlive,
                services = provider,
                Clock = clock,
                Ledger = new AiSpendLedger(provider.GetRequiredService<IServiceScopeFactory>(), clock)
            };
        }

        public async ValueTask DisposeAsync()
        {
            await services.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
