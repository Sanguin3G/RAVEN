using Microsoft.AspNetCore.Http.HttpResults;

namespace Raven.Api.Features.Verification;

public static class VerificationEndpoints
{
    public static IEndpointRouteBuilder MapVerificationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/companies/{id:guid}/verification", GetAsync)
            .WithTags("Companies")
            .WithName("GetCompanyVerification")
            .WithSummary("Rule-based legitimacy checks from the registry, stored sources and domain records")
            .Produces<CompanyVerificationResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
        return app;
    }

    private static async Task<Results<Ok<CompanyVerificationResponse>, NotFound>> GetAsync(
        Guid id,
        ICompanyVerificationService verification,
        CancellationToken cancellationToken)
    {
        var result = await verification.VerifyAsync(id, cancellationToken);
        return result is null ? TypedResults.NotFound() : TypedResults.Ok(result);
    }
}
