using EnvService.Reads;
using TUnit.Core;

namespace EnvService.Tests;

public class StationZoneTests
{
    /// <summary>Places on both sides of each line: the envfish-droid app's StationZoneTest, so the two agree.</summary>
    private static readonly (string Region, string Name, double Lat, double Lon, string Zone)[] Places =
    [
        ("CA-ON", "Kenora", 49.77, -94.49, "America/Winnipeg"),
        ("CA-ON", "Fort Frances", 48.61, -93.40, "America/Winnipeg"),
        ("CA-ON", "Ignace", 49.42, -91.66, "America/Winnipeg"),
        ("CA-ON", "Atikokan", 48.76, -91.62, "America/Winnipeg"),
        ("CA-ON", "Pickle Lake", 51.47, -90.19, "America/Winnipeg"),
        ("CA-ON", "Big Trout Lake", 53.82, -89.87, "America/Winnipeg"),
        ("CA-ON", "Upsala", 49.05, -90.47, "America/Toronto"),
        ("CA-ON", "Thunder Bay", 48.38, -89.25, "America/Toronto"),
        ("CA-ON", "Waterloo", 43.47, -80.52, "America/Toronto"),
        ("CA-QC", "Blanc-Sablon", 51.42, -57.13, "America/Blanc-Sablon"),
        ("CA-QC", "Natashquan", 50.18, -61.81, "America/Blanc-Sablon"),
        ("CA-QC", "Havre-Saint-Pierre", 50.24, -63.60, "America/Toronto"),
        ("CA-QC", "Magdalen Islands", 47.38, -61.87, "America/Halifax"),
        ("CA-QC", "Listuguj", 48.06, -66.75, "America/Halifax"),
        ("CA-QC", "Gaspe", 48.83, -64.48, "America/Toronto"),
        ("CA-NL", "Goose Bay", 53.30, -60.33, "America/Goose_Bay"),
        ("CA-NL", "Cartwright", 53.70, -57.02, "America/Goose_Bay"),
        ("CA-NL", "Mary's Harbour", 52.31, -55.83, "America/St_Johns"),
        ("CA-NL", "St. Anthony", 51.37, -55.58, "America/St_Johns"),
        ("CA-NU", "Iqaluit", 63.75, -68.52, "America/Iqaluit"),
        ("CA-NU", "Rankin Inlet", 62.81, -92.09, "America/Rankin_Inlet"),
        ("CA-NU", "Arctic Bay", 73.04, -85.15, "America/Rankin_Inlet"),
        ("CA-NU", "Cambridge Bay", 69.12, -105.05, "America/Cambridge_Bay"),
        ("CA-NU", "Kugaaruk", 68.53, -89.83, "America/Cambridge_Bay"),
        ("CA-NU", "Coral Harbour", 64.14, -83.17, "America/Atikokan"),
        ("CA-SK", "Creighton", 54.76, -101.90, "America/Winnipeg"),
        ("CA-SK", "Pelican Narrows", 55.19, -102.93, "America/Regina"),
        ("CA-BC", "Cranbrook", 49.51, -115.77, "America/Edmonton"),
        ("CA-BC", "Golden", 51.30, -116.97, "America/Edmonton"),
        ("CA-BC", "Creston", 49.10, -116.51, "America/Vancouver"),
        ("CA-BC", "Revelstoke", 50.99, -118.20, "America/Vancouver"),
        ("US-AK", "Adak", 51.88, -176.65, "America/Adak"),
        ("US-AK", "Attu, past the 180th meridian", 52.90, 172.90, "America/Adak"),
        ("US-AK", "Nikolski", 52.94, -168.87, "America/Anchorage"),
        ("US-AL", "Phenix City", 32.47, -85.00, "America/New_York"),
        ("US-AL", "Opelika", 32.65, -85.38, "America/Chicago"),
        ("US-AZ", "Window Rock (Navajo)", 35.68, -109.05, "America/Denver"),
        ("US-AZ", "Tuba City (Navajo)", 36.13, -111.24, "America/Denver"),
        ("US-AZ", "Kykotsmovi (Hopi)", 35.87, -110.62, "America/Phoenix"),
        ("US-AZ", "Page", 36.91, -111.46, "America/Phoenix"),
        ("US-FL", "Pensacola", 30.42, -87.22, "America/Chicago"),
        ("US-FL", "Wewahitchka", 30.11, -85.20, "America/Chicago"),
        ("US-FL", "Port St. Joe", 29.81, -85.30, "America/New_York"),
        ("US-FL", "Tallahassee", 30.44, -84.28, "America/New_York"),
        ("US-ID", "Grangeville", 45.93, -116.12, "America/Los_Angeles"),
        ("US-ID", "Riggins", 45.42, -116.32, "America/Boise"),
        ("US-IN", "Gary", 41.59, -87.35, "America/Chicago"),
        ("US-IN", "South Bend", 41.68, -86.25, "America/Indiana/Indianapolis"),
        ("US-IN", "Evansville", 37.97, -87.57, "America/Chicago"),
        ("US-IN", "Tell City", 37.95, -86.77, "America/Chicago"),
        ("US-IN", "Jasper", 38.39, -86.93, "America/Indiana/Indianapolis"),
        ("US-KS", "Goodland", 39.35, -101.71, "America/Denver"),
        ("US-KS", "Syracuse", 37.98, -101.75, "America/Denver"),
        ("US-KS", "Colby", 39.40, -101.05, "America/Chicago"),
        ("US-KY", "Bowling Green", 36.99, -86.44, "America/Chicago"),
        ("US-KY", "Campbellsville", 37.34, -85.34, "America/New_York"),
        ("US-MI", "Ironwood", 46.45, -90.17, "America/Chicago"),
        ("US-MI", "Ontonagon", 46.87, -89.31, "America/Detroit"),
        ("US-ND", "Dickinson", 46.88, -102.79, "America/Denver"),
        ("US-ND", "Mandan", 46.83, -100.89, "America/Chicago"),
        ("US-NE", "Ogallala", 41.13, -101.72, "America/Denver"),
        ("US-NE", "North Platte", 41.12, -100.77, "America/Chicago"),
        ("US-NV", "West Wendover", 40.74, -114.07, "America/Denver"),
        ("US-NV", "Wells", 41.11, -114.96, "America/Los_Angeles"),
        ("US-OR", "Ontario", 44.03, -116.96, "America/Boise"),
        ("US-OR", "McDermitt", 42.00, -117.72, "America/Los_Angeles"),
        ("US-OR", "Burns", 43.59, -119.05, "America/Los_Angeles"),
        ("US-SD", "Fort Pierre", 44.35, -100.37, "America/Denver"),
        ("US-SD", "Pierre", 44.37, -100.35, "America/Chicago"),
        ("US-TN", "Chattanooga", 35.05, -85.31, "America/New_York"),
        ("US-TN", "Crossville", 35.95, -85.03, "America/Chicago"),
        ("US-TX", "El Paso", 31.76, -106.49, "America/Denver"),
        ("US-TX", "Van Horn", 31.04, -104.83, "America/Chicago"),
    ];

    [Test]
    public async Task ThePlaceChoosesBetweenTwoZones()
    {
        string wrong = string.Join("; ", Places
            .Select(p => (p.Name, p.Zone, Got: StationZone.IdOf(p.Region[..2], p.Region[3..], p.Lat, p.Lon)))
            .Where(p => p.Got != p.Zone).Select(p => $"{p.Name}: {p.Got}, not {p.Zone}"));

        await Assert.That(wrong).IsEqualTo("");
        await Assert.That(Places.Select(p => p.Region).Distinct().Order()).IsEquivalentTo(StationZoneAreas.ByRegion.Keys.Order());
    }

    [Test]
    public async Task EveryZoneIsKnownToTheSystem()
    {
        IEnumerable<string> unknown = StationZoneAreas.ByRegion.Values.SelectMany(a => a).Select(a => a.ZoneId)
            .Concat(Places.Select(p => p.Zone)).Distinct().Where(id => !TimeZoneInfo.TryFindSystemTimeZoneById(id, out _));

        await Assert.That(string.Join(' ', unknown)).IsEqualTo("");
    }

    [Test]
    public async Task CodesAreTrimmedInAnyCaseAndUnknownIsNull()
    {
        await Assert.That(StationZone.IdOf("US ", " ak", 61.2, -149.9)).IsEqualTo("America/Anchorage");
        await Assert.That(StationZone.IdOf("US", "ZZ", 45, -90)).IsNull();
        await Assert.That(StationZone.IdOf(null, null, 45, -90)).IsNull();
    }
}
