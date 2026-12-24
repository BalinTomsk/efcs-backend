using System.Text.Json;
using EnvMap.Configuration;
using EnvMap.Maps;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Core;

namespace EnvMap.Tests;

/// <summary>
/// <see cref="MySqlEnvmapStore"/> against a real MySQL with the envmap schema (a fake store never parses SQL). Runs only
/// when <c>ENVMAP_TEST_MYSQL</c> holds a JDBC URL or connection string with credentials, e.g. the local mysql-local:
/// <c>Server=127.0.0.1;Port=3306;Database=envmap;User ID=root;Password=…</c>. Every row it writes is deleted again, on a
/// water body id that exists nowhere else. Note: local envmap replicates to the droplet, so these writes pass through
/// production for a moment.
/// </summary>
public class MySqlEngineTests
{
    private const string TestLake = "fe000000-0000-4000-8000-00000000e2e2";

    private static MySqlEnvmapStore? Store()
    {
        string? url = Environment.GetEnvironmentVariable("ENVMAP_TEST_MYSQL");
        return string.IsNullOrWhiteSpace(url)
            ? null
            : new MySqlEnvmapStore(MySqlUrl.Build(url, null, null), new EnvmapDbGuard(NullLogger<EnvmapDbGuard>.Instance));
    }

    [Test]
    public async Task Reads_ParseEveryFunction()
    {
        MySqlEnvmapStore? store = Store();
        if (store is null)
        {
            return;
        }
        await store.PingAsync(default);
        var box = new MapBox(-80, 43, -79, 44);

        var shapes = await store.ShapesInBoxAsync(box, 10, 5, default);
        var barriers = await store.BarriersInBoxAsync(box, 5, default);
        var lakeBarriers = await store.LakeBarriersAsync(TestLake, default);
        var lakeShapes = await store.LakeShapesAsync(TestLake, 100, default);
        var lakeDepth = await store.LakeDepthAsync(TestLake, 3000, 300, default);

        await Assert.That(shapes.GetProperty("type").GetString()).IsEqualTo("FeatureCollection");
        await Assert.That(barriers.GetProperty("type").GetString()).IsEqualTo("FeatureCollection");
        await Assert.That(lakeBarriers.GetProperty("dams").GetArrayLength()).IsEqualTo(0);
        await Assert.That(lakeShapes).IsNull();
        await Assert.That(lakeDepth).IsNull();
    }

    [Test]
    public async Task Crud_RoundTripsThroughTheProcedures()
    {
        MySqlEnvmapStore? store = Store();
        if (store is null)
        {
            return;
        }
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        var record = new LakeMapRecord(png, 2, 1, "test", "envmap", "", "test.png", "bay", 45.5, -79.5, null, null);

        LakeMapWriteResult created = await store.InsertMapAsync(TestLake, record, default);
        try
        {
            LakeMapWriteResult again = await store.InsertMapAsync(TestLake, record, default);
            IReadOnlyList<LakeMapRow> rows = await store.ListMapsAsync(TestLake, default);
            long? size = await store.MapFileSizeAsync(TestLake, created.Id, default);
            byte[]? bytes = await store.MapFilePartAsync(TestLake, created.Id, 0, 100, default);
            byte[]? tail = await store.MapFilePartAsync(TestLake, created.Id, 5, 100, default);
            byte[]? pastEnd = await store.MapFilePartAsync(TestLake, created.Id, 7, 100, default);
            long? otherLake = await store.MapFileSizeAsync("fe000000-0000-4000-8000-00000000e2e3", created.Id, default);
            string updated = await store.UpdateMapAsync(TestLake, created.Id,
                record with { File = null, Source = "changed" }, default);
            string source = (await store.ListMapsAsync(TestLake, default)).Single().Source!;
            byte[]? kept = await store.MapFilePartAsync(TestLake, created.Id, 0, 100, default);

            await Assert.That(created.Status).IsEqualTo("created");
            await Assert.That(again).IsEqualTo(new LakeMapWriteResult(created.Id, "existing"));
            await Assert.That(rows.Single().Label).IsEqualTo("test.png");
            await Assert.That(size).IsEqualTo(png.Length);
            await Assert.That(bytes).IsEquivalentTo(png);
            await Assert.That(tail).IsEquivalentTo(new byte[] { 2, 3 });
            await Assert.That(pastEnd!.Length).IsEqualTo(0);
            await Assert.That(otherLake).IsNull();
            await Assert.That(updated).IsEqualTo("updated");
            await Assert.That(source).IsEqualTo("changed");
            await Assert.That(kept).IsEquivalentTo(png);
        }
        finally
        {
            bool deleted = await store.DeleteMapAsync(TestLake, created.Id, default);
            bool twice = await store.DeleteMapAsync(TestLake, created.Id, default);
            await Assert.That(deleted).IsTrue();
            await Assert.That(twice).IsFalse();
        }
    }

    [Test]
    public async Task Documents_RoundTripThroughTheProcedures()
    {
        MySqlEnvmapStore? store = Store();
        if (store is null)
        {
            return;
        }
        byte[] pdf = "%PDF-1.7 envmap test"u8.ToArray();
        var record = new LakeDocumentRecord(pdf, "test.pdf", "Test", "envmap", null, null);

        LakeDocumentWriteResult created = await store.InsertDocumentAsync(TestLake, record, default);
        try
        {
            LakeDocumentWriteResult again = await store.InsertDocumentAsync(TestLake, record with { Name = "x.pdf" }, default);
            LakeDocumentRow row = (await store.ListDocumentsAsync(TestLake, default)).Single();
            byte[]? bytes = await store.DocumentFilePartAsync(TestLake, created.Id, 0, 100, default);
            byte[]? tail = await store.DocumentFilePartAsync(TestLake, created.Id, 16, 100, default);
            byte[]? otherLake = await store.DocumentFilePartAsync("fe000000-0000-4000-8000-00000000e2e3", created.Id, 0,
                100, default);

            await Assert.That(created.Status).IsEqualTo("created");
            await Assert.That(again).IsEqualTo(new LakeDocumentWriteResult(created.Id, "existing"));
            await Assert.That(row.Name).IsEqualTo("test.pdf");
            await Assert.That(row.Title).IsEqualTo("Test");
            await Assert.That(row.Author).IsNull();
            await Assert.That(row.Size).IsEqualTo(pdf.Length);
            await Assert.That(bytes).IsEquivalentTo(pdf);
            await Assert.That(tail).IsEquivalentTo("test"u8.ToArray());
            await Assert.That(otherLake).IsNull();
        }
        finally
        {
            bool deleted = await store.DeleteDocumentAsync(TestLake, created.Id, default);
            bool twice = await store.DeleteDocumentAsync(TestLake, created.Id, default);
            await Assert.That(deleted).IsTrue();
            await Assert.That(twice).IsFalse();
        }
    }

    [Test]
    public async Task RegulationZones_RoundTripThroughTheProcedures()
    {
        MySqlEnvmapStore? store = Store();
        if (store is null)
        {
            return;
        }
        string square = RegulationZoneShape.ToGeometryJson(JsonDocument.Parse(
            """{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,46]]]}""").RootElement, 1000);
        var record = new RegulationZoneRecord("ZZ", "T1", 9998, "Test zone", "envmap test", square);

        RegulationZoneWriteResult created = await store.InsertRegulationZoneAsync(record, default);
        try
        {
            RegulationZoneWriteResult again = await store.InsertRegulationZoneAsync(record, default);
            RegulationZoneRow row = (await store.ListRegulationZonesAsync("zz", "t1", default)).Single();
            JsonElement feature = (await store.RegulationZoneAsync(created.Id!.Value, default))!.Value;
            string renamed = await store.UpdateRegulationZoneAsync(created.Id.Value,
                new RegulationZoneRecord(null, null, null, "", null, null), default);
            JsonElement after = (await store.RegulationZoneAsync(created.Id.Value, default))!.Value;
            string bowtie = await store.UpdateRegulationZoneAsync(created.Id.Value, new RegulationZoneRecord(null, null,
                null, null, null, """{"type":"Polygon","coordinates":[[[-80,45],[-79,46],[-79,45],[-80,46],[-80,45]]]}"""),
                default);
            string missing = await store.UpdateRegulationZoneAsync(int.MaxValue, record, default);
            IReadOnlyList<RegulationZoneRow> at = await store.RegulationZonesAtAsync("ZZ", "T1", -79.5, 45.5, default);
            IReadOnlyList<RegulationZoneRow> outside = await store.RegulationZonesAtAsync("ZZ", "T1", -70, 45.5, default);
            IReadOnlyList<RegulationZoneOverlap>? overlaps = await store.RegulationZoneOverlapsAsync(created.Id.Value, default);
            IReadOnlyList<RegulationZoneOverlap>? unknown = await store.RegulationZoneOverlapsAsync(int.MaxValue, default);

            await Assert.That(created.Status).IsEqualTo("created");
            await Assert.That(again).IsEqualTo(new RegulationZoneWriteResult(created.Id, "duplicate"));
            await Assert.That(row.Zone).IsEqualTo(9998);
            await Assert.That(row.Name).IsEqualTo("Test zone");
            await Assert.That(row.Bbox).IsEquivalentTo(new[] { -80d, 45, -79, 46 });
            await Assert.That(feature.GetProperty("geometry").GetProperty("coordinates")[0][1][0].GetDouble()).IsEqualTo(-79);
            await Assert.That(renamed).IsEqualTo("updated");
            await Assert.That(after.GetProperty("properties").GetProperty("name").ValueKind).IsEqualTo(JsonValueKind.Null);
            await Assert.That(bowtie).IsEqualTo("invalid_shape");
            await Assert.That(missing).IsEqualTo("not_found");
            await Assert.That(at.Single().Id).IsEqualTo(created.Id!.Value);
            await Assert.That(outside.Count).IsEqualTo(0);
            await Assert.That(overlaps).IsNotNull();
            await Assert.That(unknown).IsNull();
        }
        finally
        {
            bool deleted = await store.DeleteRegulationZoneAsync(created.Id!.Value, default);
            bool twice = await store.DeleteRegulationZoneAsync(created.Id.Value, default);
            await Assert.That(deleted).IsTrue();
            await Assert.That(twice).IsFalse();
        }
    }

    [Test]
    public async Task MapZones_RoundTripThroughTheProcedures()
    {
        MySqlEnvmapStore? store = Store();
        if (store is null)
        {
            return;
        }
        string square = RegulationZoneShape.ToGeometryJson(JsonDocument.Parse(
            """{"type":"Polygon","coordinates":[[[-80,45],[-79,45],[-79,46],[-80,46]]]}""").RootElement, 1000);
        string town = RegulationZoneShape.ToGeometryJson(JsonDocument.Parse(
            """{"type":"Polygon","coordinates":[[[-79.6,45.4],[-79.4,45.4],[-79.4,45.6],[-79.6,45.6]]]}""").RootElement, 1000);
        var county = new MapZoneRecord("county", "ZZ", "T1", null, "Test County", null, "99001", "Test County", "envmap test", square);
        var municipality = new MapZoneRecord("municipality", "ZZ", "T1", null, "Test County", "Test Town", null, null, null, town);

        MapZoneWriteResult created = await store.InsertMapZoneAsync(county, default);
        MapZoneWriteResult createdTown = await store.InsertMapZoneAsync(municipality, default);
        try
        {
            MapZoneWriteResult again = await store.InsertMapZoneAsync(county, default);
            MapZoneWriteResult badLevel = await store.InsertMapZoneAsync(county with { Level = "state" }, default);
            IReadOnlyList<MapZoneRow> rows = await store.ListMapZonesAsync(new MapZoneFilter("zz", "t1"), default);
            IReadOnlyList<MapZoneRow> towns = await store.ListMapZonesAsync(
                new MapZoneFilter("ZZ", "T1", "municipality", "Test County", "town", 10), default);
            JsonElement feature = (await store.MapZoneAsync(created.Id!.Value, default))!.Value;
            string renamed = await store.UpdateMapZoneAsync(created.Id.Value,
                new MapZoneRecord(null, null, null, null, null, null, null, "", null, null), default);
            string wrongLevel = await store.UpdateMapZoneAsync(created.Id.Value,
                new MapZoneRecord("country", null, null, null, null, null, null, null, null, null), default);
            string missing = await store.UpdateMapZoneAsync(int.MaxValue, county, default);
            IReadOnlyList<MapZoneRow> at = await store.MapZonesAtAsync("ZZ", null, -79.5, 45.5, default);
            IReadOnlyList<MapZoneRow> atCounty = await store.MapZonesAtAsync("ZZ", "county", -79.5, 45.5, default);
            MapZoneWriteResult region = await store.InsertMapZoneAsync(
                new MapZoneRecord("region", "ZZ", "T1", "Test Region", null, null, null, null, null, square), default);
            IReadOnlyList<MapZoneRow> levels = await store.MapZonesAtAsync("ZZ", null, -79.5, 45.5, default);
            bool regionDeleted = await store.DeleteMapZoneAsync(region.Id!.Value, default);

            await Assert.That(created.Status).IsEqualTo("created");
            await Assert.That(createdTown.Status).IsEqualTo("created");
            await Assert.That(again).IsEqualTo(new MapZoneWriteResult(created.Id, "duplicate"));
            await Assert.That(badLevel).IsEqualTo(new MapZoneWriteResult(null, "invalid_level"));
            await Assert.That(rows.Select(r => r.Level)).IsEquivalentTo(new[] { "county", "municipality" });
            await Assert.That(rows[0].Code).IsEqualTo("99001");
            await Assert.That(rows[0].Bbox).IsEquivalentTo(new[] { -80d, 45, -79, 46 });
            await Assert.That(towns.Single().Municipality).IsEqualTo("Test Town");
            await Assert.That(feature.GetProperty("properties").GetProperty("county").GetString()).IsEqualTo("Test County");
            await Assert.That(renamed).IsEqualTo("updated");
            await Assert.That(wrongLevel).IsEqualTo("invalid_level");
            await Assert.That(missing).IsEqualTo("not_found");
            await Assert.That(at.Select(r => r.Id)).IsEquivalentTo(new[] { created.Id.Value, createdTown.Id!.Value });
            await Assert.That(atCounty.Single().Id).IsEqualTo(created.Id.Value);
            await Assert.That(region.Status).IsEqualTo("created");
            await Assert.That(levels.Select(r => r.Level)).IsEquivalentTo(new[] { "region", "county", "municipality" });
            await Assert.That(levels[0].Region).IsEqualTo("Test Region");
            await Assert.That(regionDeleted).IsTrue();
        }
        finally
        {
            bool deleted = await store.DeleteMapZoneAsync(created.Id!.Value, default);
            bool deletedTown = await store.DeleteMapZoneAsync(createdTown.Id!.Value, default);
            bool twice = await store.DeleteMapZoneAsync(created.Id.Value, default);
            await Assert.That(deleted).IsTrue();
            await Assert.That(deletedTown).IsTrue();
            await Assert.That(twice).IsFalse();
        }
    }
}
