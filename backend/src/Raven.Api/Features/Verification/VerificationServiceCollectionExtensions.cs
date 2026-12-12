using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Raven.Api.Features.Verification;

public static class VerificationServiceCollectionExtensions
{
    public static IServiceCollection AddVerificationFeatures(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient<IDomainRegistrationLookup, RdapDomainRegistrationLookup>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(6);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/rdap+json, application/json");
        });
        services.AddScoped<IRegistrySnapshotService, RegistrySnapshotService>();
        services.AddScoped<ICompanyVerificationService, CompanyVerificationService>();
        return services;
    }
}
