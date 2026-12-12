namespace Raven.Api.Features.Ai.Spend;

/// <summary>
/// Refuses model calls once this month's estimated spend reaches the user's limit,
/// and records the tokens and estimated cost of every call that reaches the provider.
/// Calls already running when the limit is reached still finish, so the total can
/// end slightly above the limit.
/// </summary>
public sealed class BudgetedAiModelProvider(
    IAiModelProvider inner,
    IAiSpendLedger ledger,
    ILogger<BudgetedAiModelProvider> logger) : IAiModelProvider
{
    public const string LimitReachedCode = "ai_spending_limit_reached";

    public string Id => inner.Id;

    public async Task<AiModelResult> GenerateStructuredAsync(AiModelRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var spend = await ledger.GetAsync(cancellationToken);
        if (spend.LimitReached)
        {
            return new AiModelResult(inner.Id, request.Model, null, TimeSpan.Zero, Failure: new AiFailure(
                LimitReachedCode,
                $"This month's AI spending limit of ${spend.MonthlyLimitUsd:0.00} has been reached. Raise it in Settings or wait for next month.",
                Retryable: false));
        }

        var result = await inner.GenerateStructuredAsync(request, cancellationToken);
        try
        {
            await ledger.RecordAsync(string.IsNullOrWhiteSpace(result.Model) ? request.Model : result.Model, result.Usage, CancellationToken.None);
        }
        catch (Exception exception)
        {
            // Losing one record must not fail the research that paid for it.
            logger.LogWarning("Could not record AI spend: {Reason}", exception.GetType().Name);
        }

        return result;
    }
}
