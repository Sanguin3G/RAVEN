using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Profiles.Generation;
using Raven.Api.Features.Search;

namespace Raven.Api.Features.Research.Identity;

public interface IRegistryIdentitySearch
{
    /// <summary>Registered companies from the directory, in search order; branches are excluded.</summary>
    Task<IReadOnlyList<IdentityOption>> FindAsync(IdentityResolutionRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Identifies a Vietnamese company from the business directory instead of model memory.
/// One web search restricted to masothue.com returns pages whose URL carries the tax code
/// and whose title carries the legal name, so every candidate comes with an identifier
/// that can be checked. Results are cached because users often retry the same name.
/// </summary>
public sealed partial class RegistryIdentitySearch(
    ISearchProvider search,
    IMemoryCache cache,
    ILogger<RegistryIdentitySearch> logger) : IRegistryIdentitySearch
{
    public const string RegistryHost = "masothue.com";
    private const int SearchResults = 10;
    private const int MaxOptions = 6;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(12);

    public static bool AppliesTo(IdentityResolutionRequest request) =>
        string.IsNullOrWhiteSpace(request.Country) || VietnamTaxCode.AppliesTo(request.Country);

    public async Task<IReadOnlyList<IdentityOption>> FindAsync(IdentityResolutionRequest request, CancellationToken cancellationToken = default)
    {
        var name = request.Name.Trim();
        var key = $"registry-identity:{EvidenceGrounding.Fold(name)}";
        if (cache.TryGetValue(key, out IReadOnlyList<IdentityOption>? cached)) return cached!;

        SearchResponse response;
        try
        {
            response = await search.SearchAsync(new SearchRequest($"site:{RegistryHost} \"{name}\"", SearchResults), cancellationToken);
        }
        catch (Exception exception) when (exception is ProviderException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Not cached: the next attempt may reach the provider.
            logger.LogInformation("Registry identity search unavailable: {Reason}", exception.GetType().Name);
            return [];
        }

        var options = Match(name, response.Results);
        cache.Set(key, options, CacheLifetime);
        return options;
    }

    public static IReadOnlyList<IdentityOption> Match(string name, IEnumerable<SearchResult> results)
    {
        var wanted = EvidenceGrounding.Fold(name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (wanted.Length == 0) return [];

        // The search engine matched the quoted name somewhere on the page, which also
        // covers short names: "Vinamilk" finds CÔNG TY CỔ PHẦN SỮA VIỆT NAM. Only a legal
        // name containing every word counts as an exact match.
        return results
            .OrderBy(result => result.Rank)
            .Select(Parse)
            .OfType<RegistryEntry>()
            .DistinctBy(entry => entry.TaxId)
            .Take(MaxOptions)
            .Select(entry => (Entry: entry, Exact: ContainsWords(EvidenceGrounding.Fold(entry.LegalName), wanted)))
            .Select(match => new IdentityOption(
                $"registry-{match.Entry.TaxId}",
                match.Entry.LegalName,
                match.Entry.LegalName,
                "Vietnam",
                null,
                null,
                IdentityEntityType.Company,
                null,
                match.Exact ? IdentityRelationshipToQuery.Exact : IdentityRelationshipToQuery.Possible,
                match.Exact ? IdentityConfidence.High : IdentityConfidence.Medium,
                match.Entry.Snippet,
                match.Entry.TaxId,
                match.Entry.Url))
            .ToArray();
    }

    /// <summary>
    /// A company page is masothue.com/{tax code}-{slug}; its title reads
    /// "{tax code} - {LEGAL NAME}" with an optional " - MaSoThue" suffix.
    /// Branch pages (13-digit codes) are skipped: they are not separate companies.
    /// </summary>
    private static RegistryEntry? Parse(SearchResult result)
    {
        if (!Uri.TryCreate(result.Url, UriKind.Absolute, out var uri) ||
            !(uri.Host.Equals(RegistryHost, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith($".{RegistryHost}", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var path = CompanyPathRegex().Match(uri.AbsolutePath);
        if (!path.Success || !VietnamTaxCode.IsValid(path.Groups["tax"].Value)) return null;
        var taxId = path.Groups["tax"].Value;

        var title = TitleRegex().Match(result.Title ?? string.Empty);
        var legalName = title.Success && title.Groups["tax"].Value == taxId ? title.Groups["name"].Value.Trim() : null;
        if (string.IsNullOrWhiteSpace(legalName)) return null;

        // MaSoThue snippets repeat the name and a "⭐ tra cứu mã số thuế {code} -" lead-in before the address.
        var snippet = string.IsNullOrWhiteSpace(result.Snippet) ? null : WhitespaceRegex().Replace(
            SnippetBoilerplateRegex().Replace(result.Snippet.Replace(legalName, string.Empty, StringComparison.OrdinalIgnoreCase), " "), " ").Trim(' ', '-', '·');
        if (string.IsNullOrWhiteSpace(snippet)) snippet = null;
        return new RegistryEntry(taxId, legalName, result.Url,
            snippet is null ? $"Tax code {taxId}" : $"Tax code {taxId}. {snippet[..Math.Min(snippet.Length, 180)]}");
    }

    private static bool ContainsWords(string folded, IEnumerable<string> words)
    {
        var padded = $" {folded} ";
        return words.All(word => padded.Contains($" {word} ", StringComparison.Ordinal));
    }

    private sealed record RegistryEntry(string TaxId, string LegalName, string Url, string Snippet);

    [GeneratedRegex(@"^/(?<tax>\d{10})(?!-\d{3}(?:[-/]|$))(?:-[a-z0-9-]*)?/?$", RegexOptions.CultureInvariant)]
    private static partial Regex CompanyPathRegex();

    [GeneratedRegex(@"^\s*(?<tax>\d{10})\s*[-–—]\s*(?<name>.+?)(?:\s*[-–—|]\s*MaSo\w*)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"⭐|tra cứu mã số thuế\s*\d{10}\s*-?|Mã số thuế:\s*[\d-]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SnippetBoilerplateRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
