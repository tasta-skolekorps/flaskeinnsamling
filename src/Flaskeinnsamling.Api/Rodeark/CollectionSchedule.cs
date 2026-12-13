using System.Globalization;

namespace Flaskeinnsamling.Api.Rodeark;

/// <summary>
/// Collection calendar rules shared with the web pages: upcoming collection, handout Monday and
/// the "Lapper ut" (notices) text. Text is Bokmål and formatted without culture data because the
/// API runs with invariant globalization.
/// </summary>
public static class CollectionSchedule
{
    private static readonly string[] Weekdays = ["søndag", "mandag", "tirsdag", "onsdag", "torsdag", "fredag", "lørdag"];
    private static readonly string[] Months = ["januar", "februar", "mars", "april", "mai", "juni", "juli", "august", "september", "oktober", "november", "desember"];

    public static TimeZoneInfo Oslo { get; } = FindOslo();

    public static DateOnly Today(TimeProvider time) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Oslo).DateTime);

    /// <summary>The first collection on or after <paramref name="today"/>; the last one if all have passed.</summary>
    public static DateOnly? Upcoming(IEnumerable<string>? collections, DateOnly today)
    {
        var dates = (collections ?? []).Select(Parse).OfType<DateOnly>().Order().ToList();
        if (dates.Count == 0) return null;
        return dates.FirstOrDefault(d => d >= today, dates[^1]);
    }

    /// <summary>Package handout: the season override, else the Monday at least 2 weeks before the collection.</summary>
    public static DateOnly Handout(DateOnly collection, IReadOnlyDictionary<string, string>? handouts)
    {
        if (handouts is not null && handouts.TryGetValue(Key(collection), out var value) && Parse(value) is { } fixedDate)
            return fixedDate;
        var date = collection.AddDays(-14);
        while (date.DayOfWeek != DayOfWeek.Monday) date = date.AddDays(-1);
        return date;
    }

    /// <summary>When notices go into the mailboxes: a fixed season date, else the handout week's Wednesday, Sunday at the latest.</summary>
    public static string NoticesText(DateOnly collection, IReadOnlyDictionary<string, string>? handouts, IReadOnlyDictionary<string, string>? notices)
    {
        if (notices is not null && notices.TryGetValue(Key(collection), out var value) && Parse(value) is { } fixedDate)
            return FormatShort(fixedDate);
        var handout = Handout(collection, handouts);
        return $"{FormatShort(handout.AddDays(2))}, senest {FormatShort(handout.AddDays(6))}";
    }

    /// <summary>E.g. "onsdag 21. oktober 2026".</summary>
    public static string FormatLong(DateOnly date) => $"{FormatShort(date)} {date.Year}";

    /// <summary>E.g. "onsdag 21. oktober".</summary>
    public static string FormatShort(DateOnly date) => $"{Weekdays[(int)date.DayOfWeek]} {date.Day}. {Months[date.Month - 1]}";

    private static string Key(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly? Parse(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static TimeZoneInfo FindOslo()
    {
        foreach (var id in new[] { "Europe/Oslo", "W. Europe Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.Utc;
    }
}
