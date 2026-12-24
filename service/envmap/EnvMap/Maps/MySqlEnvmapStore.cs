using System.Data;
using System.Text.Json;
using MySqlConnector;

namespace EnvMap.Maps;

/// <summary>
/// <see cref="IEnvmapStore"/> over MySqlConnector. One short connection per call (the pool reuses them). Each read is a
/// single <c>SELECT fn_...(...)</c>; each write is <c>CALL sp_...(..., @out); SELECT @out</c> in one batch on one
/// connection, so the session variables never leave it (<c>ConnectionReset</c> clears them before the next caller).
/// </summary>
public sealed class MySqlEnvmapStore : IEnvmapStore
{
    private static readonly JsonSerializerOptions ListJson = new(JsonSerializerDefaults.Web);

    private readonly string _connectionString;
    private readonly EnvmapDbGuard _guard;

    public MySqlEnvmapStore(string connectionString, EnvmapDbGuard guard)
    {
        _connectionString = connectionString;
        _guard = guard;
    }

    public Task<JsonElement?> LakeShapesAsync(string lakeId, int? detail, CancellationToken ct) =>
        _guard.ReadAsync("lake shapes", async t => ParseOrNull(await ScalarAsync(
            "SELECT fn_lake_shape_geojson(@lake, @detail)", t, ("@lake", lakeId), ("@detail", detail))), ct);

    public Task<JsonElement?> LakeDepthAsync(string lakeId, int? detail, int? limit, CancellationToken ct) =>
        _guard.ReadAsync("lake depth", async t => ParseOrNull(await ScalarAsync(
            "SELECT fn_lake_depth_geojson(@lake, @detail, @limit)", t, ("@lake", lakeId), ("@detail", detail),
            ("@limit", limit))), ct);

    public Task<JsonElement> ShapesInBoxAsync(MapBox box, int zoom, int? limit, CancellationToken ct) =>
        _guard.ReadAsync("shapes box", async t => Parse(await ScalarAsync(
            "SELECT fn_shapes_bbox_geojson(@w, @s, @e, @n, @zoom, @limit)", t,
            ("@w", box.West), ("@s", box.South), ("@e", box.East), ("@n", box.North), ("@zoom", zoom),
            ("@limit", limit)), "fn_shapes_bbox_geojson"), ct);

    public Task<JsonElement> LakeBarriersAsync(string lakeId, CancellationToken ct) =>
        _guard.ReadAsync("lake barriers", async t => Parse(await ScalarAsync(
            "SELECT fn_lake_barriers_json(@lake)", t, ("@lake", lakeId)), "fn_lake_barriers_json"), ct);

    public Task<JsonElement> BarriersInBoxAsync(MapBox box, int? limit, CancellationToken ct) =>
        _guard.ReadAsync("barriers box", async t => Parse(await ScalarAsync(
            "SELECT fn_barriers_bbox_geojson(@w, @s, @e, @n, @limit)", t,
            ("@w", box.West), ("@s", box.South), ("@e", box.East), ("@n", box.North), ("@limit", limit)),
            "fn_barriers_bbox_geojson"), ct);

    public Task<IReadOnlyList<LakeMapRow>> ListMapsAsync(string lakeId, CancellationToken ct) =>
        _guard.ReadAsync<IReadOnlyList<LakeMapRow>>("map list", async t =>
        {
            object? json = await ScalarAsync("SELECT fn_lake_map_list_json(@lake)", t, ("@lake", lakeId));
            return json is string text
                ? JsonSerializer.Deserialize<List<LakeMapRow>>(text, ListJson) ?? []
                : [];
        }, ct);

    public Task<long?> MapFileSizeAsync(string lakeId, int mapId, CancellationToken ct) =>
        _guard.ReadAsync("map file size", async t => await ScalarAsync(
            "SELECT fn_lake_map_pic_size(@lake, @id)", t, ("@lake", lakeId), ("@id", mapId)) is { } size
            ? Convert.ToInt64(size, System.Globalization.CultureInfo.InvariantCulture)
            : (long?)null, ct);

    public Task<byte[]?> MapFilePartAsync(string lakeId, int mapId, long offset, int length, CancellationToken ct) =>
        _guard.ReadAsync("map file part", async t => await ScalarAsync(
            "SELECT fn_lake_map_pic_part(@lake, @id, @offset, @length)", t, ("@lake", lakeId), ("@id", mapId),
            ("@offset", offset), ("@length", length)) as byte[], ct);

    public Task<LakeMapWriteResult> InsertMapAsync(string lakeId, LakeMapRecord record, CancellationToken ct) =>
        _guard.WriteAsync("map insert", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText =
                "CALL sp_lake_map_insert(@lake, @pic, @type, @kind, @source, @author, @link, @label, @location, @lat, " +
                "@lon, @tag, @stamp, @out_id, @out_status); SELECT @out_id, @out_status;";
            command.Parameters.AddWithValue("@lake", lakeId);
            AddRecord(command, record);
            await using MySqlDataReader reader = await command.ExecuteReaderAsync(t);
            if (!await reader.ReadAsync(t) || reader.IsDBNull(0))
            {
                throw new InvalidOperationException("sp_lake_map_insert returned no id");
            }
            return new LakeMapWriteResult(Convert.ToInt32(reader.GetValue(0)), reader.GetString(1));
        }, ct);

    public Task<string> UpdateMapAsync(string lakeId, int mapId, LakeMapRecord record, CancellationToken ct) =>
        _guard.WriteAsync("map update", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText =
                "CALL sp_lake_map_update(@lake, @id, @pic, @type, @kind, @source, @author, @link, @label, @location, " +
                "@lat, @lon, @tag, @stamp, @out_status); SELECT @out_status;";
            command.Parameters.AddWithValue("@lake", lakeId);
            command.Parameters.AddWithValue("@id", mapId);
            AddRecord(command, record);
            return Convert.ToString(await command.ExecuteScalarAsync(t))
                ?? throw new InvalidOperationException("sp_lake_map_update returned no status");
        }, ct);

    public Task<bool> DeleteMapAsync(string lakeId, int mapId, CancellationToken ct) =>
        _guard.WriteAsync("map delete", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText = "CALL sp_lake_map_delete(@lake, @id, @out_status); SELECT @out_status;";
            command.Parameters.AddWithValue("@lake", lakeId);
            command.Parameters.AddWithValue("@id", mapId);
            return Convert.ToString(await command.ExecuteScalarAsync(t)) == "deleted";
        }, ct);

    public Task<IReadOnlyList<LakeDocumentRow>> ListDocumentsAsync(string lakeId, CancellationToken ct) =>
        _guard.ReadAsync<IReadOnlyList<LakeDocumentRow>>("document list", async t =>
        {
            object? json = await ScalarAsync("SELECT fn_lake_doc_list_json(@lake)", t, ("@lake", lakeId));
            return json is string text
                ? JsonSerializer.Deserialize<List<LakeDocumentRow>>(text, ListJson) ?? []
                : [];
        }, ct);

    public Task<byte[]?> DocumentFilePartAsync(string lakeId, int documentId, long offset, int length,
        CancellationToken ct) =>
        _guard.ReadAsync("document file part", async t => await ScalarAsync(
            "SELECT fn_lake_doc_file_part(@lake, @id, @offset, @length)", t, ("@lake", lakeId), ("@id", documentId),
            ("@offset", offset), ("@length", length)) as byte[], ct);

    public Task<LakeDocumentWriteResult> InsertDocumentAsync(string lakeId, LakeDocumentRecord record,
        CancellationToken ct) =>
        _guard.WriteAsync("document insert", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText =
                "CALL sp_lake_doc_insert(@lake, @file, @name, @title, @source, @author, @stamp, @out_id, @out_status); " +
                "SELECT @out_id, @out_status;";
            command.Parameters.AddWithValue("@lake", lakeId);
            command.Parameters.Add("@file", MySqlDbType.LongBlob).Value = record.File;
            command.Parameters.AddWithValue("@name", record.Name);
            command.Parameters.AddWithValue("@title", (object?)record.Title ?? DBNull.Value);
            command.Parameters.AddWithValue("@source", (object?)record.Source ?? DBNull.Value);
            command.Parameters.AddWithValue("@author", (object?)record.Author ?? DBNull.Value);
            command.Parameters.Add("@stamp", MySqlDbType.DateTime).Value = (object?)record.StampUtc ?? DBNull.Value;
            await using MySqlDataReader reader = await command.ExecuteReaderAsync(t);
            if (!await reader.ReadAsync(t) || reader.IsDBNull(0))
            {
                throw new InvalidOperationException("sp_lake_doc_insert returned no id");
            }
            return new LakeDocumentWriteResult(Convert.ToInt32(reader.GetValue(0)), reader.GetString(1));
        }, ct);

    public Task<bool> DeleteDocumentAsync(string lakeId, int documentId, CancellationToken ct) =>
        _guard.WriteAsync("document delete", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText = "CALL sp_lake_doc_delete(@lake, @id, @out_status); SELECT @out_status;";
            command.Parameters.AddWithValue("@lake", lakeId);
            command.Parameters.AddWithValue("@id", documentId);
            return Convert.ToString(await command.ExecuteScalarAsync(t)) == "deleted";
        }, ct);

    public Task<IReadOnlyList<RegulationZoneRow>> ListRegulationZonesAsync(string? country, string? state,
        CancellationToken ct) =>
        _guard.ReadAsync<IReadOnlyList<RegulationZoneRow>>("zone list", async t =>
        {
            object? json = await ScalarAsync("SELECT fn_regulation_zone_list_json(@country, @state)", t,
                ("@country", country), ("@state", state));
            return json is string text
                ? JsonSerializer.Deserialize<List<RegulationZoneRow>>(text, ListJson) ?? []
                : [];
        }, ct);

    public Task<JsonElement?> RegulationZoneAsync(int zoneId, CancellationToken ct) =>
        _guard.ReadAsync("zone get", async t => ParseOrNull(await ScalarAsync(
            "SELECT fn_regulation_zone_geojson(@id)", t, ("@id", zoneId))), ct);

    public Task<IReadOnlyList<RegulationZoneRow>> RegulationZonesAtAsync(string? country, string? state, double lon,
        double lat, CancellationToken ct) =>
        _guard.ReadAsync<IReadOnlyList<RegulationZoneRow>>("zones at point", async t =>
        {
            object? json = await ScalarAsync("SELECT fn_regulation_zone_at_json(@country, @state, @lon, @lat)", t,
                ("@country", country), ("@state", state), ("@lon", lon), ("@lat", lat));
            return json is string text
                ? JsonSerializer.Deserialize<List<RegulationZoneRow>>(text, ListJson) ?? []
                : [];
        }, ct);

    public Task<IReadOnlyList<RegulationZoneOverlap>?> RegulationZoneOverlapsAsync(int zoneId, CancellationToken ct) =>
        _guard.ReadAsync<IReadOnlyList<RegulationZoneOverlap>?>("zone overlaps", async t =>
        {
            object? json = await ScalarAsync("SELECT fn_regulation_zone_overlaps_json(@id)", t, ("@id", zoneId));
            return json is string text ? JsonSerializer.Deserialize<List<RegulationZoneOverlap>>(text, ListJson) : null;
        }, ct);

    public Task<RegulationZoneWriteResult> InsertRegulationZoneAsync(RegulationZoneRecord record, CancellationToken ct) =>
        _guard.WriteAsync("zone insert", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText =
                "CALL sp_regulation_zone_insert(@country, @state, @zone, @name, @source, @geojson, @out_id, @out_status); " +
                "SELECT @out_id, @out_status;";
            AddZoneRecord(command, record);
            await using MySqlDataReader reader = await command.ExecuteReaderAsync(t);
            if (!await reader.ReadAsync(t) || reader.IsDBNull(1))
            {
                throw new InvalidOperationException("sp_regulation_zone_insert returned no status");
            }
            int? id = reader.IsDBNull(0) ? null : Convert.ToInt32(reader.GetValue(0));
            return new RegulationZoneWriteResult(id, reader.GetString(1));
        }, ct);

    public Task<string> UpdateRegulationZoneAsync(int zoneId, RegulationZoneRecord record, CancellationToken ct) =>
        _guard.WriteAsync("zone update", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText =
                "CALL sp_regulation_zone_update(@id, @country, @state, @zone, @name, @source, @geojson, @out_status); " +
                "SELECT @out_status;";
            command.Parameters.AddWithValue("@id", zoneId);
            AddZoneRecord(command, record);
            return Convert.ToString(await command.ExecuteScalarAsync(t))
                   ?? throw new InvalidOperationException("sp_regulation_zone_update returned no status");
        }, ct);

    public Task<bool> DeleteRegulationZoneAsync(int zoneId, CancellationToken ct) =>
        _guard.WriteAsync("zone delete", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText = "CALL sp_regulation_zone_delete(@id, @out_status); SELECT @out_status;";
            command.Parameters.AddWithValue("@id", zoneId);
            return Convert.ToString(await command.ExecuteScalarAsync(t)) == "deleted";
        }, ct);

    public Task<IReadOnlyList<MapZoneRow>> ListMapZonesAsync(MapZoneFilter filter, CancellationToken ct) =>
        _guard.ReadAsync<IReadOnlyList<MapZoneRow>>("map zone list", async t =>
        {
            object? json = await ScalarAsync(
                "SELECT fn_map_zone_list_json(@country, @state, @level, @county, @query, @limit)", t,
                ("@country", filter.Country), ("@state", filter.State), ("@level", filter.Level),
                ("@county", filter.County), ("@query", filter.Query), ("@limit", filter.Limit));
            return json is string text ? JsonSerializer.Deserialize<List<MapZoneRow>>(text, ListJson) ?? [] : [];
        }, ct);

    public Task<JsonElement?> MapZoneAsync(int zoneId, CancellationToken ct) =>
        _guard.ReadAsync("map zone get", async t => ParseOrNull(await ScalarAsync(
            "SELECT fn_map_zone_geojson(@id)", t, ("@id", zoneId))), ct);

    public Task<IReadOnlyList<MapZoneRow>> MapZonesAtAsync(string? country, string? level, double lon, double lat,
        CancellationToken ct) =>
        _guard.ReadAsync<IReadOnlyList<MapZoneRow>>("map zones at point", async t =>
        {
            object? json = await ScalarAsync("SELECT fn_map_zone_at_json(@country, @level, @lon, @lat)", t,
                ("@country", country), ("@level", level), ("@lon", lon), ("@lat", lat));
            return json is string text ? JsonSerializer.Deserialize<List<MapZoneRow>>(text, ListJson) ?? [] : [];
        }, ct);

    public Task<MapZoneWriteResult> InsertMapZoneAsync(MapZoneRecord record, CancellationToken ct) =>
        _guard.WriteAsync("map zone insert", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText =
                "CALL sp_map_zone_insert(@level, @country, @state, @region, @county, @municipality, @code, @name, @source, " +
                "@geojson, @out_id, @out_status); SELECT @out_id, @out_status;";
            AddMapZoneRecord(command, record);
            await using MySqlDataReader reader = await command.ExecuteReaderAsync(t);
            if (!await reader.ReadAsync(t) || reader.IsDBNull(1))
            {
                throw new InvalidOperationException("sp_map_zone_insert returned no status");
            }
            int? id = reader.IsDBNull(0) ? null : Convert.ToInt32(reader.GetValue(0));
            return new MapZoneWriteResult(id, reader.GetString(1));
        }, ct);

    public Task<string> UpdateMapZoneAsync(int zoneId, MapZoneRecord record, CancellationToken ct) =>
        _guard.WriteAsync("map zone update", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText =
                "CALL sp_map_zone_update(@id, @level, @country, @state, @region, @county, @municipality, @code, @name, " +
                "@source, @geojson, @out_status); SELECT @out_status;";
            command.Parameters.AddWithValue("@id", zoneId);
            AddMapZoneRecord(command, record);
            return Convert.ToString(await command.ExecuteScalarAsync(t))
                   ?? throw new InvalidOperationException("sp_map_zone_update returned no status");
        }, ct);

    public Task<bool> DeleteMapZoneAsync(int zoneId, CancellationToken ct) =>
        _guard.WriteAsync("map zone delete", async t =>
        {
            await using MySqlConnection connection = await OpenAsync(t);
            await using MySqlCommand command = connection.CreateCommand();
            command.CommandText = "CALL sp_map_zone_delete(@id, @out_status); SELECT @out_status;";
            command.Parameters.AddWithValue("@id", zoneId);
            return Convert.ToString(await command.ExecuteScalarAsync(t)) == "deleted";
        }, ct);

    public Task PingAsync(CancellationToken ct) =>
        _guard.ReadAsync("ping", async t => await ScalarAsync("SELECT 1", t), ct);

    // ---- helpers ------------------------------------------------------------------------------------------------

    private static void AddRecord(MySqlCommand command, LakeMapRecord record)
    {
        command.Parameters.Add("@pic", MySqlDbType.LongBlob).Value = (object?)record.File ?? DBNull.Value;
        command.Parameters.AddWithValue("@type", record.Type);
        command.Parameters.AddWithValue("@kind", record.Kind);
        command.Parameters.AddWithValue("@source", record.Source);
        command.Parameters.AddWithValue("@author", record.Author);
        command.Parameters.AddWithValue("@link", record.Link);
        command.Parameters.AddWithValue("@label", (object?)record.Label ?? DBNull.Value);
        command.Parameters.AddWithValue("@location", (object?)record.Location ?? DBNull.Value);
        command.Parameters.AddWithValue("@lat", (object?)record.Lat ?? DBNull.Value);
        command.Parameters.AddWithValue("@lon", (object?)record.Lon ?? DBNull.Value);
        command.Parameters.AddWithValue("@tag", (object?)record.Tag ?? DBNull.Value);
        command.Parameters.Add("@stamp", MySqlDbType.DateTime).Value = (object?)record.StampUtc ?? DBNull.Value;
    }

    private static void AddZoneRecord(MySqlCommand command, RegulationZoneRecord record)
    {
        command.Parameters.AddWithValue("@country", (object?)record.Country ?? DBNull.Value);
        command.Parameters.AddWithValue("@state", (object?)record.State ?? DBNull.Value);
        command.Parameters.AddWithValue("@zone", (object?)record.Zone ?? DBNull.Value);
        command.Parameters.AddWithValue("@name", (object?)record.Name ?? DBNull.Value);
        command.Parameters.AddWithValue("@source", (object?)record.Source ?? DBNull.Value);
        command.Parameters.Add("@geojson", MySqlDbType.LongText).Value = (object?)record.GeometryJson ?? DBNull.Value;
    }

    private static void AddMapZoneRecord(MySqlCommand command, MapZoneRecord record)
    {
        command.Parameters.AddWithValue("@level", (object?)record.Level ?? DBNull.Value);
        command.Parameters.AddWithValue("@country", (object?)record.Country ?? DBNull.Value);
        command.Parameters.AddWithValue("@state", (object?)record.State ?? DBNull.Value);
        command.Parameters.AddWithValue("@region", (object?)record.Region ?? DBNull.Value);
        command.Parameters.AddWithValue("@county", (object?)record.County ?? DBNull.Value);
        command.Parameters.AddWithValue("@municipality", (object?)record.Municipality ?? DBNull.Value);
        command.Parameters.AddWithValue("@code", (object?)record.Code ?? DBNull.Value);
        command.Parameters.AddWithValue("@name", (object?)record.Name ?? DBNull.Value);
        command.Parameters.AddWithValue("@source", (object?)record.Source ?? DBNull.Value);
        command.Parameters.Add("@geojson", MySqlDbType.LongText).Value = (object?)record.GeometryJson ?? DBNull.Value;
    }

    private async Task<MySqlConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new MySqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    private async Task<object?> ScalarAsync(string sql, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using MySqlConnection connection = await OpenAsync(ct);
        await using MySqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        object? result = await command.ExecuteScalarAsync(ct);
        return result is DBNull ? null : result;
    }

    private static JsonElement? ParseOrNull(object? json) =>
        json is string text ? JsonDocument.Parse(text).RootElement.Clone() : null;

    /// <summary>The box functions return NULL only for a box the service already refuses; NULL here is a bug.</summary>
    private static JsonElement Parse(object? json, string function) =>
        ParseOrNull(json) ?? throw new InvalidOperationException($"{function} returned NULL");
}
