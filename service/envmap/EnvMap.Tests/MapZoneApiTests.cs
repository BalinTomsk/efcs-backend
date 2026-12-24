using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using EnvMap.Maps;
using Microsoft.AspNetCore.Mvc.Testing;
using TUnit.Core;
using static EnvMap.Tests.EnvMapApiTests;

namespace EnvMap.Tests;

/// <summary>The map-zone API (<c>/map-zones</c>: country / state / county / municipality areas) over a fake store:
/// routes, input checks, status codes.</summary>
public class MapZoneApiTests
{
    private const string Url = "/api/v1/envmap/map-zones";
    private const string Square = """{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,46],[-80,45]]]}""";

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    [Test]
    public async Task List_PassesNormalisedFilters()
    {
        var store = new FakeStore();
        store.MapZones.Add(new MapZoneRow(1, "county", "US", "AL", null, "Bibb", null, "01007", "Bibb County", null,
            "2026-12-09T10:00:00Z", [-87.5, 32.8, -86.9, 33.2]));
        await using WebApplicationFactory<Program> factory = Factory(store);

        JsonElement body = await factory.CreateClient().GetFromJsonAsync<JsonElement>(
            $"{Url}?country=us&state=al&level=County&county=%20Bibb%20&q=bi&limit=20");

        JsonElement first = body.GetProperty("data")[0];
        await Assert.That(store.LastMapZoneFilter).IsEqualTo(new MapZoneFilter("US", "AL", "county", "Bibb", "bi", 20));
        await Assert.That(first.GetProperty("level").GetString()).IsEqualTo("county");
        await Assert.That(first.GetProperty("code").GetString()).IsEqualTo("01007");
        await Assert.That(first.GetProperty("bbox").GetArrayLength()).IsEqualTo(4);
    }

    [Test]
    [Arguments("?state=ON")]
    [Arguments("?country=CA&county=Muskoka")]
    [Arguments("?country=CAN")]
    [Arguments("?level=parish")]
    [Arguments("?limit=0")]
    [Arguments("?limit=5001")]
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
        var store = new FakeStore { MapZone = JsonDocument.Parse("""{"type":"Feature","id":4}""").RootElement };
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        JsonElement body = await client.GetFromJsonAsync<JsonElement>($"{Url}/4");
        store.MapZone = null;
        HttpResponseMessage unknown = await client.GetAsync($"{Url}/5");

        await Assert.That(body.GetProperty("data").GetProperty("type").GetString()).IsEqualTo("Feature");
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Create_Municipality_201()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PostAsync(Url, Json($$"""
            {"level":"Municipality","country":"ca","state":" on ","county":"Muskoka","municipality":" Bracebridge ",
             "code":"3544053","name":"","geometry":{{Square}}}
            """));
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();

        MapZoneRecord written = store.LastMapZoneInsert!;
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That(body.GetProperty("data").GetProperty("id").GetInt32()).IsEqualTo(41);
        await Assert.That(written).IsEqualTo(new MapZoneRecord("municipality", "CA", "ON", null, "Muskoka", "Bracebridge",
            "3544053", null, null, """{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,46],[-80,45]]]}"""));
    }

    [Test]
    public async Task Create_Duplicate_Is409_InvalidShape_Is400_InvalidLevel_Is400()
    {
        var store = new FakeStore { MapZoneInsertResult = new MapZoneWriteResult(7, "duplicate") };
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();
        string body = $$"""{"level":"state","country":"US","state":"AL","geometry":{{Square}}}""";

        HttpResponseMessage duplicate = await client.PostAsync(Url, Json(body));
        store.MapZoneInsertResult = new MapZoneWriteResult(null, "invalid_shape");
        HttpResponseMessage invalid = await client.PostAsync(Url, Json(body));
        store.MapZoneInsertResult = new MapZoneWriteResult(null, "invalid_level");
        HttpResponseMessage level = await client.PostAsync(Url, Json(body));

        await Assert.That(duplicate.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(await duplicate.Content.ReadAsStringAsync()).Contains("id 7");
        await Assert.That(invalid.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(level.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    [Arguments("""{"country":"US","state":"AL","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"region","country":"US","state":"AL","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"state","state":"AL","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"country","country":"US","state":"AL","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"state","country":"US","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"county","country":"US","state":"AL","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"county","country":"US","state":"AL","county":"Bibb","municipality":"Centreville","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"municipality","country":"US","state":"AL","county":"Bibb","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"region","country":"US","state":"AL","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"county","country":"US","state":"AL","region":"North","county":"Bibb","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"region","country":"US","state":"AL","region":"North","county":"Bibb","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    [Arguments("""{"level":"state","country":"US","state":"AL"}""")]
    [Arguments("""{"level":"state","country":"US","state":"AL","geometry":{"type":"Point","coordinates":[-80,45]}}""")]
    [Arguments("""{"level":"state","country":"US","state":"AL","code":"012345678901234567890","geometry":{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,45]]]}}""")]
    public async Task Create_BadBody_Is400_AndNeverReachesTheStore(string json)
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PostAsync(Url, Json(json));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(store.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task At_ReturnsEveryLevel()
    {
        var store = new FakeStore();
        store.MapZones.Add(new MapZoneRow(1, "state", "US", "AL", null, null, null, null, "Alabama", null, null, null));
        store.MapZones.Add(new MapZoneRow(2, "county", "US", "AL", null, "Bibb", null, null, null, null, null, null));
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        JsonElement all = await client.GetFromJsonAsync<JsonElement>($"{Url}/at?lon=-87.15&lat=32.95");
        await client.GetAsync($"{Url}/at?lon=-87.15&lat=32.95&country=us&level=County");

        await Assert.That(all.GetProperty("data").GetArrayLength()).IsEqualTo(2);
        await Assert.That(store.LastMapZonesAt).IsEqualTo(("US", "county", -87.15, 32.95));
    }

    [Test]
    [Arguments("?lat=43")]
    [Arguments("?lon=-200&lat=43")]
    [Arguments("?lon=-77&lat=91")]
    [Arguments("?lon=-77&lat=43&level=town")]
    public async Task At_BadPoint_Is400(string query)
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().GetAsync($"{Url}/at{query}");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(store.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task Update_NullKeeps_BlankClears()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PatchAsync($"{Url}/9",
            Json("""{"level":"county","municipality":"","name":" Bibb County "}"""));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(store.LastMapZoneUpdate).IsEqualTo((9, new MapZoneRecord("county", null, null, null, null, "",
            null, "Bibb County", null, null)));
    }

    [Test]
    [Arguments("not_found", HttpStatusCode.NotFound)]
    [Arguments("duplicate", HttpStatusCode.Conflict)]
    [Arguments("invalid_level", HttpStatusCode.BadRequest)]
    [Arguments("invalid_shape", HttpStatusCode.BadRequest)]
    public async Task Update_StatusMapsToHttp(string status, HttpStatusCode expected)
    {
        var store = new FakeStore { MapZoneUpdateStatus = status };
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PatchAsync($"{Url}/9", Json("""{"name":"x"}"""));

        await Assert.That(response.StatusCode).IsEqualTo(expected);
    }

    [Test]
    [Arguments("{}")]
    [Arguments("""{"level":"town"}""")]
    public async Task Update_EmptyOrBad_Is400(string json)
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PatchAsync($"{Url}/9", Json(json));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(store.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task Delete_Once_ThenNotFound()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage first = await client.DeleteAsync($"{Url}/9");
        store.MapZoneDeleteFound = false;
        HttpResponseMessage second = await client.DeleteAsync($"{Url}/9");

        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(store.LastMapZoneDelete).IsEqualTo(9);
        await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Create_Region_201()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PostAsync(Url, Json($$"""
            {"level":"REGION","country":"CA","state":"QC","region":" Laurentides ","code":"15","geometry":{{Square}}}
            """));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That(store.LastMapZoneInsert!.Level).IsEqualTo("region");
        await Assert.That(store.LastMapZoneInsert.Region).IsEqualTo("Laurentides");
        await Assert.That(store.LastMapZoneInsert.County).IsNull();
    }
}
