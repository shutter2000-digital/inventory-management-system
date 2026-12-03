using System.Globalization;

namespace Inventory.Api.Contracts;

public static class TransportDates
{
    private static readonly TimeZoneInfo Colombo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Colombo");
    private static readonly string[] UtcFormats = ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"];

    public static bool TryParseBusinessDate(string? input, out DateOnly date) =>
        DateOnly.TryParseExact(input, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static bool TryParseUtcTimestamp(string? input, out DateTimeOffset timestamp) =>
        DateTimeOffset.TryParseExact(input, UtcFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp);

    public static string FormatUtcTimestamp(DateTimeOffset timestamp) =>
        timestamp.ToUniversalTime().ToString(UtcFormats[1], CultureInfo.InvariantCulture);

    public static DateOnly ColomboBusinessDate(DateTimeOffset timestamp) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, Colombo).DateTime);
}

public sealed record BusinessDateRange(DateOnly? From, DateOnly? To)
{
    public static bool TryParse(string? from, string? to, out BusinessDateRange? range)
    {
        range = null;
        if (!TryParseBound(from, out var start) || !TryParseBound(to, out var end) || start > end)
        {
            return false;
        }

        range = new BusinessDateRange(start, end);
        return true;
    }

    private static bool TryParseBound(string? input, out DateOnly? bound)
    {
        bound = null;
        if (input is null)
        {
            return true;
        }

        if (!TransportDates.TryParseBusinessDate(input, out var date))
        {
            return false;
        }

        bound = date;
        return true;
    }
}
