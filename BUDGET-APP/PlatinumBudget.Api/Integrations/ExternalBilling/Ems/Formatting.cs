using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PlatinumBudget.Api.Integrations.ExternalBilling.Ems;

/// <summary>Spec §3: money = 2dp decimal strings, consumption = 6dp, dates YYYY-MM-DD, timestamps UTC ISO 8601.</summary>
public static partial class Fmt
{
    public static string? Money(decimal? v) =>
        v is null ? null : Math.Round(v.Value, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture);

    public static string? Quantity(decimal? v) =>
        v is null ? null : Math.Round(v.Value, 6, MidpointRounding.AwayFromZero).ToString("0.000000", CultureInfo.InvariantCulture);

    public static string? Date(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Timestamp(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static string ShortHash(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)))[..12].ToLowerInvariant();

    [GeneratedRegex(@"^(\d{4})/(\d{4})$")]
    private static partial Regex FinYearRegex();

    /// <summary>Validates "2026/2027" and returns the start calendar year.</summary>
    public static int ParseFinancialYear(string? financialYear)
    {
        var m = FinYearRegex().Match(financialYear ?? string.Empty);
        if (!m.Success || int.Parse(m.Groups[2].Value) != int.Parse(m.Groups[1].Value) + 1)
            throw ApiProblemException.BadRequest("INVALID_FINANCIAL_YEAR",
                "financialYear must look like 2026/2027.", new FieldError("financialYear", "Expected YYYY/YYYY+1."));
        return int.Parse(m.Groups[1].Value);
    }

    /// <summary>EMS stores the year as "2026/2027" in most tables but some installs use "2026/27"; match both.</summary>
    public static string[] SourceFinancialYearForms(int startYear) =>
        [$"{startYear}/{startYear + 1}", $"{startYear}/{(startYear + 1) % 100:00}"];

    public static DateOnly? ParseDate(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        throw ApiProblemException.BadRequest("INVALID_DATE", $"{field} must be YYYY-MM-DD.", new FieldError(field, "Expected YYYY-MM-DD."));
    }
}

/// <summary>Opaque cursor bound to the snapshot and filter set, so a cursor can't be replayed against different data.</summary>
public static class Cursor
{
    public static string Encode(string snapshotId, string filterHash, int lastSortKey) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{snapshotId}|{filterHash}|{lastSortKey}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static int? Decode(string? cursor, string snapshotId, string filterHash)
    {
        if (string.IsNullOrEmpty(cursor)) return null;
        try
        {
            var b64 = cursor.Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(b64)).Split('|');
            if (parts.Length == 3 && parts[0] == snapshotId && parts[1] == filterHash && int.TryParse(parts[2], out var key))
                return key;
        }
        catch (FormatException) { }
        throw ApiProblemException.BadRequest("INVALID_CURSOR",
            "cursor does not belong to this snapshot and filter set. Restart pagination without a cursor.");
    }

    public static int PageSize(int? requested)
    {
        if (requested is null) return 100;
        if (requested is < 1 or > 500)
            throw ApiProblemException.BadRequest("INVALID_PAGE_SIZE", "pageSize must be between 1 and 500.",
                new FieldError("pageSize", "1-500"));
        return requested.Value;
    }
}
