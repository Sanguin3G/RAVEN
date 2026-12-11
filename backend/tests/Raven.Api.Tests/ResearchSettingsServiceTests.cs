using Raven.Api.Features.Research.Intelligence;
using Raven.Api.Features.Settings;

namespace Raven.Api.Tests;

public sealed class ResearchSettingsServiceTests
{
    [Fact]
    public async Task GetAsync_creates_and_persists_product_defaults()
    {
        var store = new InMemoryResearchSettingsStore();
        var service = new ResearchSettingsService(store);

        var settings = await service.GetAsync();
        var persisted = await store.GetAsync();

        Assert.Equal(GroundingMode.Auto, settings.GroundingMode);
        Assert.Equal("gemini-3.5-flash-lite", settings.ProfileModel);
        Assert.Equal("gemini-3.5-flash-lite", settings.ChatModel);
        Assert.Equal("gemini-3.5-flash-lite", settings.GroundingModel);
        Assert.Equal("gemini-4-hydrogen", settings.DeepResearchModel);
        Assert.True(settings.AiSourceRerankingEnabled);
        Assert.Equal(ProviderPreset.LocalFirst, settings.ProviderPreset);
        Assert.Equal(["brave"], settings.SearchProviderPriority);
        Assert.Equal(["crawl4ai-local"], settings.CrawlerProviderPriority);
        Assert.Equal(["brave", "exa"], settings.CustomSearchProviderPriority);
        Assert.Equal(["crawl4ai-local", "exa"], settings.CustomCrawlerProviderPriority);
        Assert.NotNull(persisted);
        Assert.Equal(ResearchSettingsEntity.SingletonKey, persisted!.Id);
    }

    [Fact]
    public async Task UpdateAsync_persists_values_for_a_new_service_instance()
    {
        var store = new InMemoryResearchSettingsStore();
        var firstService = new ResearchSettingsService(store);
        var expectedUpdate = new UpdateResearchSettingsRequest(
            GroundingMode.Always,
            "gemini-3.5-flash",
            "gemini-3.5-flash-lite",
            "gemini-3.5-flash-lite",
            false,
            ProviderPreset.Custom,
            ["exa", "brave", "EXA"],
            ["exa", "crawl4ai-local"],
            ChatModel: "gemini-4-hydrogen");

        var updated = await firstService.UpdateAsync(expectedUpdate);
        var reloaded = await new ResearchSettingsService(store).GetAsync();

        Assert.Equal(expectedUpdate.GroundingMode, updated.GroundingMode);
        Assert.Equal(expectedUpdate.ProfileModel, reloaded.ProfileModel);
        Assert.Equal(expectedUpdate.GroundingModel, reloaded.GroundingModel);
        Assert.Equal(expectedUpdate.DeepResearchModel, reloaded.DeepResearchModel);
        Assert.Equal("gemini-4-hydrogen", reloaded.ChatModel);
        Assert.False(reloaded.AiSourceRerankingEnabled);
        Assert.Equal(ProviderPreset.Custom, reloaded.ProviderPreset);
        Assert.Equal(["exa", "brave"], reloaded.SearchProviderPriority);
        Assert.Equal(["exa", "crawl4ai-local"], reloaded.CrawlerProviderPriority);
        Assert.Equal(["exa", "brave"], reloaded.CustomSearchProviderPriority);
        Assert.Equal(["exa", "crawl4ai-local"], reloaded.CustomCrawlerProviderPriority);
    }

    [Fact]
    public async Task Switching_presets_preserves_the_last_custom_route()
    {
        var store = new InMemoryResearchSettingsStore();
        var service = new ResearchSettingsService(store);
        var initial = await service.GetAsync();

        var custom = await service.UpdateAsync(new UpdateResearchSettingsRequest(
            initial.GroundingMode,
            initial.ProfileModel,
            initial.GroundingModel,
            initial.DeepResearchModel,
            initial.AiSourceRerankingEnabled,
            ProviderPreset.Custom,
            ["exa", "brave"],
            ["exa", "crawl4ai-local"]));

        var local = await service.UpdateAsync(new UpdateResearchSettingsRequest(
            custom.GroundingMode,
            custom.ProfileModel,
            custom.GroundingModel,
            custom.DeepResearchModel,
            custom.AiSourceRerankingEnabled,
            ProviderPreset.LocalFirst,
            ["brave"],
            ["crawl4ai-local"],
            CustomSearchProviderPriority: custom.CustomSearchProviderPriority,
            CustomCrawlerProviderPriority: custom.CustomCrawlerProviderPriority));

        Assert.Equal(["brave"], local.SearchProviderPriority);
        Assert.Equal(["exa", "brave"], local.CustomSearchProviderPriority);
        Assert.Equal(["exa", "crawl4ai-local"], local.CustomCrawlerProviderPriority);

        var restoredCustom = await service.UpdateAsync(new UpdateResearchSettingsRequest(
            local.GroundingMode,
            local.ProfileModel,
            local.GroundingModel,
            local.DeepResearchModel,
            local.AiSourceRerankingEnabled,
            ProviderPreset.Custom,
            local.CustomSearchProviderPriority,
            local.CustomCrawlerProviderPriority,
            CustomSearchProviderPriority: local.CustomSearchProviderPriority,
            CustomCrawlerProviderPriority: local.CustomCrawlerProviderPriority));

        Assert.Equal(["exa", "brave"], restoredCustom.SearchProviderPriority);
        Assert.Equal(["exa", "crawl4ai-local"], restoredCustom.CrawlerProviderPriority);
    }

    [Fact]
    public async Task ResetAsync_restores_defaults_after_a_custom_update()
    {
        var store = new InMemoryResearchSettingsStore();
        var service = new ResearchSettingsService(store);

        await service.UpdateAsync(new UpdateResearchSettingsRequest(
            GroundingMode.Off,
            "gemini-4-hydrogen",
            "gemini-4-hydrogen",
            "gemini-3.5-flash-lite",
            false,
            ProviderPreset.Cloud,
            ["exa"],
            ["exa"]));

        var reset = await service.ResetAsync();

        Assert.Equal(GroundingMode.Auto, reset.GroundingMode);
        Assert.Equal("gemini-3.5-flash-lite", reset.ProfileModel);
        Assert.Equal("gemini-3.5-flash-lite", reset.GroundingModel);
        Assert.Equal("gemini-4-hydrogen", reset.DeepResearchModel);
        Assert.Equal("gemini-3.5-flash-lite", reset.ChatModel);
        Assert.True(reset.AiSourceRerankingEnabled);
        Assert.Equal(ProviderPreset.LocalFirst, reset.ProviderPreset);
        Assert.Equal(["brave"], reset.SearchProviderPriority);
        Assert.Equal(["crawl4ai-local"], reset.CrawlerProviderPriority);
    }

    [Fact]
    public async Task Invalid_update_does_not_overwrite_previous_settings()
    {
        var store = new InMemoryResearchSettingsStore();
        var service = new ResearchSettingsService(store);
        var before = await service.GetAsync();

        var error = await Assert.ThrowsAsync<ResearchSettingsValidationException>(() => service.UpdateAsync(
            new UpdateResearchSettingsRequest(
                GroundingMode.Auto,
                "gemini-unknown",
                "gemini-3.5-flash-lite",
                "gemini-4-hydrogen",
                false,
                ProviderPreset.LocalFirst,
                [""],
                ["crawl4ai-local"])));
        var after = await service.GetAsync();

        Assert.Contains("Profile model is not supported.", error.Errors);
        Assert.Contains("Search provider IDs cannot be empty.", error.Errors);
        Assert.Equal(before.ProfileModel, after.ProfileModel);
        Assert.Equal(before.AiSourceRerankingEnabled, after.AiSourceRerankingEnabled);
        Assert.Equal(before.SearchProviderPriority, after.SearchProviderPriority);
    }

    [Fact]
    public async Task Update_without_chat_model_preserves_current_chat_choice()
    {
        var service = new ResearchSettingsService(new InMemoryResearchSettingsStore());
        var defaults = await service.GetAsync();
        var selected = await service.UpdateAsync(new UpdateResearchSettingsRequest(
            defaults.GroundingMode, defaults.ProfileModel, defaults.GroundingModel,
            defaults.DeepResearchModel, defaults.AiSourceRerankingEnabled, defaults.ProviderPreset,
            defaults.SearchProviderPriority, defaults.CrawlerProviderPriority,
            ChatModel: "gemini-4-hydrogen"));

        var legacyUpdate = await service.UpdateAsync(new UpdateResearchSettingsRequest(
            selected.GroundingMode, selected.ProfileModel, selected.GroundingModel,
            selected.DeepResearchModel, selected.AiSourceRerankingEnabled, selected.ProviderPreset,
            selected.SearchProviderPriority, selected.CrawlerProviderPriority));

        Assert.Equal("gemini-4-hydrogen", legacyUpdate.ChatModel);
    }

    [Fact]
    public async Task Invalid_chat_model_is_rejected_without_changing_other_settings()
    {
        var store = new InMemoryResearchSettingsStore();
        var service = new ResearchSettingsService(store);
        var before = await service.GetAsync();

        var error = await Assert.ThrowsAsync<ResearchSettingsValidationException>(() => service.UpdateAsync(
            new UpdateResearchSettingsRequest(
                before.GroundingMode, before.ProfileModel, before.GroundingModel, before.DeepResearchModel,
                before.AiSourceRerankingEnabled, before.ProviderPreset,
                before.SearchProviderPriority, before.CrawlerProviderPriority,
                ChatModel: "unsupported-model")));

        Assert.Contains("Chat model is not supported.", error.Errors);
        Assert.Equal(before.ChatModel, (await service.GetAsync()).ChatModel);
    }

    [Fact]
    public async Task UpdateAsync_rejects_removed_firecrawl_provider_ids()
    {
        var store = new InMemoryResearchSettingsStore();
        var service = new ResearchSettingsService(store);
        var before = await service.GetAsync();

        var error = await Assert.ThrowsAsync<ResearchSettingsValidationException>(() => service.UpdateAsync(
            new UpdateResearchSettingsRequest(
                GroundingMode.Auto,
                "gemini-3.5-flash-lite",
                "gemini-3.5-flash-lite",
                "gemini-4-hydrogen",
                true,
                ProviderPreset.Custom,
                ["firecrawl"],
                ["firecrawl"])));

        Assert.Contains("Search provider 'firecrawl' is not supported.", error.Errors);
        Assert.Contains("Crawler provider 'firecrawl' is not supported.", error.Errors);
        var after = await service.GetAsync();
        Assert.Equal(before.SearchProviderPriority, after.SearchProviderPriority);
        Assert.Equal(before.CrawlerProviderPriority, after.CrawlerProviderPriority);
    }

    [Fact]
    public async Task GetAsync_rewrites_legacy_firecrawl_values_and_preserves_valid_preferences()
    {
        var store = new InMemoryResearchSettingsStore();
        await store.SaveAsync(new ResearchSettingsEntity
        {
            Id = ResearchSettingsEntity.SingletonKey,
            SearchProviderPriority = ["firecrawl", "exa"],
            CrawlerProviderPriority = ["firecrawl", "exa"]
        });

        var settings = await new ResearchSettingsService(store).GetAsync();
        var persisted = await store.GetAsync();

        Assert.Equal(["exa"], settings.SearchProviderPriority);
        Assert.Equal(["exa"], settings.CrawlerProviderPriority);
        Assert.Equal(["exa"], persisted!.SearchProviderPriority);
        Assert.Equal(["exa"], persisted.CrawlerProviderPriority);
    }

    [Fact]
    public async Task GetAsync_upgrades_retired_gemini_models_and_persists_them()
    {
        var store = new InMemoryResearchSettingsStore();
        await store.SaveAsync(new ResearchSettingsEntity
        {
            Id = ResearchSettingsEntity.SingletonKey,
            ProfileModel = "gemini-3.8-flash",
            DeepResearchModel = "gemini-3.8-flash",
            ChatModel = "gemini-3.8-flash",
            SearchProviderPriority = ["brave"],
            CrawlerProviderPriority = ["crawl4ai-local"]
        });

        var settings = await new ResearchSettingsService(store).GetAsync();
        var persisted = await store.GetAsync();

        Assert.Equal("gemini-4-hydrogen", settings.ProfileModel);
        Assert.Equal("gemini-4-hydrogen", settings.DeepResearchModel);
        Assert.Equal("gemini-4-hydrogen", settings.ChatModel);
        Assert.Equal("gemini-4-hydrogen", persisted!.ProfileModel);
    }

    [Fact]
    public async Task GetAsync_uses_product_defaults_when_legacy_firecrawl_was_only_priority()
    {
        var store = new InMemoryResearchSettingsStore();
        await store.SaveAsync(new ResearchSettingsEntity
        {
            Id = ResearchSettingsEntity.SingletonKey,
            SearchProviderPriority = ["firecrawl"],
            CrawlerProviderPriority = ["firecrawl"]
        });

        var settings = await new ResearchSettingsService(store).GetAsync();

        Assert.Equal([ResearchSettingsDefaults.BraveSearchProvider], settings.SearchProviderPriority);
        Assert.Equal([ResearchSettingsDefaults.Crawl4AiLocalProvider], settings.CrawlerProviderPriority);
    }

    [Fact]
    public async Task GetAsync_repairs_an_invalid_persisted_row_to_defaults()
    {
        var store = new InMemoryResearchSettingsStore();
        await store.SaveAsync(new ResearchSettingsEntity
        {
            Id = ResearchSettingsEntity.SingletonKey,
            ProfileModel = "gemini-unavailable",
            GroundingModel = "gemini-3.5-flash-lite",
            DeepResearchModel = "gemini-4-hydrogen",
            SearchProviderPriority = ["brave"],
            CrawlerProviderPriority = ["crawl4ai-local"]
        });

        var repaired = await new ResearchSettingsService(store).GetAsync();

        Assert.Equal("gemini-3.5-flash-lite", repaired.ProfileModel);
        Assert.Equal(ProviderPreset.LocalFirst, repaired.ProviderPreset);
        Assert.True(repaired.AiSourceRerankingEnabled);
    }
}
