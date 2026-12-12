using Microsoft.EntityFrameworkCore;
using Raven.Api.Data;

namespace Raven.Api.Features.Ai.Spend;

/// <summary>Running totals of model use for one calendar month (UTC).</summary>
public sealed class AiSpendMonth
{
    /// <summary>"yyyy-MM".</summary>
    public string Month { get; set; } = string.Empty;
    public int Calls { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    /// <summary>Estimated cost in millionths of a US dollar.</summary>
    public long CostMicros { get; set; }
}

/// <summary>The user's monthly AI spending limit. A single row; no row or a null limit means no cap.</summary>
public sealed class AiBudget
{
    public const string SingletonKey = "ai";
    public string Id { get; set; } = SingletonKey;
    public decimal? MonthlyLimitUsd { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed record AiSpendResponse(
    string Month,
    decimal CostUsd,
    int Calls,
    long InputTokens,
    long OutputTokens,
    decimal? MonthlyLimitUsd,
    bool LimitReached);

public sealed record UpdateAiBudgetRequest(decimal? MonthlyLimitUsd);

public interface IAiSpendLedger
{
    Task<AiSpendResponse> GetAsync(CancellationToken cancellationToken = default);
    Task<AiSpendResponse> SetLimitAsync(decimal? monthlyLimitUsd, CancellationToken cancellationToken = default);
    Task RecordAsync(string model, AiUsage? usage, CancellationToken cancellationToken = default);
}

/// <summary>
/// Persists spend in its own short-lived DbContext so that model calls running
/// in parallel inside one request never share a context.
/// </summary>
public sealed class AiSpendLedger(IServiceScopeFactory scopes, TimeProvider clock) : IAiSpendLedger
{
    public const decimal MaximumLimitUsd = 100_000m;

    public async Task<AiSpendResponse> GetAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RavenDbContext>();
        var month = CurrentMonth();
        var spend = await db.AiSpendMonths.AsNoTracking().SingleOrDefaultAsync(row => row.Month == month, cancellationToken);
        var budget = await db.AiBudgets.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var cost = (spend?.CostMicros ?? 0) / 1_000_000m;
        var limit = budget?.MonthlyLimitUsd;
        return new AiSpendResponse(month, decimal.Round(cost, 4), spend?.Calls ?? 0, spend?.InputTokens ?? 0, spend?.OutputTokens ?? 0,
            limit, limit is not null && cost >= limit);
    }

    public async Task<AiSpendResponse> SetLimitAsync(decimal? monthlyLimitUsd, CancellationToken cancellationToken = default)
    {
        if (monthlyLimitUsd is < 0 or > MaximumLimitUsd)
        {
            throw new ArgumentOutOfRangeException(nameof(monthlyLimitUsd), $"The monthly limit must be between 0 and {MaximumLimitUsd:0}.");
        }

        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RavenDbContext>();
            var budget = await db.AiBudgets.SingleOrDefaultAsync(cancellationToken);
            if (budget is null)
            {
                budget = new AiBudget();
                db.AiBudgets.Add(budget);
            }

            budget.MonthlyLimitUsd = monthlyLimitUsd is null ? null : decimal.Round(monthlyLimitUsd.Value, 2, MidpointRounding.AwayFromZero);
            budget.UpdatedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }

        return await GetAsync(cancellationToken);
    }

    public async Task RecordAsync(string model, AiUsage? usage, CancellationToken cancellationToken = default)
    {
        var micros = (long)decimal.Round(AiPricing.Cost(model, usage) * 1_000_000m);
        long input = Math.Max(0, usage?.PromptTokens ?? 0);
        long output = Math.Max(0, usage?.OutputTokens ?? 0) + Math.Max(0, usage?.ThinkingTokens ?? 0);
        var month = CurrentMonth();

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RavenDbContext>();
        // One atomic upsert, so concurrent calls cannot lose each other's increments.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO AiSpendMonths (Month, Calls, InputTokens, OutputTokens, CostMicros)
            VALUES ({month}, 1, {input}, {output}, {micros})
            ON CONFLICT(Month) DO UPDATE SET
                Calls = Calls + 1,
                InputTokens = InputTokens + excluded.InputTokens,
                OutputTokens = OutputTokens + excluded.OutputTokens,
                CostMicros = CostMicros + excluded.CostMicros
            """, cancellationToken);
    }

    private string CurrentMonth() => clock.GetUtcNow().ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
}
