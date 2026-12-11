namespace Raven.Api.Features.Ai;

/// <summary>
/// The single list of Gemini generation models RAVEN supports. Settings,
/// defaults, validation, and the Settings model catalog all read from here.
/// </summary>
public static class GeminiModels
{
    public const string FlashLite = "gemini-3.5-flash-lite";
    public const string Flash = "gemini-3.5-flash";
    public const string Hydrogen = "gemini-4-hydrogen";

    public static IReadOnlyList<GeminiModelOptionResponse> Catalog { get; } =
    [
        new(FlashLite, "Gemini 3.5 Flash-Lite", "Fast · high-throughput · good for identity and interactive tasks", "Unverified"),
        new(Flash, "Gemini 3.5 Flash", "Balanced capability and throughput for structured tasks", "Unverified"),
        new(Hydrogen, "Gemini 4 Hydrogen", "Highest capability for synthesis and complex analysis", "Unverified")
    ];

    /// <summary>Retired model IDs that saved settings may still hold, mapped to their replacement.</summary>
    private static readonly Dictionary<string, string> Replacements = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gemini-3.8-flash"] = Hydrogen
    };

    public static bool IsSupported(string? model) =>
        model is not null && Catalog.Any(option => option.Id == model.Trim());

    /// <summary>Trims the ID and upgrades a retired model to its replacement.</summary>
    public static string Normalize(string model)
    {
        var trimmed = model.Trim();
        return Replacements.GetValueOrDefault(trimmed, trimmed);
    }
}
