using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using EnvMap.Maps;
using Microsoft.AspNetCore.Mvc.Testing;
using TUnit.Core;
using static EnvMap.Tests.EnvMapApiTests;

namespace EnvMap.Tests;

/// <summary>The regulation-zone API (<c>/zones</c>) over a fake store: routes, input checks, status codes.</summary>
public class RegulationZoneApiTests
{
    private const string Url = "/api/v1/envmap/zones";
    private const string Square = """{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,46],[-80,45]]]}""";

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    [Test]
    public async Task List_PassesUpperCaseFilters()
    {
        var store = new FakeStore();
        store.Zones.Add(new RegulationZoneRow(1, "CA", "ON", 10, "FMZ 10", null, "2026-12-09T10:00:00Z", [-80, 45, -79, 46]));
        await using WebApplicationFactory<Program> factory = Factory(store);

        JsonElement body = await factory.CreateClient().GetFromJsonAsync<JsonElement>($"{Url}?country=ca&state=on");

        JsonElement first = body.GetProperty("data")[0];
        await Assert.That(store.LastZoneFilter).IsEqualTo(("CA", "ON"));
        await Assert.That(first.GetProperty("zone").GetInt32()).IsEqualTo(10);
        await Assert.That(first.GetProperty("bbox").GetArrayLength()).IsEqualTo(4);
    }

    [Test]
    [Arguments("?state=ON")]
    [Arguments("?country=CAN")]
    [Arguments("?country=CA&state=ON-1")]
    public async Task List_BadFilter_Is400(string query)
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().GetAsync(Url + query);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(store.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task Get_ReturnsTheFeature_UnknownIs404()
    {
        var store = new FakeStore { Zone = JsonDocument.Parse("""{"type":"Feature","id":4}""").RootElement };
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        JsonElement body = await client.GetFromJsonAsync<JsonElement>($"{Url}/4");
        store.Zone = null;
        HttpResponseMessage unknown = await client.GetAsync($"{Url}/5");

        await Assert.That(body.GetProperty("data").GetProperty("type").GetString()).IsEqualTo("Feature");
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Create_NormalisesTheShape_201()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        // An open ring with heights, inside a FeatureCollection of two features: one closed MultiPolygon without heights.
        HttpResponseMessage response = await factory.CreateClient().PostAsync(Url, Json("""
            {"country":"ca","state":" on ","zone":10,"name":" FMZ 10 ","source":"",
             "geometry":{"type":"FeatureCollection","features":[
               {"type":"Feature","properties":{},"geometry":{"type":"Polygon","coordinates":[[[-80,45,3],[-79,45,3],[-79,46,3]]]}},
               {"type":"Feature","properties":{},"geometry":{"type":"Polygon","coordinates":[[[-70,45],[-69,45],[-69,46],[-70,45]]]}}]}}
            """));
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();

        RegulationZoneRecord written = store.LastZoneInsert!;
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That(body.GetProperty("data").GetProperty("id").GetInt32()).IsEqualTo(31);
        await Assert.That(written.Country).IsEqualTo("CA");
        await Assert.That(written.State).IsEqualTo("ON");
        await Assert.That(written.Name).IsEqualTo("FMZ 10");
        await Assert.That(written.Source).IsNull();
        await Assert.That(written.GeometryJson).IsEqualTo(
            """{"type":"MultiPolygon","coordinates":[[[[-80,45],[-79,45],[-79,46],[-80,45]]],[[[-70,45],[-69,45],[-69,46],[-70,45]]]]}""");
    }

    [Test]
    public async Task Create_Duplicate_Is409_InvalidShape_Is400()
    {
        var store = new FakeStore { ZoneInsertResult = new RegulationZoneWriteResult(7, "duplicate") };
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();
        string body = $$"""{"country":"CA","state":"ON","zone":10,"geometry":{{Square}}}""";

        HttpResponseMessage duplicate = await client.PostAsync(Url, Json(body));
        store.ZoneInsertResult = new RegulationZoneWriteResult(null, "invalid_shape");
        HttpResponseMessage invalid = await client.PostAsync(Url, Json(body));

        await Assert.That(duplicate.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(await duplicate.Content.ReadAsStringAsync()).Contains("id 7");
        await Assert.That(invalid.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    [Arguments("""{"state":"ON","zone":1,"geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"country":"CA","zone":1,"geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"country":"CA","state":"ON","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"country":"CA","state":"ON","zone":0,"geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"country":"CA","state":"ON","zone":1}""")]
    [Arguments("""{"country":"CA","state":"ON","zone":1,"geometry":{"type":"Point","coordinates":[-80,45]}}""")]
    [Arguments("""{"country":"CA","state":"ON","zone":1,"geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-80,45]]]}}""")]
    [Arguments("""{"country":"CA","state":"ON","zone":1,"geometry":{"type":"Polygon","coordinates":[[[45,-80],[45,-79],[46,-200],[45,-80]]]}}""")]
    [Arguments("""{"country":"CA","state":"ON","zone":1,"geometry":"not json"}""")]
    [Arguments("""{"country":"CA","state":"ON","zone":1,"geometry":{"type":"Feature","geometry":null}}""")]
    public async Task Create_BadBody_Is400_AndNeverReachesTheStore(string json)
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PostAsync(Url, Json(json));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(store.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task Create_GeometryAsAString_IsAccepted()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);
        string body = JsonSerializer.Serialize(new { country = "US", state = "NY", zone = 3, geometry = Square });

        HttpResponseMessage response = await factory.CreateClient().PostAsync(Url, Json(body));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That(store.LastZoneInsert!.GeometryJson).StartsWith("""{"type":"Polygon""");
    }

    [Test]
    public async Task At_ReturnsEveryZoneAtThePoint_BothCountries()
    {
        var store = new FakeStore();
        store.ZonesAt.Add(new RegulationZoneRow(1, "CA", "ON", 6, "FMZ 6", null, null, null));
        store.ZonesAt.Add(new RegulationZoneRow(2, "US", "NY", 6, "Region 6", null, null, null));
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        JsonElement all = await client.GetFromJsonAsync<JsonElement>($"{Url}/at?lon=-77.5&lat=43.6");
        await client.GetAsync($"{Url}/at?lon=-77.5&lat=43.6&country=us&state=ny");

        await Assert.That(all.GetProperty("data").GetArrayLength()).IsEqualTo(2);
        await Assert.That(store.LastZonesAt).IsEqualTo(("US", "NY", -77.5, 43.6));
    }

    [Test]
    [Arguments("?lat=43")]
    [Arguments("?lon=-77")]
    [Arguments("?lon=-200&lat=43")]
    [Arguments("?lon=-77&lat=91")]
    [Arguments("?lon=-77&lat=43&state=NY")]
    public async Task At_BadPoint_Is400(string query)
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().GetAsync($"{Url}/at{query}");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(store.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task Create_ReportsOverlaps_AndLeavesThemOutWhenTheyCannotBeRead()
    {
        var store = new FakeStore { ZoneOverlaps = [new RegulationZoneOverlap(2, "US", "NY", 6, "Region 6")] };
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();
        string body = $$"""{"country":"CA","state":"ON","zone":6,"geometry":{{Square}}}""";

        HttpResponseMessage response = await client.PostAsync(Url, Json(body));
        JsonElement data = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        store.ZoneOverlapsDown = true;
        HttpResponseMessage down = await client.PostAsync(Url, Json(body));
        JsonElement downData = (await down.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That(data.GetProperty("overlaps")[0].GetProperty("country").GetString()).IsEqualTo("US");
        await Assert.That(down.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That(downData.TryGetProperty("overlaps", out _)).IsFalse();
    }

    [Test]
    public async Task Update_NullKeeps_BlankClears()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PatchAsync($"{Url}/8",
            Json("""{"name":"  ","zone":12}"""));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(store.LastZoneUpdate).IsEqualTo((8, new RegulationZoneRecord(null, null, 12, "", null, null)));
    }

    [Test]
    [Arguments("not_found", HttpStatusCode.NotFound)]
    [Arguments("duplicate", HttpStatusCode.Conflict)]
    [Arguments("invalid_shape", HttpStatusCode.BadRequest)]
    public async Task Update_Refusals(string status, HttpStatusCode expected)
    {
        var store = new FakeStore { ZoneUpdateStatus = status };
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PatchAsync($"{Url}/8", Json("""{"zone":2}"""));

        await Assert.That(response.StatusCode).IsEqualTo(expected);
    }

    [Test]
    public async Task Update_EmptyBody_Is400()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PatchAsync($"{Url}/8", Json("{}"));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(store.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task Delete_Found200_Unknown404()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage deleted = await client.DeleteAsync($"{Url}/9");
        store.ZoneDeleteFound = false;
        HttpResponseMessage unknown = await client.DeleteAsync($"{Url}/9");

        await Assert.That(deleted.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(store.LastZoneDelete).IsEqualTo(9);
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }
}
