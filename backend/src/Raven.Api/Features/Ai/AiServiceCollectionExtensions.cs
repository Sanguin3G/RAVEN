using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Raven.Api.Features.Ai.Spend;
using Raven.Api.Features.Research.Events;

namespace Raven.Api.Features.Ai;

public static class AiServiceCollectionExtensions
{
    /// <summary>
    /// Registers the neutral AI provider boundary and Gemini REST adapter.
    /// Call from Program.cs with:
    /// <c>builder.Services.AddGeminiAi(builder.Configuration);</c>
    /// </summary>
    public static IServiceCollection AddGeminiAi(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<GeminiOptions>(configuration.GetSection(GeminiOptions.SectionName));
        services.PostConfigure<GeminiOptions>(options =>
        {
            options.ApiKey = configuration["GEMINI_API_KEY"] ?? options.ApiKey;
            options.BaseUrl = configuration["GEMINI_BASE_URL"] ?? options.BaseUrl;
            options.ApiVersion = configuration["GEMINI_API_VERSION"] ?? options.ApiVersion;

            if (int.TryParse(configuration["GEMINI_TIMEOUT_SECONDS"], out var timeoutSeconds))
            {
                options.TimeoutSeconds = timeoutSeconds;
            }

            if (int.TryParse(configuration["GEMINI_MAX_EVIDENCE_CHARACTERS"], out var maxEvidenceCharacters))
            {
                options.MaxEvidenceCharacters = maxEvidenceCharacters;
            }
        });

        services.AddHttpClient<GeminiProvider>((serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<GeminiOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds));
        });
        services.AddHttpClient<IGeminiModelCatalog, GeminiModelCatalog>((serviceProvider, client) =>
        {
            client.Timeout = TimeSpan.FromSeconds(4);
        });
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IAiSpendLedger, AiSpendLedger>();
        // Every structured model call passes the spending limit, then telemetry.
        services.AddScoped<IAiModelProvider>(serviceProvider => new InstrumentedAiModelProvider(
            new BudgetedAiModelProvider(
                serviceProvider.GetRequiredService<GeminiProvider>(),
                serviceProvider.GetRequiredService<IAiSpendLedger>(),
                serviceProvider.GetRequiredService<ILogger<BudgetedAiModelProvider>>()),
            serviceProvider.GetRequiredService<IResearchEventWriter>(),
            serviceProvider.GetRequiredService<IResearchExecutionContext>()));

        return services;
    }
}
