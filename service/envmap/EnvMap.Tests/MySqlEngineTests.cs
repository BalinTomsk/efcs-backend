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

        await Assert.That(shapes.GetProperty("type").GetString()).IsEqualTo("FeatureCollection");
        await Assert.That(barriers.GetProperty("type").GetString()).IsEqualTo("FeatureCollection");
        await Assert.That(lakeBarriers.GetProperty("dams").GetArrayLength()).IsEqualTo(0);
        await Assert.That(lakeShapes).IsNull();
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
}
