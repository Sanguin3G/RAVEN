using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Raven.Api.Data;

namespace Raven.Api.Features.Verification;

public sealed record CompanyVerificationResponse(RegistrySnapshot? Registry);

public static class VerificationEndpoints
{
    public static IEndpointRouteBuilder MapVerificationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/companies/{id:guid}/verification", GetAsync)
            .WithTags("Companies")
            .WithName("GetCompanyVerification")
            .WithSummary("Rule-based checks on a company's standing, computed from stored sources")
            .Produces<CompanyVerificationResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status404NotFound);
        return app;
    }

    private static async Task<Results<Ok<CompanyVerificationResponse>, NotFound>> GetAsync(
        Guid id,
        RavenDbContext db,
        IRegistrySnapshotService registry,
        CancellationToken cancellationToken)
    {
        if (!await db.Companies.AnyAsync(company => company.Id == id, cancellationToken)) return TypedResults.NotFound();
        return TypedResults.Ok(new CompanyVerificationResponse(await registry.GetLatestAsync(id, cancellationToken)));
    }
}
