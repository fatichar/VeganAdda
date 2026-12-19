using System.IO.Compression;
using System.Text.Json;
using VeganAdda.Contracts;

namespace VeganAdda.Web.Features.Shared;

/// <summary>Local time zones of the pinned location catalog, for events and members.</summary>
public static class TimeZoneCatalog
{
    private sealed record Entry(string Country, string State, string City, string TimeZone);
    private sealed record Zones(Dictionary<(string Country, string State, string City), string> Cities, Dictionary<string, string> Countries);
    private static readonly Lazy<Zones> Catalog = new(Read);

    private static Zones Read()
    {
        using var resource = typeof(TimeZoneCatalog).Assembly.GetManifestResourceStream("EventLocations.time-zones.json.gz")
            ?? throw new InvalidOperationException("The time zone catalog is missing.");
        using var compressed = new GZipStream(resource, CompressionMode.Decompress);
        var entries = JsonSerializer.Deserialize<Entry[]>(compressed, Wire.Json) ?? [];
        var cities = new Dictionary<(string Country, string State, string City), string>();
        foreach (var group in entries.GroupBy(entry => Key(entry.Country, entry.State, entry.City)))
            if (Single(group) is { } zone) cities[group.Key] = zone;
        // A country with a single time zone (India, for example) covers cities the catalog doesn't list.
        var countries = new Dictionary<string, string>();
        foreach (var group in entries.GroupBy(entry => entry.Country.Trim().ToUpperInvariant()))
            if (Single(group) is { } zone) countries[group.Key] = zone;
        return new(cities, countries);
    }

    private static string? Single(IEnumerable<Entry> entries)
        => entries.Select(entry => entry.TimeZone).Distinct(StringComparer.Ordinal).Take(2).ToArray() is [var zone] ? zone : null;

    /// <summary>The city's time zone; an event needs a listed city with a known zone.</summary>
    public static string Resolve(string country, string state, string city)
        => Valid(Catalog.Value.Cities.GetValueOrDefault(Key(country, state, city)))?.Id
            ?? throw new ApiException(400, "We couldn't determine the time zone for this city. Choose a listed city with a known local time zone.");

    /// <summary>A member's local time zone: their city's, else their country's, else UTC.</summary>
    public static TimeZoneInfo ForMember(string country, string state, string city)
        => Valid(Catalog.Value.Cities.GetValueOrDefault(Key(country, state, city)))
            ?? Valid(Catalog.Value.Countries.GetValueOrDefault(country.Trim().ToUpperInvariant()))
            ?? TimeZoneInfo.Utc;

    /// <summary>Today's date where the member lives.</summary>
    public static DateOnly MemberToday(string country, string state, string city, DateTimeOffset now)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, ForMember(country, state, city)).DateTime);

    private static TimeZoneInfo? Valid(string? zone)
    {
        if (zone == null) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(zone); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    private static (string Country, string State, string City) Key(string country, string state, string city)
        => (country.Trim().ToUpperInvariant(), state.Trim().ToUpperInvariant(), city.Trim().ToUpperInvariant());
}
