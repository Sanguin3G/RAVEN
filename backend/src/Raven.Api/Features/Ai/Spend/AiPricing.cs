namespace Raven.Api.Features.Ai.Spend;

/// <summary>
/// Paid-tier Gemini list prices in USD per million tokens, from
/// https://ai.google.dev/gemini-api/docs/pricing (checked 2026-12-11).
/// The figures are an estimate of what Google bills: free-tier keys pay nothing,
/// and grounding searches are billed separately.
/// </summary>
public static class AiPricing
{
    public sealed record Rate(decimal Input, decimal Output, decimal CachedInput);

    private static readonly Dictionary<string, Rate> Rates = new(StringComparer.OrdinalIgnoreCase)
    {
        [GeminiModels.Hydrogen] = new(1.50m, 7.50m, 0.075m),
        [GeminiModels.FlashLite] = new(0.30m, 2.50m, 0.03m),
    };

    /// <summary>A model without a listed price is charged at the highest known rate, so the cap errs on the safe side.</summary>
    private static readonly Rate Fallback = new(
        Rates.Values.Max(rate => rate.Input),
        Rates.Values.Max(rate => rate.Output),
        Rates.Values.Max(rate => rate.CachedInput));

    public static bool IsListed(string model) => Rates.ContainsKey(model);

    /// <summary>
    /// Gemini reports cached tokens inside the prompt count and thinking tokens
    /// separately from output; thinking is billed at the output rate.
    /// </summary>
    public static decimal Cost(string model, AiUsage? usage)
    {
        if (usage is null) return 0m;
        var rate = Rates.GetValueOrDefault(model.Trim(), Fallback);
        var cached = Math.Max(0, usage.CachedInputTokens ?? 0);
        var input = Math.Max(0, (usage.PromptTokens ?? 0) - cached);
        var output = Math.Max(0, usage.OutputTokens ?? 0) + Math.Max(0, usage.ThinkingTokens ?? 0);
        return (input * rate.Input + cached * rate.CachedInput + output * rate.Output) / 1_000_000m;
    }
}
