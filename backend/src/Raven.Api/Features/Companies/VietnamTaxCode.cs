namespace Raven.Api.Features.Companies;

/// <summary>
/// Format and check-digit validation for Vietnamese enterprise tax codes (mã số thuế).
/// A head office has 10 digits; a dependent unit adds a 3-digit suffix (e.g. 0101248141-001).
/// A valid check digit proves the code is well formed, not that the company exists or is active.
/// </summary>
public static class VietnamTaxCode
{
    private static readonly int[] Weights = [31, 29, 23, 19, 17, 13, 7, 5, 3];

    /// <summary>Returns the canonical form (digits, with "-NNN" for branches) or null when invalid.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        if (value.Any(ch => !char.IsAsciiDigit(ch) && ch is not ('-' or ' ' or '.'))) return null;
        if (digits.Length is not (10 or 13)) return null;
        if (!HasValidCheckDigit(digits)) return null;
        if (digits.Length == 13 && digits[10..] == "000") return null;

        return digits.Length == 10 ? digits : $"{digits[..10]}-{digits[10..]}";
    }

    public static bool IsValid(string? value) => Normalize(value) is not null;

    /// <summary>True when the text names Vietnam, so the MST rules apply.</summary>
    public static bool AppliesTo(string? country)
    {
        if (string.IsNullOrWhiteSpace(country)) return false;
        var normalized = country.Trim().ToLowerInvariant();
        return normalized is "vn" or "vnm" || normalized.Contains("vietnam") || normalized.Contains("viet nam") ||
               normalized.Contains("việt nam");
    }

    private static bool HasValidCheckDigit(string digits)
    {
        var sum = 0;
        for (var i = 0; i < Weights.Length; i++)
        {
            sum += (digits[i] - '0') * Weights[i];
        }

        var check = 10 - sum % 11;
        return check < 10 && check == digits[9] - '0';
    }
}
