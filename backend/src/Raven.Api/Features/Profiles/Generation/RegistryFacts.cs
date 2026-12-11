using System.Text.Json;
using Raven.Api.Features.Companies;
using Raven.Api.Features.Research;
using Raven.Api.Features.Research.Parsing;
using Raven.Api.Features.Research.Sources;

namespace Raven.Api.Features.Profiles.Generation;

/// <summary>
/// Copies facts that a deterministic parser already extracted from a registry or
/// business-directory page straight into the profile. These fields never depend on
/// the model; where the model disagreed, the conflict is reported for review.
/// </summary>
public static class RegistryFacts
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly MaSoThueSourceParser Parser = new();

    private static bool IsMalformedVietnameseCode(string value) =>
        Digits(value).Length is 10 or 13 && !VietnamTaxCode.IsValid(value);

    public static bool IsRegistrySource(SourceKind kind) =>
        kind is SourceKind.OfficialBusinessRegistry or SourceKind.BusinessDirectory or SourceKind.BusinessRegistry;

    public static void Apply(
        CompanyProfileCandidate candidate,
        ProfileIdentityHints hints,
        IReadOnlyCollection<SourceDocument> sources,
        ICollection<string> warnings)
    {
        var registry = sources
            .Where(source => IsRegistrySource(source.SourceKind))
            .Select(source => (Source: source, Facts: Read(source.Content, source.StructuredFactsJson)))
            .Where(item => item.Facts is not null)
            .OrderByDescending(item => item.Source.SourceKind == SourceKind.OfficialBusinessRegistry)
            .ThenByDescending(item => item.Source.RetrievedAt)
            .FirstOrDefault();
        if (registry.Facts is not { } facts) return;

        var source = registry.Source;
        var registryTaxId = facts.TaxId is null ? null : VietnamTaxCode.Normalize(facts.TaxId) ?? facts.TaxId.Trim();

        // A directory page for a similarly named company is a common search mistake.
        // When the user gave a tax code, a registry page with a different one is not used.
        var hintedTaxId = hints.RegistrationNumberOrTaxId is null ? null : VietnamTaxCode.Normalize(hints.RegistrationNumberOrTaxId) ?? hints.RegistrationNumberOrTaxId.Trim();
        if (hintedTaxId is not null && registryTaxId is not null && Digits(hintedTaxId) != Digits(registryTaxId))
        {
            warnings.Add($"Registry source '{source.Url}' lists tax code {registryTaxId}, not the supplied {hintedTaxId}; its facts were not used.");
            return;
        }

        // Without a supplied code, a different well-formed tax code that survived quote
        // grounding means two sources describe two companies. Do not pick one silently.
        if (hintedTaxId is null && registryTaxId is not null &&
            candidate.RegistrationNumberOrTaxId is { } sourcedTaxId &&
            Digits(sourcedTaxId) != Digits(registryTaxId) && !IsMalformedVietnameseCode(sourcedTaxId))
        {
            warnings.Add($"Registry source '{source.Url}' lists tax code {registryTaxId}, but other sources give {sourcedTaxId}. " +
                         "It may describe a different company; its facts were not used. Confirm the tax code and research again.");
            return;
        }

        // Without any tax code to compare, the names must have something distinctive in common.
        string?[] ours = [hints.DisplayName, hints.LegalName], theirs = [facts.LegalName, facts.InternationalName];
        if (hintedTaxId is null && CompanyNames.HasDistinctiveWord(ours) && CompanyNames.HasDistinctiveWord(theirs) &&
            !CompanyNames.ShareDistinctiveWord(ours, theirs))
        {
            warnings.Add($"Registry source '{source.Url}' is for \"{facts.LegalName}\", whose name shares nothing with this company's. " +
                         "It is probably a namesake; its facts were not used.");
            return;
        }

        if (registryTaxId is not null)
        {
            if (candidate.RegistrationNumberOrTaxId is { } modelTaxId && Digits(modelTaxId) != Digits(registryTaxId))
            {
                warnings.Add($"Registry tax code {registryTaxId} replaced the model's {modelTaxId}.");
            }

            candidate.RegistrationNumberOrTaxId = registryTaxId;
            SetEvidence(candidate, "registrationNumberOrTaxId", source, facts.TaxId!);
        }

        if (!string.IsNullOrWhiteSpace(facts.LegalName))
        {
            if (candidate.LegalName is { } modelName &&
                EvidenceGrounding.Normalize(modelName) != EvidenceGrounding.Normalize(facts.LegalName))
            {
                warnings.Add($"Registry legal name \"{facts.LegalName.Trim()}\" replaced the model's \"{modelName}\".");
            }

            candidate.LegalName = facts.LegalName.Trim();
            SetEvidence(candidate, "legalName", source, facts.LegalName);
        }

        if (!string.IsNullOrWhiteSpace(facts.Status))
        {
            candidate.LegalStatus = ParseStatus(facts.Status);
            candidate.LegalStatusDetail = facts.Status.Trim();
            candidate.LegalStatusAsOf = source.RetrievedAt;
            SetEvidence(candidate, "legalStatus", source, facts.Status);
        }

        if (string.IsNullOrWhiteSpace(candidate.Headquarters) && !string.IsNullOrWhiteSpace(facts.RegisteredAddress))
        {
            candidate.Headquarters = facts.RegisteredAddress.Trim();
            SetEvidence(candidate, "headquarters", source, facts.RegisteredAddress);
        }
    }

    /// <summary>
    /// Maps registry wording to a standing. Vietnamese labels follow the tax authority's
    /// published statuses; anything unrecognized stays Unknown with its text kept.
    /// </summary>
    public static CompanyLegalStatus ParseStatus(string? text)
    {
        var value = EvidenceGrounding.Normalize(text);
        if (value.Length == 0) return CompanyLegalStatus.Unknown;
        if (value.Contains("không hoạt động tại địa chỉ") || value.Contains("khong hoat dong tai dia chi") ||
            value.Contains("not operating at") || value.Contains("not at registered address"))
            return CompanyLegalStatus.NotAtRegisteredAddress;
        if (value.Contains("tạm ngừng") || value.Contains("tam ngung") || value.Contains("tạm nghỉ") || value.Contains("tam nghi") || value.Contains("suspend"))
            return CompanyLegalStatus.Suspended;
        // MaSoThue also abbreviates: "Ngừng HĐ nhưng chưa hoàn thành thủ tục chấm dứt hiệu lực MST".
        if (value.Contains("ngừng hoạt động") || value.Contains("ngung hoat dong") || value.Contains("ngừng hđ") || value.Contains("ngung hd") || value.Contains("đã đóng") ||
            value.Contains("giải thể") || value.Contains("phá sản") || value.Contains("dissolved") ||
            value.Contains("closed") || value.Contains("ceased") || value.Contains("inactive") || value.Contains("bankrupt") || value.Contains("liquidat"))
            return CompanyLegalStatus.Closed;
        if (value.Contains("đang hoạt động") || value.Contains("dang hoat dong") || value.Contains("active") ||
            value.Contains("operating"))
            return CompanyLegalStatus.Active;
        return CompanyLegalStatus.Unknown;
    }

    /// <summary>
    /// Re-parses the stored page text with the current parser, so fixes to the parser also
    /// apply to older sources; falls back to the facts saved at acquisition time.
    /// </summary>
    public static MaSoThueParsedFacts? Read(string? content, string? structuredFactsJson)
    {
        var parsed = Parser.Parse(content);
        if (HasFacts(parsed)) return parsed;
        if (string.IsNullOrWhiteSpace(structuredFactsJson)) return null;
        try
        {
            var stored = JsonSerializer.Deserialize<MaSoThueParsedFacts>(structuredFactsJson, JsonOptions);
            return stored is not null && HasFacts(stored) ? stored : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool HasFacts(MaSoThueParsedFacts facts) =>
        facts.TaxId is not null || facts.LegalName is not null || facts.Status is not null;

    private static void SetEvidence(CompanyProfileCandidate candidate, string field, SourceDocument source, string quote)
    {
        foreach (var existing in candidate.Evidence.Where(e => EvidenceGrounding.FieldRoot(e.FieldPath) == field).ToArray())
        {
            candidate.Evidence.Remove(existing);
        }

        var evidence = new ProfileEvidence
        {
            CompanyProfileCandidateId = candidate.Id,
            FieldPath = field,
            Quote = quote.Trim().Length > 600 ? quote.Trim()[..600] : quote.Trim()
        };
        evidence.SourceDocumentIds.Add(source.Id);
        candidate.Evidence.Add(evidence);
    }

    private static string Digits(string value) => new(value.Where(char.IsAsciiDigit).ToArray());
}
