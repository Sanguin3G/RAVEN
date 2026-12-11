using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace Raven.Api.Features.Verification;

/// <summary>When a domain was registered, or why that could not be found out.</summary>
public sealed record DomainRegistration(string Domain, DateTimeOffset? RegisteredAt, string? Problem = null);

public interface IDomainRegistrationLookup
{
    Task<DomainRegistration> LookupAsync(string host, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads the registration date over RDAP. The IANA bootstrap file names each TLD's own
/// RDAP server, so the domain is sent only to the registry that holds it. Results are
/// cached because the verification panel loads with every Overview.
/// </summary>
public sealed class RdapDomainRegistrationLookup(
    HttpClient http,
    IMemoryCache cache,
    ILogger<RdapDomainRegistrationLookup> logger) : IDomainRegistrationLookup
{
    private const string BootstrapUrl = "https://data.iana.org/rdap/dns.json";
    private static readonly TimeSpan ResultLifetime = TimeSpan.FromDays(1);
    private static readonly TimeSpan FailureLifetime = TimeSpan.FromMinutes(10);

    // Second-level labels under which country registries sell names (example.com.vn).
    private static readonly HashSet<string> CountrySecondLevels =
        ["com", "net", "org", "edu", "gov", "co", "ac", "biz", "info", "name", "pro", "health", "int"];

    public async Task<DomainRegistration> LookupAsync(string host, CancellationToken cancellationToken = default)
    {
        var domain = RegistrableDomain(host);
        if (domain is null) return new DomainRegistration(host, null, "Not a domain name.");

        return (await cache.GetOrCreateAsync($"rdap:{domain}", async entry =>
        {
            var result = await QueryAsync(domain, cancellationToken);
            entry.AbsoluteExpirationRelativeToNow = result.Problem is { } problem && problem.StartsWith("Lookup failed", StringComparison.Ordinal)
                ? FailureLifetime
                : ResultLifetime;
            return result;
        }))!;
    }

    public static string? RegistrableDomain(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var value = host.Trim().ToLowerInvariant();
        if (Uri.TryCreate(value.Contains("://", StringComparison.Ordinal) ? value : $"https://{value}", UriKind.Absolute, out var uri))
        {
            value = uri.IdnHost;
        }

        var labels = value.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length < 2 || labels.Any(label => label.Length == 0) || labels[^1].All(char.IsAsciiDigit)) return null;
        var take = labels.Length >= 3 && labels[^1].Length == 2 && CountrySecondLevels.Contains(labels[^2]) ? 3 : 2;
        return string.Join('.', labels[^take..]);
    }

    private async Task<DomainRegistration> QueryAsync(string domain, CancellationToken cancellationToken)
    {
        try
        {
            var tld = domain[(domain.LastIndexOf('.') + 1)..];
            var servers = await GetBootstrapAsync(cancellationToken);
            if (!servers.TryGetValue(tld, out var server))
            {
                return new DomainRegistration(domain, null, $"The .{tld} registry offers no public RDAP lookup.");
            }

            using var response = await http.GetAsync($"{server.TrimEnd('/')}/domain/{domain}", cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new DomainRegistration(domain, null, "The registry has no record of this domain.");
            }

            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return new DomainRegistration(domain, ReadRegistrationDate(document.RootElement));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException
                                         && !cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("RDAP lookup for {Domain} failed: {Reason}", domain, exception.GetType().Name);
            return new DomainRegistration(domain, null, "Lookup failed; try again later.");
        }
    }

    public static DateTimeOffset? ReadRegistrationDate(JsonElement root)
    {
        if (!root.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array) return null;
        foreach (var item in events.EnumerateArray())
        {
            if (item.TryGetProperty("eventAction", out var action) && action.GetString() == "registration" &&
                item.TryGetProperty("eventDate", out var date) && date.TryGetDateTimeOffset(out var registeredAt))
            {
                return registeredAt;
            }
        }

        return null;
    }

    private async Task<IReadOnlyDictionary<string, string>> GetBootstrapAsync(CancellationToken cancellationToken) =>
        (await cache.GetOrCreateAsync("rdap:bootstrap", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = ResultLifetime;
            await using var stream = await http.GetStreamAsync(BootstrapUrl, cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var servers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var service in document.RootElement.GetProperty("services").EnumerateArray())
            {
                var url = service[1].EnumerateArray().Select(item => item.GetString()).FirstOrDefault(item => item?.StartsWith("https://", StringComparison.Ordinal) == true);
                if (url is null) continue;
                foreach (var tld in service[0].EnumerateArray()) servers.TryAdd(tld.GetString()!, url);
            }

            return (IReadOnlyDictionary<string, string>)servers;
        }))!;
}
