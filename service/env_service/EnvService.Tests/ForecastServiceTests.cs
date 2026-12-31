using System.Text.Json.Nodes;
using EnvService.Data;
using EnvService.Reads;
using EnvService.Web;
using Microsoft.Extensions.Time.Testing;
using TUnit.Core;

namespace EnvService.Tests;

internal sealed class FakeForecastStore : IForecastStore
{
    public string? Stations;
    public string? Reasoning;
    public Func<DateTime, string>? ReasoningAt;
    public string? Meta;
    public Func<int, DateTime, int?>? ChanceAt;
    public int Calls;
    public (Guid Fish, double Lat, double Lon, int Radius, string? Country, int Limit)? LastStations;
    public DateTime? LastAt;

    public Task<string?> StationsJsonAsync(Guid fishId, double lat, double lon, int radiusKm, string? country, int limit, CancellationToken ct)
    {
        Calls++;
        LastStations = (fishId, lat, lon, radiusKm, country, limit);
        return Task.FromResult(Stations);
    }

    public Task<string?> StationChanceJsonAsync(Guid fishId, DateTime atUtc, IReadOnlyCollection<int> sids, CancellationToken ct)
    {
        Calls++;
        JsonNode[] found = [.. sids.Where(sid => ChanceAt!(sid, atUtc) is not null)
            .Select(sid => new JsonObject { ["sid"] = sid, ["today"] = ChanceAt!(sid, atUtc) })];
        return Task.FromResult<string?>(new JsonArray(found).ToJsonString());
    }

    public Task<string?> ReasoningJsonAsync(int sid, Guid fishId, DateTime atUtc, CancellationToken ct)
    {
        Calls++;
        LastAt = atUtc;
        return Task.FromResult(ReasoningAt?.Invoke(atUtc) ?? Reasoning);
    }

    public Task<string?> PlotMetaJsonAsync(int sid, Guid fishId, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(Meta);
    }
}

public class ForecastServiceTests
{
    private const string Fish = "2cffb500-3e59-4120-9460-055856e9ac5c";
    private static readonly DateTime Now = new(2026, 11, 25, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 11, 25);

    private const string ReasoningJson =
        "{\"sid\":12,\"today\":61,\"pressure\":{\"state\":\"FRONT\",\"mm\":759.8},\"week\":[" +
        "{\"date\":\"2026-11-25\",\"probability\":61},{\"date\":\"2026-11-26\",\"probability\":55}," +
        "{\"date\":\"2026-11-27\",\"probability\":50},{\"date\":\"2026-11-28\",\"probability\":50}," +
        "{\"date\":\"2026-11-29\",\"probability\":50},{\"date\":\"2026-11-30\",\"probability\":50}," +
        "{\"date\":\"2026-12-01\",\"probability\":50}]}";

    private static WeatherDayRow Day(DateOnly dt, decimal? mm, double? high = 5.26, int? rain = 2) => new(
        12, dt, null, high, -1.75, 3, 4, 1.5, 0.5, rain, 40, 80, 12.34, 270, "W", mm, 61, "rain", "Rain", "Light rain",
        2, Now, null, null, null, null, null);

    private static (ForecastService S, FakeForecastStore Fish, FakeReadStore Env) Make()
    {
        var fish = new FakeForecastStore { Reasoning = ReasoningJson, Meta = "{\"sid\":12,\"place\":\"Roseau R\",\"fish\":\"Walleye\",\"country\":\"US\",\"state\":\"MN\",\"lakeid\":\"15fb4adf-2892-e811-9104-00155d007b12\",\"lakename\":\"Roseau River\"}" };
        var env = new FakeReadStore();
        var cache = new StationCache();
        cache.Load([new StationInfo(12, "05112000", "x", "US", "MN", 48.9, -96.4, 0, 2, "ROSEAU", null, "", null, null, true, true,
            new DateTime(2026, 11, 24, 0, 0, 0, DateTimeKind.Utc), null)], Now);
        return (new ForecastService(fish, env, cache, new FakeTimeProvider(Now)), fish, env);
    }

    [Test]
    public async Task Stations_ValidatesAndClampsLikeDocapi()
    {
        (ForecastService s, FakeForecastStore fish, _) = Make();
        fish.Stations = "{\"total\":0,\"stations\":[]}";

        await s.StationsAsync(Fish.ToUpperInvariant(), "43.456", "-80.494", "900", "us", "0", default);

        await Assert.That(fish.LastStations).IsEqualTo((Guid.Parse(Fish), 43.46, -80.49, 500, (string?)"US", 50));
        await Assert.That(() => s.StationsAsync(null, "1", "1", null, null, null, default)).Throws<InvalidRequestException>();
        await Assert.That(() => s.StationsAsync(Fish, "91", "1", null, null, null, default)).Throws<InvalidRequestException>();
        await Assert.That(() => s.StationsAsync(Fish, "1", "1", null, "MX", null, default)).Throws<InvalidRequestException>();
    }

    [Test]
    public async Task Stations_UnknownFishIs404()
    {
        (ForecastService s, _, _) = Make();

        await Assert.That(() => s.StationsAsync(Fish, "1", "1", null, null, null, default)).Throws<NotFoundException>();
    }

    [Test]
    public async Task Reasoning_FillsWeatherOfDay0AndTheWeek()
    {
        (ForecastService s, _, FakeReadStore env) = Make();
        env.Weather.Add(Day(Today, 755.0m));
        env.Weather.Add(Day(Today.AddDays(1), 756.0m, high: null, rain: null));

        JsonNode doc = await s.ReasoningAsync("12", Fish, null, default);

        await Assert.That((string?)doc["weather"]!["conditions"]).IsEqualTo("Rain");
        await Assert.That((double?)doc["weather"]!["airHigh"]).IsEqualTo(5.3);
        await Assert.That((double?)doc["weather"]!["wind"]).IsEqualTo(12.3);
        await Assert.That((int?)doc["weather"]!["precipMm"]).IsEqualTo(2);
        await Assert.That((string?)doc["week"]![1]!["weather"]!["conditions"]).IsEqualTo("Rain");
        await Assert.That(doc["week"]![1]!["weather"]!.AsObject().ContainsKey("airHigh")).IsFalse();
        await Assert.That(doc["week"]![2]!.AsObject().ContainsKey("weather")).IsFalse();
    }

    [Test]
    public async Task Reasoning_DayMovesTheDateAndIsChecked()
    {
        (ForecastService s, FakeForecastStore fish, _) = Make();

        await s.ReasoningAsync("12", Fish, "3", default);

        await Assert.That(fish.LastAt).IsEqualTo(Now.AddDays(3));
        await Assert.That(() => s.ReasoningAsync("12", Fish, "7", default)).Throws<InvalidRequestException>();
        await Assert.That(() => s.ReasoningAsync("0", Fish, null, default)).Throws<InvalidRequestException>();
    }

    [Test]
    public async Task Reasoning_UnknownPairIs404()
    {
        (ForecastService s, FakeForecastStore fish, _) = Make();
        fish.Reasoning = null;

        await Assert.That(() => s.ReasoningAsync("12", Fish, null, default)).Throws<NotFoundException>();
    }

    [Test]
    public async Task Plot_SeriesSpan23DaysWithMmAndMeans()
    {
        (ForecastService s, _, FakeReadStore env) = Make();
        env.Water.Add(new WaterDayRow(12, Today.AddDays(-1), 24, 15.1234, 307.2384, null, null, null));
        env.Weather.Add(Day(Today, 755.0m));
        env.Weather.Add(Day(Today.AddDays(-1), 754.0m));

        JsonNode doc = await s.PlotAsync("12", Fish, default);
        JsonNode plot = doc["plot"]!;

        await Assert.That(plot["date"]!.AsArray().Count).IsEqualTo(23);
        await Assert.That((string?)plot["date"]![0]).IsEqualTo("Tue 10");
        await Assert.That((string?)plot["date"]![15]).IsEqualTo("Wed 25");
        await Assert.That((string?)plot["units"]!["pressure"]).IsEqualTo("mmHg");
        // renamed, not refilled: an app build that reads "pressure" as hPa finds no series instead of mm values
        await Assert.That((decimal?)plot["pressureMm"]![15]).IsEqualTo(755.0m);
        await Assert.That(plot.AsObject().ContainsKey("pressure")).IsFalse();
        await Assert.That((double?)plot["discharge"]![14]).IsEqualTo(15.123);
        await Assert.That((double?)plot["level"]![14]).IsEqualTo(307.238);
        await Assert.That(plot["discharge"]![15]).IsNull();
        // today = the air temperature, other days the day temperature; precipitation = (day + night) / 2
        await Assert.That((double?)plot["temperature"]![15]).IsEqualTo(4);
        await Assert.That((double?)plot["temperature"]![14]).IsEqualTo(3);
        await Assert.That((double?)plot["precipitation"]![15]).IsEqualTo(1.0);
        await Assert.That((string?)plot["stamp"]).IsEqualTo("2026-11-24 00:00:00.0000000");
        await Assert.That((string?)plot["place"]).IsEqualTo("Roseau R");
        await Assert.That(doc["week"]!.AsArray().Count).IsEqualTo(7);
        await Assert.That((string?)doc["fishId"]).IsEqualTo(Fish);
    }

    [Test]
    public async Task Plot_Calendar23RowsPlaceholdersAndTruncatedNumbers()
    {
        (ForecastService s, _, FakeReadStore env) = Make();
        env.Weather.Add(Day(Today.AddDays(-15), 750.0m));
        env.Weather.Add(Day(Today, 755.0m, high: -2.96));

        JsonNode doc = await s.PlotAsync("12", Fish, default);
        JsonArray cal = doc["calendar"]!.AsArray();

        await Assert.That(cal.Count).IsEqualTo(23);
        await Assert.That((string?)cal[0]!["dt"]).IsEqualTo("2026-11-10");
        await Assert.That((string?)cal[1]!["shortText"]).IsEqualTo("");
        await Assert.That((int?)cal[1]!["temperature_high"]).IsEqualTo(0);
        await Assert.That((int?)cal[15]!["temperature_high"]).IsEqualTo(-3);
        await Assert.That((int?)cal[15]!["temperature_low"]).IsEqualTo(-1);
        await Assert.That((int?)cal[15]!["wind_max_speed"]).IsEqualTo(12);
        await Assert.That((int?)cal[15]!["precipitation"]).IsEqualTo(2);
    }

    [Test]
    public async Task Plot_UnknownPairIs404()
    {
        (ForecastService s, FakeForecastStore fish, _) = Make();
        fish.Meta = null;

        await Assert.That(() => s.PlotAsync("12", Fish, default)).Throws<NotFoundException>();
    }

    [Test]
    public async Task Answers_AreCachedForTheSameArguments()
    {
        (ForecastService s, FakeForecastStore fish, _) = Make();

        JsonNode a = await s.ReasoningAsync("12", Fish, null, default);
        a["today"] = 0;
        JsonNode b = await s.ReasoningAsync("12", Fish, "0", default);

        await Assert.That(fish.Calls).IsEqualTo(1);
        await Assert.That((int?)b["today"]).IsEqualTo(61);
    }

    /// <summary>A document as env.fn_fish_reasoning_json builds it: 7 days from the asked date, a day's score = its day of the month.</summary>
    private static string ReasoningFrom(DateTime at) => new JsonObject
    {
        ["today"] = at.Day,
        ["week"] = new JsonArray([.. Enumerable.Range(0, 7).Select(i => (JsonNode)new JsonObject
        {
            ["date"] = at.AddDays(i).ToString("yyyy-MM-dd"),
            ["probability"] = at.AddDays(i).Day,
        })]),
    }.ToJsonString();

    private static (ForecastService S, FakeForecastStore Fish, FakeReadStore Env, FakeTimeProvider Clock) MakeAt(
        string utc, string country = "CA", string? state = "ON", double lat = 43.47, double lon = -80.52)
    {
        DateTime now = DateTime.Parse(utc, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
        var fish = new FakeForecastStore { ReasoningAt = ReasoningFrom, Meta = "{\"sid\":12}" };
        var env = new FakeReadStore();
        var cache = new StationCache();
        // tz 0, as many stored stations have: the zone must come from the state and the place
        cache.Load([new StationInfo(12, "02GA010", "x", country, state, lat, lon, 0, 2, "GRAND", null, "", null, null, true, true, now, null)], now);
        var clock = new FakeTimeProvider(new DateTimeOffset(now));
        return (new ForecastService(fish, env, cache, clock), fish, env, clock);
    }

    private static string Dates(JsonNode doc) => string.Join(' ', doc["week"]!.AsArray().Select(d => ((string)d!["date"]!)[5..]));

    [Test]
    public async Task Plot_InTheEveningTheWeekStartsOnTheStationsDay()
    {
        (ForecastService s, FakeForecastStore fish, FakeReadStore env, _) = MakeAt("2026-12-31T03:30:00Z"); // Wed 30, 22:30 in Ontario
        env.Weather.Add(Day(new DateOnly(2026, 12, 30), 755.0m));
        env.Weather.Add(Day(new DateOnly(2026, 12, 16), 750.0m)); // the calendar has day -15 only when it is stored

        JsonNode doc = await s.PlotAsync("12", Fish, default);

        await Assert.That(Dates(doc)).IsEqualTo("12-30 12-31 01-01 01-02 01-03 01-04 01-05");
        await Assert.That((int?)doc["week"]![0]!["probability"]).IsEqualTo(30);
        await Assert.That((string?)doc["week"]![0]!["weather"]!["conditions"]).IsEqualTo("Rain");
        await Assert.That(fish.LastAt).IsEqualTo(new DateTime(2026, 12, 30, 3, 30, 0, DateTimeKind.Utc));
        // the series and the calendar stay on the UTC date (index 15): the website reads them by position
        await Assert.That((string?)doc["plot"]!["date"]![15]).IsEqualTo("Thu 31");
        await Assert.That((string?)doc["calendar"]![15]!["dt"]).IsEqualTo("2026-12-31");
        await Assert.That((string?)doc["calendar"]![14]!["dt"]).IsEqualTo("2026-12-30");
    }

    [Test]
    [Arguments("2026-12-30T05:00:00Z")] // 00:00 in Ontario
    [Arguments("2026-12-30T15:00:00Z")]
    [Arguments("2026-12-30T23:59:59Z")]
    public async Task Daytime_AsksForNowAsBefore(string utc)
    {
        (ForecastService s, FakeForecastStore fish, _, FakeTimeProvider clock) = MakeAt(utc);

        JsonNode plot = await s.PlotAsync("12", Fish, default);
        await Assert.That(fish.LastAt).IsEqualTo(clock.GetUtcNow().UtcDateTime);
        await Assert.That(Dates(plot)).StartsWith("12-30 ");

        await s.ReasoningAsync("12", Fish, "2", default);
        await Assert.That(fish.LastAt).IsEqualTo(clock.GetUtcNow().UtcDateTime.AddDays(2));
    }

    [Test]
    public async Task Reasoning_DaysCountFromTheStationsDay()
    {
        (ForecastService s, FakeForecastStore fish, _, _) = MakeAt("2026-12-31T03:30:00Z");

        JsonNode today = await s.ReasoningAsync("12", Fish, null, default);
        JsonNode tomorrow = await s.ReasoningAsync("12", Fish, "1", default);

        await Assert.That((int?)today["today"]).IsEqualTo(30);
        await Assert.That((int?)tomorrow["today"]).IsEqualTo(31);
        // whole days back: tomorrow is asked for at the real time, as day 0 was before
        await Assert.That(fish.LastAt).IsEqualTo(new DateTime(2026, 12, 31, 3, 30, 0, DateTimeKind.Utc));
    }

    [Test]
    public async Task Answers_CachedInTheEveningAreNotServedAfterTheStationsMidnight()
    {
        (ForecastService s, _, _, FakeTimeProvider clock) = MakeAt("2026-12-31T04:59:00Z");

        await Assert.That(Dates(await s.PlotAsync("12", Fish, default))).StartsWith("12-30 ");
        clock.Advance(TimeSpan.FromMinutes(2));
        await Assert.That(Dates(await s.PlotAsync("12", Fish, default))).StartsWith("12-31 ");
        await Assert.That((int?)(await s.ReasoningAsync("12", Fish, null, default))["today"]).IsEqualTo(31);
    }

    [Test]
    [Arguments("2026-07-01T03:59:00Z", "CA", "ON", 43.47, -80.52, "06-30")] // daylight saving: UTC-4
    [Arguments("2026-07-01T04:00:00Z", "CA", "ON", 43.47, -80.52, "07-01")]
    [Arguments("2026-12-31T05:30:00Z", "US", "FL", 30.42, -87.22, "12-30")] // Pensacola keeps Central time, most of Florida Eastern
    [Arguments("2026-12-31T07:59:00Z", "US", "CA", 38.58, -121.49, "12-30")]
    [Arguments("2026-12-31T03:30:00Z", "CA", null, 43.47, -80.52, "12-31")] // unknown zone: the UTC date, as before
    public async Task Week_FollowsTheStationsClock(string utc, string country, string? state, double lat, double lon, string first)
    {
        (ForecastService s, _, _, _) = MakeAt(utc, country, state, lat, lon);

        await Assert.That(Dates(await s.PlotAsync("12", Fish, default))).StartsWith(first + " ");
    }

    [Test]
    public async Task Week_WithoutAStationCacheStartsOnTheUtcDate()
    {
        var fish = new FakeForecastStore { ReasoningAt = ReasoningFrom, Meta = "{\"sid\":12}" };
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 31, 3, 30, 0, TimeSpan.Zero));
        var s = new ForecastService(fish, new FakeReadStore(), new StationCache(), clock);

        await Assert.That(Dates(await s.PlotAsync("12", Fish, default))).StartsWith("12-31 ");
    }

    private const int Waterloo = 263862, NewWestminster = 300001, NoZone = 300002;

    /// <summary>The list as env.fn_forecast_stations_json builds it: the stored chance of the UTC date (92) at every station.</summary>
    private const string StoredList =
        "{\"total\":3,\"stations\":[{\"sid\":263862,\"name\":\"LAUREL CREEK\",\"today\":92,\"marker\":8,\"distanceKm\":0.5}," +
        "{\"sid\":300001,\"name\":\"FRASER RIVER\",\"today\":92,\"marker\":8,\"distanceKm\":9.0}," +
        "{\"sid\":300002,\"name\":\"NO ZONE\",\"today\":92,\"marker\":8,\"distanceKm\":9.5}]}";

    private static (ForecastService S, FakeForecastStore Fish, FakeTimeProvider Clock) MakeListAt(DateTimeOffset now)
    {
        // a day's chance = its day of the month, so the asserts show which day was asked for
        var fish = new FakeForecastStore { Stations = StoredList, ChanceAt = (_, at) => at.Day };
        var cache = new StationCache();
        StationInfo At(int sid, string? state, double lat, double lon) =>
            new(sid, "x", "x", "CA", state, lat, lon, 0, 2, "x", null, "", null, null, true, true, now.UtcDateTime, null);
        cache.Load([At(Waterloo, "ON", 43.47, -80.51), At(NewWestminster, "BC", 49.20, -122.91), At(NoZone, null, 49, -100)],
            now.UtcDateTime);
        var clock = new FakeTimeProvider(now);
        return (new ForecastService(fish, new FakeReadStore(), cache, clock), fish, clock);
    }

    private static string Chances(JsonNode doc) =>
        string.Join(' ', doc["stations"]!.AsArray().Select(s => $"{(int)s!["today"]!}/{(int)s["marker"]!}"));

    [Test]
    [Arguments("2026-12-31T02:39:00Z", "30/2 30/2 92/8")] // Wed 30, 21:39 in Ontario and 18:39 in British Columbia
    [Arguments("2026-12-31T05:30:00Z", "92/8 30/2 92/8")] // past midnight in Ontario, still Wed 30 in British Columbia
    [Arguments("2026-07-01T03:30:00Z", "30/2 30/2 92/8")] // daylight saving: 23:30 and 20:30 on June 30
    [Arguments("2026-07-01T06:30:00Z", "92/8 30/2 92/8")]
    [Arguments("2027-01-01T02:39:00Z", "31/2 31/2 92/8")] // the last evening of the year
    public async Task Stations_InTheEveningGiveTheStationsOwnDay(string utc, string expected)
    {
        (ForecastService s, FakeForecastStore fish, _) = MakeListAt(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture));

        JsonNode doc = await s.StationsAsync(Fish, "43.47", "-80.52", null, null, null, default);

        await Assert.That(Chances(doc)).IsEqualTo(expected);
        await Assert.That((string?)doc["stations"]![0]!["name"]).IsEqualTo("LAUREL CREEK");
        await Assert.That((int?)doc["total"]).IsEqualTo(3);
        await Assert.That(fish.Calls).IsEqualTo(2); // the list, and one question for all late stations
    }

    [Test]
    [Arguments("2026-12-30T08:00:00Z")] // 00:00 in British Columbia
    [Arguments("2026-12-30T23:59:59Z")]
    public async Task Stations_InTheDaytimeKeepTheStoredChance(string utc)
    {
        (ForecastService s, FakeForecastStore fish, _) = MakeListAt(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture));

        JsonNode doc = await s.StationsAsync(Fish, "43.47", "-80.52", null, null, null, default);

        await Assert.That(Chances(doc)).IsEqualTo("92/8 92/8 92/8");
        await Assert.That(fish.Calls).IsEqualTo(1);
    }

    [Test]
    public async Task Stations_ListAndStationScreenAgreeInTheEvening()
    {
        (ForecastService s, FakeForecastStore fish, _) = MakeListAt(new DateTimeOffset(2026, 12, 31, 2, 39, 0, TimeSpan.Zero));
        fish.ReasoningAt = ReasoningFrom;
        fish.Meta = "{\"sid\":12}";

        JsonNode list = await s.StationsAsync(Fish, "43.47", "-80.52", null, null, null, default);

        foreach (JsonNode? station in list["stations"]!.AsArray().Take(2))
        {
            JsonNode screen = await s.PlotAsync(((int)station!["sid"]!).ToString(), Fish, default);
            await Assert.That((int?)station["today"]).IsEqualTo((int?)screen["week"]![0]!["probability"]);
        }
    }

    [Test]
    public async Task Stations_WithoutAnAnswerForTheDayKeepTheStoredChance()
    {
        (ForecastService s, FakeForecastStore fish, _) = MakeListAt(new DateTimeOffset(2026, 12, 31, 2, 39, 0, TimeSpan.Zero));
        fish.ChanceAt = (sid, at) => sid == Waterloo ? null : at.Day;

        JsonNode doc = await s.StationsAsync(Fish, "43.47", "-80.52", null, null, null, default);

        await Assert.That(Chances(doc)).IsEqualTo("92/8 30/2 92/8");
    }

    [Test]
    public async Task Stations_CachedInTheEveningAreNotServedAfterAStationsMidnight()
    {
        (ForecastService s, _, FakeTimeProvider clock) = MakeListAt(new DateTimeOffset(2026, 12, 31, 4, 59, 0, TimeSpan.Zero));

        await Assert.That(Chances(await s.StationsAsync(Fish, "43.47", "-80.52", null, null, null, default))).IsEqualTo("30/2 30/2 92/8");
        clock.Advance(TimeSpan.FromMinutes(2));
        await Assert.That(Chances(await s.StationsAsync(Fish, "43.47", "-80.52", null, null, null, default))).IsEqualTo("92/8 30/2 92/8");
    }
}
