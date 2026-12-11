using Microsoft.AspNetCore.Http.HttpResults;

namespace Raven.Api.Features.Ai.Spend;

public static class AiSpendEndpoints
{
    public static IEndpointRouteBuilder MapAiSpendEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/ai/spend").WithTags("Settings");
        group.MapGet("", (IAiSpendLedger ledger, CancellationToken cancellationToken) => ledger.GetAsync(cancellationToken))
            .WithName("GetAiSpend")
            .WithSummary("Estimated Gemini spend this month and the monthly limit");
        group.MapPut("/limit", SetLimitAsync)
            .WithName("SetAiSpendLimit")
            .WithSummary("Set or clear the monthly AI spending limit");
        return app;
    }

    private static async Task<Results<Ok<AiSpendResponse>, ValidationProblem>> SetLimitAsync(
        UpdateAiBudgetRequest request,
        IAiSpendLedger ledger,
        CancellationToken cancellationToken)
    {
        if (request.MonthlyLimitUsd is < 0 or > AiSpendLedger.MaximumLimitUsd)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["monthlyLimitUsd"] = [$"Enter an amount between 0 and {AiSpendLedger.MaximumLimitUsd:0}, or leave it empty for no limit."]
            });
        }

        return TypedResults.Ok(await ledger.SetLimitAsync(request.MonthlyLimitUsd, cancellationToken));
    }
}
