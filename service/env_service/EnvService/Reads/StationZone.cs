using System.Globalization;
using EnvService.Data;

namespace EnvService.Reads;

/// <summary>An area on the clock of <paramref name="zoneId"/>, as rings of "lat,lon" points.</summary>
internal sealed class StationZoneArea(string zoneId, params string[] rings)
{
    private readonly (double Lat, double Lon)[][] _rings = Array.ConvertAll(rings, ring => Array.ConvertAll(ring.Split(' '), Point));

    public string ZoneId { get; } = zoneId;

    /// <summary>Whether the point is in the area: a line drawn from it to the north crosses the rings an odd number of times.</summary>
    public bool Contains(double lat, double lon)
    {
        bool inside = false;
        foreach ((double Lat, double Lon)[] ring in _rings)
        {
            (double lat0, double lon0) = ring[^1];
            foreach ((double lat1, double lon1) in ring)
            {
                if ((lon0 > lon) != (lon1 > lon) && lat < lat0 + (lat1 - lat0) * (lon - lon0) / (lon1 - lon0))
                {
                    inside = !inside;
                }
                (lat0, lon0) = (lat1, lon1);
            }
        }
        return inside;
    }

    private static (double Lat, double Lon) Point(string point)
    {
        string[] parts = point.Split(',');
        return (double.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// A station's time zone, from its province or state and, where that has two clocks, its place. The stored
/// <c>station.tz</c> is not used: it is 0 for every US station, missing for others, and knows no daylight saving.
/// The same rules as the envfish-droid app's <c>stationZone()</c>.
/// </summary>
internal static class StationZone
{
    /// <summary>The zone most of each province or state keeps.</summary>
    private static readonly IReadOnlyDictionary<string, string> RegionZoneIds = new Dictionary<string, string>
    {
        ["CA-NL"] = "America/St_Johns", ["CA-NS"] = "America/Halifax", ["CA-PE"] = "America/Halifax",
        ["CA-NB"] = "America/Moncton", ["CA-QC"] = "America/Toronto", ["CA-ON"] = "America/Toronto",
        ["CA-MB"] = "America/Winnipeg", ["CA-SK"] = "America/Regina", ["CA-AB"] = "America/Edmonton",
        ["CA-BC"] = "America/Vancouver", ["CA-YT"] = "America/Whitehorse", ["CA-NT"] = "America/Edmonton",
        ["CA-NU"] = "America/Iqaluit",
        ["US-CT"] = "America/New_York", ["US-DE"] = "America/New_York", ["US-DC"] = "America/New_York",
        ["US-FL"] = "America/New_York", ["US-GA"] = "America/New_York", ["US-KY"] = "America/New_York",
        ["US-ME"] = "America/New_York", ["US-MD"] = "America/New_York", ["US-MA"] = "America/New_York",
        ["US-NH"] = "America/New_York", ["US-NJ"] = "America/New_York", ["US-NY"] = "America/New_York",
        ["US-NC"] = "America/New_York", ["US-OH"] = "America/New_York", ["US-PA"] = "America/New_York",
        ["US-RI"] = "America/New_York", ["US-SC"] = "America/New_York", ["US-VT"] = "America/New_York",
        ["US-VA"] = "America/New_York", ["US-WV"] = "America/New_York",
        ["US-AL"] = "America/Chicago", ["US-AR"] = "America/Chicago", ["US-IL"] = "America/Chicago",
        ["US-IA"] = "America/Chicago", ["US-KS"] = "America/Chicago", ["US-LA"] = "America/Chicago",
        ["US-MN"] = "America/Chicago", ["US-MS"] = "America/Chicago", ["US-MO"] = "America/Chicago",
        ["US-NE"] = "America/Chicago", ["US-ND"] = "America/Chicago", ["US-OK"] = "America/Chicago",
        ["US-SD"] = "America/Chicago", ["US-TN"] = "America/Chicago", ["US-TX"] = "America/Chicago",
        ["US-WI"] = "America/Chicago",
        ["US-IN"] = "America/Indiana/Indianapolis", ["US-MI"] = "America/Detroit",
        ["US-CO"] = "America/Denver", ["US-MT"] = "America/Denver", ["US-NM"] = "America/Denver",
        ["US-UT"] = "America/Denver", ["US-WY"] = "America/Denver", ["US-ID"] = "America/Boise",
        ["US-AZ"] = "America/Phoenix", ["US-CA"] = "America/Los_Angeles", ["US-NV"] = "America/Los_Angeles",
        ["US-OR"] = "America/Los_Angeles", ["US-WA"] = "America/Los_Angeles", ["US-AK"] = "America/Anchorage",
        ["US-HI"] = "Pacific/Honolulu", ["US-PR"] = "America/Puerto_Rico",
    };

    /// <summary>The IANA zone id, or null for an unknown province or state.</summary>
    public static string? IdOf(string? country, string? state, double lat, double lon)
    {
        string region = country?.Trim().ToUpperInvariant() + "-" + state?.Trim().ToUpperInvariant();
        double west = lon > 0 ? lon - 360 : lon; // the last Aleutians lie past the 180th meridian
        if (StationZoneAreas.ByRegion.TryGetValue(region, out StationZoneArea[]? areas)
            && Array.Find(areas, a => a.Contains(lat, west)) is { } area)
        {
            return area.ZoneId;
        }
        return RegionZoneIds.GetValueOrDefault(region);
    }

    /// <summary>The sids, ascending, of the stations whose own date is behind the UTC date at <paramref name="utcNow"/>.</summary>
    public static IReadOnlyList<int> SidsOnDayBefore(IEnumerable<StationInfo> stations, DateTime utcNow)
    {
        DateOnly utcDate = DateOnly.FromDateTime(utcNow);
        return [.. stations.Where(s => LocalDate(s, utcNow) < utcDate).Select(s => s.Sid).Order()];
    }

    /// <summary>The date at the station at <paramref name="utcNow"/>; the UTC date when its zone is not known.</summary>
    public static DateOnly LocalDate(StationInfo? station, DateTime utcNow)
    {
        string? id = station is null ? null : IdOf(station.Country, station.State, station.Lat, station.Lon);
        return id is not null && TimeZoneInfo.TryFindSystemTimeZoneById(id, out TimeZoneInfo? zone)
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcNow, zone))
            : DateOnly.FromDateTime(utcNow);
    }
}
