using Microsoft.Extensions.Options;
using Raven.Api.Features.Ai;
using Raven.Api.Features.Profiles.Generation;
using Raven.Api.Features.Profiles.Persistence;
using Raven.Api.Features.Research.Sources;
using Raven.Api.Features.Profiles.Changes;
using Raven.Api.Features.Settings;

namespace Raven.Api.Features.Profiles;

public static class ProfileServiceCollectionExtensions
{
    public static IServiceCollection AddCompanyProfiles(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ProfileGenerationOptions>(configuration.GetSection(ProfileGenerationOptions.SectionName));
        services.AddScoped<IProfileInputBuilder>(serviceProvider => new ProfileInputBuilder(
            serviceProvider.GetRequiredService<ISourceAuthorityPolicy>()));
        services.AddScoped<IProfileGenerationService>(serviceProvider => new ProfileGenerationService(
            serviceProvider.GetRequiredService<IAiModelProvider>(),
            serviceProvider.GetRequiredService<IProfileInputBuilder>(),
            serviceProvider.GetRequiredService<IOptions<ProfileGenerationOptions>>().Value,
            serviceProvider.GetRequiredService<IResearchSettingsService>()));
        services.AddScoped<ICompanyProfilePersistenceService, CompanyProfilePersistenceService>();
        services.AddScoped<IProfileDiffService, ProfileDiffService>();
        services.AddScoped<IProfileChangeQueryService, ProfileChangeQueryService>();
        services.AddScoped<ICompanyProfileWorkflowService, CompanyProfileWorkflowService>();
        return services;
    }
}
