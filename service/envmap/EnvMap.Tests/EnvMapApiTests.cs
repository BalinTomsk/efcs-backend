using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EnvMap.Maps;
using EnvMap.Web.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TUnit.Core;

namespace EnvMap.Tests;

/// <summary>The envmap API over a fake store: routes, input checks, LakeMap rules, status codes.</summary>
public class EnvMapApiTests
{
    private const string Lake = "a55caadf-2892-e811-9104-00155d007b12";

    [Test]
    public async Task LakeShapes_LowerCasesTheId_AndAnEmptyLakeIsAnEmptyCollection()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        JsonElement body = await factory.CreateClient()
            .GetFromJsonAsync<JsonElement>($"/api/v1/envmap/lake/{Lake.ToUpperInvariant()}/shapes?detail=3000");

        await Assert.That(store.LastShapes).IsEqualTo((Lake, (int?)3000));
        JsonElement data = body.GetProperty("data");
        await Assert.That(data.GetProperty("type").GetString()).IsEqualTo("FeatureCollection");
        await Assert.That(data.GetProperty("features").GetArrayLength()).IsEqualTo(0);
    }

    [Test]
    public async Task LakeDepth_PassesDetailAndLimit_AndALakeWithoutAnOutlineIsAnEmptyCollection()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        JsonElement body = await factory.CreateClient()
            .GetFromJsonAsync<JsonElement>($"/api/v1/envmap/lake/{Lake.ToUpperInvariant()}/depth?detail=3000&limit=300");

        await Assert.That(store.LastDepth).IsEqualTo((Lake, (int?)3000, (int?)300));
        JsonElement data = body.GetProperty("data");
        await Assert.That(data.GetProperty("type").GetString()).IsEqualTo("FeatureCollection");
        await Assert.That(data.GetProperty("features").GetArrayLength()).IsEqualTo(0);
    }

    [Test]
    [Arguments("/api/v1/envmap/lake/not-a-guid/shapes")]
    [Arguments("/api/v1/envmap/lake/not-a-guid/depth")]
    [Arguments("/api/v1/envmap/lake/" + Lake + "/depth?detail=0")]
    [Arguments("/api/v1/envmap/lake/" + Lake + "/depth?limit=2001")]
    [Arguments("/api/v1/envmap/lake/00000000-0000-0000-0000-000000000000/barriers")]
    [Arguments("/api/v1/envmap/lake/" + Lake + "/shapes?detail=0")]
    [Arguments("/api/v1/envmap/shapes?west=-80&south=43&east=-79&north=44")]
    [Arguments("/api/v1/envmap/shapes?west=-80&south=43&east=-74&north=44&zoom=10")]
    [Arguments("/api/v1/envmap/shapes?west=-79&south=43&east=-80&north=44&zoom=10")]
    [Arguments("/api/v1/envmap/barriers?west=-80&south=86&east=-79&north=87")]
    [Arguments("/api/v1/envmap/barriers?west=-80&south=43&east=-79&north=44&limit=2001")]
    public async Task BadInput_Is400_AndNeverReachesTheStore(string url)
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().GetAsync(url);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(body.GetProperty("error").GetProperty("code").GetString()).IsEqualTo("invalid_request");
        await Assert.That(store.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task ShapesBox_PassesTheBoxZoomAndLimit()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient()
            .GetAsync("/api/v1/envmap/shapes?west=-80&south=43&east=-79&north=44&zoom=12&limit=100");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(store.LastBox).IsEqualTo((new MapBox(-80, 43, -79, 44), 12, (int?)100));
    }

    [Test]
    public async Task MapList_AddsTypeAndKindNames_AndHasFile()
    {
        var store = new FakeStore();
        store.Rows.Add(new LakeMapRow(7, 8, 2, "MNR", "me", "", "chart.pdf", null, null, null, null, "2026-12-01T10:00:00Z"));
        store.Rows.Add(new LakeMapRow(9, 0, 4, "", "", "https://x.example/map", null, null, null, null, null, null));
        await using WebApplicationFactory<Program> factory = Factory(store);

        JsonElement body = await factory.CreateClient().GetFromJsonAsync<JsonElement>($"/api/v1/envmap/lake/{Lake}/maps");

        JsonElement first = body.GetProperty("data")[0];
        JsonElement second = body.GetProperty("data")[1];
        await Assert.That(first.GetProperty("typeName").GetString()).IsEqualTo("PDF");
        await Assert.That(first.GetProperty("kindName").GetString()).IsEqualTo("Document");
        await Assert.That(first.GetProperty("hasFile").GetBoolean()).IsTrue();
        await Assert.That(second.GetProperty("typeName").GetString()).IsEqualTo("Link");
        await Assert.That(second.GetProperty("hasFile").GetBoolean()).IsFalse();
    }

    [Test]
    public async Task MapFile_PdfIsInline_KmlIsADownload_LinkIs404()
    {
        var store = new FakeStore { File = [1, 2, 3] };
        store.Rows.Add(new LakeMapRow(1, 8, 2, "", "", "", "chart.pdf", null, null, null, null, null));
        store.Rows.Add(new LakeMapRow(2, 20, 1, "", "", "", "route.kml", null, null, null, null, null));
        store.Rows.Add(new LakeMapRow(3, 0, 4, "", "", "https://x.example", null, null, null, null, null, null));
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage pdf = await client.GetAsync($"/api/v1/envmap/lake/{Lake}/maps/1/file");
        HttpResponseMessage kml = await client.GetAsync($"/api/v1/envmap/lake/{Lake}/maps/2/file");
        store.File = null;
        HttpResponseMessage link = await client.GetAsync($"/api/v1/envmap/lake/{Lake}/maps/3/file");
        HttpResponseMessage unknown = await client.GetAsync($"/api/v1/envmap/lake/{Lake}/maps/99/file");

        await Assert.That(pdf.Content.Headers.ContentType!.MediaType).IsEqualTo("application/pdf");
        await Assert.That(pdf.Content.Headers.ContentDisposition).IsNull();
        await Assert.That(kml.Content.Headers.ContentType!.MediaType).IsEqualTo("application/vnd.google-earth.kml+xml");
        await Assert.That(kml.Content.Headers.ContentDisposition!.FileName!.Trim('"')).IsEqualTo("route.kml");
        await Assert.That(link.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task MapFile_LargeFile_IsReadAndSentInParts()
    {
        byte[] file = new byte[2 * EnvMapController.FilePartBytes + 3];
        new Random(7).NextBytes(file);
        var store = new FakeStore { File = file };
        store.Rows.Add(new LakeMapRow(4, 2, 1, "", "", "", "big.jpg", null, null, null, null, null));
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync($"/api/v1/envmap/lake/{Lake}/maps/4/file");
        byte[] body = await response.Content.ReadAsByteArrayAsync();

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("image/jpeg");
        await Assert.That(response.Content.Headers.ContentLength).IsEqualTo(file.Length);
        await Assert.That(body.SequenceEqual(file)).IsTrue();
        await Assert.That(store.PartReads).IsEquivalentTo(new List<(long, int)>
        {
            (0, EnvMapController.FilePartBytes),
            (EnvMapController.FilePartBytes, EnvMapController.FilePartBytes),
            (2L * EnvMapController.FilePartBytes, 3),
        });
    }

    [Test]
    public async Task CreateFile_TypeFromExtension_LinkKindBecomesImage_201()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PostAsJsonAsync($"/api/v1/envmap/lake/{Lake}/maps",
            new { kind = 4, label = "Lake.PNG", source = " MNR ", data = Convert.ToBase64String([9, 9, 9]) });
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That(body.GetProperty("data").GetProperty("status").GetString()).IsEqualTo("created");
        LakeMapRecord written = store.LastInsert!;
        await Assert.That(written.Type).IsEqualTo(2);
        await Assert.That(written.Kind).IsEqualTo(MapFileTypes.KindImage);
        await Assert.That(written.Source).IsEqualTo("MNR");
        await Assert.That(written.File!.Length).IsEqualTo(3);
    }

    [Test]
    public async Task CreateLink_IsType0Kind4_AnExistingOneIs200()
    {
        var store = new FakeStore { InsertStatus = "existing" };
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PostAsJsonAsync($"/api/v1/envmap/lake/{Lake}/maps",
            new { kind = 1, link = "https://maps.example/lake" });

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(store.LastInsert!.Type).IsEqualTo(MapFileTypes.LinkType);
        await Assert.That(store.LastInsert!.Kind).IsEqualTo(MapFileTypes.KindLink);
        await Assert.That(store.LastInsert!.File).IsNull();
    }

    [Test]
    [Arguments("""{"label":"virus.exe","data":"AAEC"}""")]
    [Arguments("""{"label":"a.png","data":"not base64!"}""")]
    [Arguments("""{"kind":3,"link":"https://x.example"}""")]
    [Arguments("""{"link":"javascript:alert(1)"}""")]
    [Arguments("""{"source":"no file and no link"}""")]
    [Arguments("""{"link":"https://x.example","lat":91}""")]
    public async Task CreateBadBody_Is400(string json)
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PostAsync($"/api/v1/envmap/lake/{Lake}/maps",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(store.LastInsert).IsNull();
    }

    [Test]
    public async Task CreateTooLargeFile_Is400()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store, b => b.UseSetting("EnvMap:MaxFileBytes", "4"));

        HttpResponseMessage response = await factory.CreateClient().PostAsJsonAsync($"/api/v1/envmap/lake/{Lake}/maps",
            new { label = "a.png", data = Convert.ToBase64String(new byte[5]) });

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task UpdateFileWithoutData_KeepsTheFile_DuplicateIs409_UnknownIs404()
    {
        var store = new FakeStore();
        store.Rows.Add(new LakeMapRow(5, 1, 8, "", "", "", "old.jpg", null, null, null, null, null));
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage ok = await client.PutAsJsonAsync($"/api/v1/envmap/lake/{Lake}/maps/5",
            new { kind = 1, label = "new.jpg", source = "MNR" });
        LakeMapRecord written = store.LastUpdate!;
        store.UpdateStatus = "duplicate";
        HttpResponseMessage duplicate = await client.PutAsJsonAsync($"/api/v1/envmap/lake/{Lake}/maps/5",
            new { label = "new.jpg" });
        HttpResponseMessage unknown = await client.PutAsJsonAsync($"/api/v1/envmap/lake/{Lake}/maps/6",
            new { label = "new.jpg" });

        await Assert.That(ok.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(written.File).IsNull();
        await Assert.That(written.Type).IsEqualTo(1);
        await Assert.That(written.Kind).IsEqualTo(MapFileTypes.KindMap);
        await Assert.That(duplicate.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Delete_FoundIs200_UnknownIs404()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage ok = await client.DeleteAsync($"/api/v1/envmap/lake/{Lake}/maps/5");
        store.DeleteFound = false;
        HttpResponseMessage missing = await client.DeleteAsync($"/api/v1/envmap/lake/{Lake}/maps/5");

        await Assert.That(ok.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(store.LastDelete).IsEqualTo((Lake, 5));
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task DatabaseDown_Is503WithRetryAfter()
    {
        var store = new FakeStore { Down = true };
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().GetAsync($"/api/v1/envmap/lake/{Lake}/barriers");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
        await Assert.That(response.Headers.RetryAfter).IsNotNull();
    }

    [Test]
    public async Task Unconfigured_Is503_HealthIsUp_ManagementPathsAre404OnThePublicPort()
    {
        await using var factory = new WebApplicationFactory<Program>();
        HttpClient client = factory.CreateClient();

        HttpResponseMessage maps = await client.GetAsync($"/api/v1/envmap/lake/{Lake}/maps");
        HttpResponseMessage health = await client.GetAsync("/health");
        HttpResponseMessage metrics = await client.GetAsync("/metrics");

        await Assert.That(maps.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
        await Assert.That(health.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(metrics.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    internal static WebApplicationFactory<Program> Factory(FakeStore store,
        Action<Microsoft.AspNetCore.Hosting.IWebHostBuilder>? configure = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            configure?.Invoke(b);
            b.ConfigureTestServices(services => services.AddSingleton<IEnvmapStore>(store));
        });

    internal sealed class FakeStore : IEnvmapStore
    {
        public int Calls;
        public bool Down;
        public byte[]? File;
        public string InsertStatus = "created";
        public string UpdateStatus = "updated";
        public bool DeleteFound = true;
        public readonly List<LakeMapRow> Rows = [];
        public (string, int?)? LastShapes;
        public (MapBox, int, int?)? LastBox;
        public LakeMapRecord? LastInsert;
        public LakeMapRecord? LastUpdate;
        public (string, int)? LastDelete;
        public readonly List<LakeDocumentRow> Documents = [];
        public byte[]? DocumentFile;
        public string DocumentInsertStatus = "created";
        public LakeDocumentRecord? LastDocumentInsert;
        public (string, int)? LastDocumentDelete;
        public bool DocumentDeleteFound = true;
        public readonly List<RegulationZoneRow> Zones = [];
        public (string?, string?)? LastZoneFilter;
        public JsonElement? Zone;
        public RegulationZoneWriteResult ZoneInsertResult = new(31, "created");
        public string ZoneUpdateStatus = "updated";
        public bool ZoneDeleteFound = true;
        public RegulationZoneRecord? LastZoneInsert;
        public (int, RegulationZoneRecord)? LastZoneUpdate;
        public int? LastZoneDelete;
        public readonly List<RegulationZoneRow> ZonesAt = [];
        public (string?, string?, double, double)? LastZonesAt;
        public IReadOnlyList<RegulationZoneOverlap>? ZoneOverlaps = [];
        public bool ZoneOverlapsDown;
        public readonly List<MapZoneRow> MapZones = [];
        public MapZoneFilter? LastMapZoneFilter;
        public JsonElement? MapZone;
        public MapZoneWriteResult MapZoneInsertResult = new(41, "created");
        public string MapZoneUpdateStatus = "updated";
        public bool MapZoneDeleteFound = true;
        public MapZoneRecord? LastMapZoneInsert;
        public (int, MapZoneRecord)? LastMapZoneUpdate;
        public int? LastMapZoneDelete;
        public (string?, string?, double, double)? LastMapZonesAt;

        private static readonly JsonElement Collection =
            JsonDocument.Parse("""{"type":"FeatureCollection","features":[]}""").RootElement;

        private void Hit()
        {
            Calls++;
            if (Down)
            {
                throw new EnvmapStoreUnavailableException("down");
            }
        }

        public (string, int?, int?) LastDepth { get; private set; }

        public Task<JsonElement?> LakeDepthAsync(string lakeId, int? detail, int? limit, CancellationToken ct)
        {
            Calls++;
            LastDepth = (lakeId, detail, limit);
            return Task.FromResult<JsonElement?>(null);
        }

        public Task<JsonElement?> LakeShapesAsync(string lakeId, int? detail, CancellationToken ct)
        {
            Hit();
            LastShapes = (lakeId, detail);
            return Task.FromResult<JsonElement?>(null);
        }

        public Task<JsonElement> ShapesInBoxAsync(MapBox box, int zoom, int? limit, CancellationToken ct)
        {
            Hit();
            LastBox = (box, zoom, limit);
            return Task.FromResult(Collection);
        }

        public Task<JsonElement> LakeBarriersAsync(string lakeId, CancellationToken ct)
        {
            Hit();
            return Task.FromResult(JsonDocument.Parse("""{"waterfalls":[],"dams":[]}""").RootElement);
        }

        public Task<JsonElement> BarriersInBoxAsync(MapBox box, int? limit, CancellationToken ct)
        {
            Hit();
            return Task.FromResult(Collection);
        }

        public Task<IReadOnlyList<LakeMapRow>> ListMapsAsync(string lakeId, CancellationToken ct)
        {
            Hit();
            return Task.FromResult<IReadOnlyList<LakeMapRow>>(Rows);
        }

        public readonly List<(long Offset, int Length)> PartReads = [];

        public Task<long?> MapFileSizeAsync(string lakeId, int mapId, CancellationToken ct)
        {
            Hit();
            return Task.FromResult<long?>(File?.Length);
        }

        public Task<byte[]?> MapFilePartAsync(string lakeId, int mapId, long offset, int length, CancellationToken ct)
        {
            Hit();
            PartReads.Add((offset, length));
            return Task.FromResult(File?.Skip((int)offset).Take(length).ToArray());
        }

        public Task<LakeMapWriteResult> InsertMapAsync(string lakeId, LakeMapRecord record, CancellationToken ct)
        {
            Hit();
            LastInsert = record;
            return Task.FromResult(new LakeMapWriteResult(11, InsertStatus));
        }

        public Task<string> UpdateMapAsync(string lakeId, int mapId, LakeMapRecord record, CancellationToken ct)
        {
            Hit();
            LastUpdate = record;
            return Task.FromResult(UpdateStatus);
        }

        public Task<bool> DeleteMapAsync(string lakeId, int mapId, CancellationToken ct)
        {
            Hit();
            LastDelete = (lakeId, mapId);
            return Task.FromResult(DeleteFound);
        }

        public Task<IReadOnlyList<LakeDocumentRow>> ListDocumentsAsync(string lakeId, CancellationToken ct)
        {
            Hit();
            return Task.FromResult<IReadOnlyList<LakeDocumentRow>>(Documents);
        }

        public Task<byte[]?> DocumentFilePartAsync(string lakeId, int documentId, long offset, int length,
            CancellationToken ct)
        {
            Hit();
            PartReads.Add((offset, length));
            return Task.FromResult(DocumentFile?.Skip((int)offset).Take(length).ToArray());
        }

        public Task<LakeDocumentWriteResult> InsertDocumentAsync(string lakeId, LakeDocumentRecord record,
            CancellationToken ct)
        {
            Hit();
            LastDocumentInsert = record;
            return Task.FromResult(new LakeDocumentWriteResult(21, DocumentInsertStatus));
        }

        public Task<bool> DeleteDocumentAsync(string lakeId, int documentId, CancellationToken ct)
        {
            Hit();
            LastDocumentDelete = (lakeId, documentId);
            return Task.FromResult(DocumentDeleteFound);
        }

        public Task<IReadOnlyList<RegulationZoneRow>> ListRegulationZonesAsync(string? country, string? state,
            CancellationToken ct)
        {
            Hit();
            LastZoneFilter = (country, state);
            return Task.FromResult<IReadOnlyList<RegulationZoneRow>>(Zones);
        }

        public Task<JsonElement?> RegulationZoneAsync(int zoneId, CancellationToken ct)
        {
            Hit();
            return Task.FromResult(Zone);
        }

        public Task<IReadOnlyList<RegulationZoneRow>> RegulationZonesAtAsync(string? country, string? state, double lon,
            double lat, CancellationToken ct)
        {
            Hit();
            LastZonesAt = (country, state, lon, lat);
            return Task.FromResult<IReadOnlyList<RegulationZoneRow>>(ZonesAt);
        }

        public Task<IReadOnlyList<RegulationZoneOverlap>?> RegulationZoneOverlapsAsync(int zoneId, CancellationToken ct)
        {
            Hit();
            return ZoneOverlapsDown
                ? throw new EnvmapStoreUnavailableException("down")
                : Task.FromResult(ZoneOverlaps);
        }

        public Task<RegulationZoneWriteResult> InsertRegulationZoneAsync(RegulationZoneRecord record, CancellationToken ct)
        {
            Hit();
            LastZoneInsert = record;
            return Task.FromResult(ZoneInsertResult);
        }

        public Task<string> UpdateRegulationZoneAsync(int zoneId, RegulationZoneRecord record, CancellationToken ct)
        {
            Hit();
            LastZoneUpdate = (zoneId, record);
            return Task.FromResult(ZoneUpdateStatus);
        }

        public Task<bool> DeleteRegulationZoneAsync(int zoneId, CancellationToken ct)
        {
            Hit();
            LastZoneDelete = zoneId;
            return Task.FromResult(ZoneDeleteFound);
        }

        public Task<IReadOnlyList<MapZoneRow>> ListMapZonesAsync(MapZoneFilter filter, CancellationToken ct)
        {
            Hit();
            LastMapZoneFilter = filter;
            return Task.FromResult<IReadOnlyList<MapZoneRow>>(MapZones);
        }

        public Task<JsonElement?> MapZoneAsync(int zoneId, CancellationToken ct)
        {
            Hit();
            return Task.FromResult(MapZone);
        }

        public Task<IReadOnlyList<MapZoneRow>> MapZonesAtAsync(string? country, string? level, double lon, double lat,
            CancellationToken ct)
        {
            Hit();
            LastMapZonesAt = (country, level, lon, lat);
            return Task.FromResult<IReadOnlyList<MapZoneRow>>(MapZones);
        }

        public Task<MapZoneWriteResult> InsertMapZoneAsync(MapZoneRecord record, CancellationToken ct)
        {
            Hit();
            LastMapZoneInsert = record;
            return Task.FromResult(MapZoneInsertResult);
        }

        public Task<string> UpdateMapZoneAsync(int zoneId, MapZoneRecord record, CancellationToken ct)
        {
            Hit();
            LastMapZoneUpdate = (zoneId, record);
            return Task.FromResult(MapZoneUpdateStatus);
        }

        public Task<bool> DeleteMapZoneAsync(int zoneId, CancellationToken ct)
        {
            Hit();
            LastMapZoneDelete = zoneId;
            return Task.FromResult(MapZoneDeleteFound);
        }

        public Task PingAsync(CancellationToken ct)
        {
            Hit();
            return Task.CompletedTask;
        }
    }
}
