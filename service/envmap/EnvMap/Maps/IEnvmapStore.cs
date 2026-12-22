using System.Text.Json;

namespace EnvMap.Maps;

/// <summary>
/// Every read and write of the MySQL <c>envmap</c> database. Reads go only through the <c>fn_*</c> functions and writes
/// only through the <c>sp_lake_map_*</c> / <c>sp_lake_doc_*</c> / <c>sp_regulation_zone_*</c> / <c>sp_map_zone_*</c> procedures (<c>envfish-db/mysql/envmap</c>); no
/// statement names a table.
/// </summary>
public interface IEnvmapStore
{
    /// <summary><c>fn_lake_shape_geojson</c>: the shapes of one water body, or null when it has none.</summary>
    Task<JsonElement?> LakeShapesAsync(string lakeId, int? detail, CancellationToken ct);

    /// <summary><c>fn_lake_depth_geojson</c>: the depth contours inside one water body's outline, or null when it has no
    /// outline.</summary>
    Task<JsonElement?> LakeDepthAsync(string lakeId, int? detail, int? limit, CancellationToken ct);

    /// <summary><c>fn_shapes_bbox_geojson</c>: the shapes that cross a box, simplified for a zoom level.</summary>
    Task<JsonElement> ShapesInBoxAsync(MapBox box, int zoom, int? limit, CancellationToken ct);

    /// <summary><c>fn_lake_barriers_json</c>: the dams and waterfalls linked to one water body.</summary>
    Task<JsonElement> LakeBarriersAsync(string lakeId, CancellationToken ct);

    /// <summary><c>fn_barriers_bbox_geojson</c>: the dams and waterfalls inside a box.</summary>
    Task<JsonElement> BarriersInBoxAsync(MapBox box, int? limit, CancellationToken ct);

    /// <summary><c>fn_lake_map_list_json</c>: the maps / documents / links of one water body, oldest first.</summary>
    Task<IReadOnlyList<LakeMapRow>> ListMapsAsync(string lakeId, CancellationToken ct);

    /// <summary><c>fn_lake_map_pic_size</c>: the file size in bytes of one attachment of the water body, or null
    /// (no such attachment, or no file).</summary>
    Task<long?> MapFileSizeAsync(string lakeId, int mapId, CancellationToken ct);

    /// <summary><c>fn_lake_map_pic_part</c>: at most <paramref name="length"/> bytes of the file from the 0-based
    /// <paramref name="offset"/>; empty past the end, null when the attachment is gone. The controller streams a file in
    /// parts because MySqlConnector holds a whole row in memory: one 27 MB file was over the 160 MB container cap.</summary>
    Task<byte[]?> MapFilePartAsync(string lakeId, int mapId, long offset, int length, CancellationToken ct);

    /// <summary><c>sp_lake_map_insert</c>: status <c>created</c> or <c>existing</c> (same file/link already there).</summary>
    Task<LakeMapWriteResult> InsertMapAsync(string lakeId, LakeMapRecord record, CancellationToken ct);

    /// <summary><c>sp_lake_map_update</c>: status <c>updated</c>, <c>not_found</c> or <c>duplicate</c>.</summary>
    Task<string> UpdateMapAsync(string lakeId, int mapId, LakeMapRecord record, CancellationToken ct);

    /// <summary><c>sp_lake_map_delete</c>: false when the id is not an attachment of this water body.</summary>
    Task<bool> DeleteMapAsync(string lakeId, int mapId, CancellationToken ct);

    /// <summary><c>fn_lake_doc_list_json</c>: the documents of one water body, oldest first, without bytes.</summary>
    Task<IReadOnlyList<LakeDocumentRow>> ListDocumentsAsync(string lakeId, CancellationToken ct);

    /// <summary><c>fn_lake_doc_file_part</c>: at most <paramref name="length"/> bytes of the document from the 0-based
    /// <paramref name="offset"/>; empty past the end, null when the document is gone.</summary>
    Task<byte[]?> DocumentFilePartAsync(string lakeId, int documentId, long offset, int length, CancellationToken ct);

    /// <summary><c>sp_lake_doc_insert</c>: status <c>created</c> or <c>existing</c> (same bytes already there).</summary>
    Task<LakeDocumentWriteResult> InsertDocumentAsync(string lakeId, LakeDocumentRecord record, CancellationToken ct);

    /// <summary><c>sp_lake_doc_delete</c>: false when the id is not a document of this water body.</summary>
    Task<bool> DeleteDocumentAsync(string lakeId, int documentId, CancellationToken ct);

    /// <summary><c>fn_regulation_zone_list_json</c>: the regulation zones of a country / state (null = all), ordered by
    /// country, state, zone, without the shape.</summary>
    Task<IReadOnlyList<RegulationZoneRow>> ListRegulationZonesAsync(string? country, string? state, CancellationToken ct);

    /// <summary><c>fn_regulation_zone_geojson</c>: one zone as a GeoJSON Feature with its shape, or null when unknown.</summary>
    Task<JsonElement?> RegulationZoneAsync(int zoneId, CancellationToken ct);

    /// <summary><c>fn_regulation_zone_at_json</c>: every zone whose shape contains the point (zones may overlap, so
    /// there can be several), narrowed by country / state when given.</summary>
    Task<IReadOnlyList<RegulationZoneRow>> RegulationZonesAtAsync(string? country, string? state, double lon, double lat,
        CancellationToken ct);

    /// <summary><c>fn_regulation_zone_overlaps_json</c>: the other zones that share area with this one (any country),
    /// or null when the id is unknown.</summary>
    Task<IReadOnlyList<RegulationZoneOverlap>?> RegulationZoneOverlapsAsync(int zoneId, CancellationToken ct);

    /// <summary><c>sp_regulation_zone_insert</c>: status <c>created</c>, <c>duplicate</c> (the id of the stored zone)
    /// or <c>invalid_shape</c>.</summary>
    Task<RegulationZoneWriteResult> InsertRegulationZoneAsync(RegulationZoneRecord record, CancellationToken ct);

    /// <summary><c>sp_regulation_zone_update</c> (a null field keeps the stored value): status <c>updated</c>,
    /// <c>not_found</c>, <c>duplicate</c> or <c>invalid_shape</c>.</summary>
    Task<string> UpdateRegulationZoneAsync(int zoneId, RegulationZoneRecord record, CancellationToken ct);

    /// <summary><c>sp_regulation_zone_delete</c>: false when the id is unknown.</summary>
    Task<bool> DeleteRegulationZoneAsync(int zoneId, CancellationToken ct);

    /// <summary><c>fn_map_zone_list_json</c>: administrative areas (country / state / county / municipality), every
    /// filter optional, ordered country, state, level, county, municipality, at most <c>Limit</c> rows,
    /// without the shape.</summary>
    Task<IReadOnlyList<MapZoneRow>> ListMapZonesAsync(MapZoneFilter filter, CancellationToken ct);

    /// <summary><c>fn_map_zone_geojson</c>: one area as a GeoJSON Feature with its shape, or null when unknown.</summary>
    Task<JsonElement?> MapZoneAsync(int zoneId, CancellationToken ct);

    /// <summary><c>fn_map_zone_at_json</c>: every area whose shape contains the point (levels nest, so a point gives its
    /// country, state, county and municipality when stored), narrowed by country / level when given.</summary>
    Task<IReadOnlyList<MapZoneRow>> MapZonesAtAsync(string? country, string? level, double lon, double lat,
        CancellationToken ct);

    /// <summary><c>sp_map_zone_insert</c>: status <c>created</c>, <c>duplicate</c> (the id of the stored area),
    /// <c>invalid_level</c> or <c>invalid_shape</c>.</summary>
    Task<MapZoneWriteResult> InsertMapZoneAsync(MapZoneRecord record, CancellationToken ct);

    /// <summary><c>sp_map_zone_update</c> (a null field keeps the stored value, an empty name clears it): status
    /// <c>updated</c>, <c>not_found</c>, <c>duplicate</c>, <c>invalid_level</c> or <c>invalid_shape</c>.</summary>
    Task<string> UpdateMapZoneAsync(int zoneId, MapZoneRecord record, CancellationToken ct);

    /// <summary><c>sp_map_zone_delete</c>: false when the id is unknown.</summary>
    Task<bool> DeleteMapZoneAsync(int zoneId, CancellationToken ct);

    /// <summary>A <c>SELECT 1</c> round trip; throws when the database is unreachable.</summary>
    Task PingAsync(CancellationToken ct);
}

/// <summary>A lon/lat box in degrees (WGS 84), already checked by <see cref="MapBox.Parse"/>.</summary>
public sealed record MapBox(double West, double South, double East, double North)
{
    /// <summary>The envmap functions refuse a box wider or taller than this (they return NULL).</summary>
    public const double MaxSpanDegrees = 5;

    /// <summary>Same rules as the envmap box functions, so a bad box is a 400 here and never a database call.</summary>
    public static MapBox Parse(double? west, double? south, double? east, double? north)
    {
        if (west is null || south is null || east is null || north is null)
        {
            throw new EnvmapRequestException("west, south, east and north are required");
        }
        if (west >= east || south >= north)
        {
            throw new EnvmapRequestException("west must be less than east and south less than north");
        }
        if (west < -180 || east > 180 || south < -85 || north > 85)
        {
            throw new EnvmapRequestException("longitude must be -180..180 and latitude -85..85");
        }
        if (east - west > MaxSpanDegrees || north - south > MaxSpanDegrees)
        {
            throw new EnvmapRequestException($"the box must be at most {MaxSpanDegrees} degrees wide and tall");
        }
        return new MapBox(west.Value, south.Value, east.Value, north.Value);
    }
}

/// <summary>One row of <c>fn_lake_map_list_json</c> (no bytes).</summary>
public sealed record LakeMapRow(int Id, int? Type, int? Kind, string? Source, string? Author, string? Link,
    string? Label, string? Location, double? Lat, double? Lon, string? Tag, string? Stamp);

/// <summary>The values one <c>sp_lake_map_insert</c> / <c>sp_lake_map_update</c> call writes.</summary>
/// <param name="File">The bytes; null on insert = a link entry, on update = keep the stored bytes.</param>
public sealed record LakeMapRecord(byte[]? File, int Type, int Kind, string Source, string Author, string Link,
    string? Label, string? Location, double? Lat, double? Lon, string? Tag, DateTime? StampUtc);

/// <summary>Result of <c>sp_lake_map_insert</c>.</summary>
public sealed record LakeMapWriteResult(int Id, string Status);

/// <summary>One row of <c>fn_lake_doc_list_json</c> (no bytes). <c>Size</c> is the file length in bytes.</summary>
public sealed record LakeDocumentRow(int Id, string Name, string? Title, string? Source, string? Author, long Size,
    string? Stamp);

/// <summary>The values one <c>sp_lake_doc_insert</c> call writes.</summary>
public sealed record LakeDocumentRecord(byte[] File, string Name, string? Title, string? Source, string? Author,
    DateTime? StampUtc);

/// <summary>Result of <c>sp_lake_doc_insert</c>.</summary>
public sealed record LakeDocumentWriteResult(int Id, string Status);

/// <summary>One row of <c>fn_regulation_zone_list_json</c> (no shape). <c>Bbox</c> is [west, south, east, north].</summary>
public sealed record RegulationZoneRow(int Id, string Country, string State, int Zone, string? Name, string? Source,
    string? Stamp, double[]? Bbox);

/// <summary>One item of <c>fn_regulation_zone_overlaps_json</c>: a zone that shares area with another.</summary>
public sealed record RegulationZoneOverlap(int Id, string Country, string State, int Zone, string? Name);

/// <summary>
/// The values one <c>sp_regulation_zone_insert</c> / <c>_update</c> call writes. On update a null field keeps the
/// stored value, and an empty <see cref="Name"/> / <see cref="Source"/> clears it.
/// </summary>
/// <param name="GeometryJson">A compact GeoJSON Polygon / MultiPolygon (<see cref="RegulationZoneShape"/>).</param>
public sealed record RegulationZoneRecord(string? Country, string? State, int? Zone, string? Name, string? Source,
    string? GeometryJson);

/// <summary>Result of <c>sp_regulation_zone_insert</c>; <c>Id</c> is null for <c>invalid_shape</c>.</summary>
public sealed record RegulationZoneWriteResult(int? Id, string Status);

/// <summary>One row of <c>fn_map_zone_list_json</c> / <c>fn_map_zone_at_json</c> (no shape). <c>Level</c> is
/// <c>country</c>, <c>state</c>, <c>region</c>, <c>county</c> or <c>municipality</c>; <c>Bbox</c> is [west, south, east, north].</summary>
public sealed record MapZoneRow(int Id, string Level, string Country, string? State, string? Region, string? County,
    string? Municipality, string? Code, string? Name, string? Source, string? Stamp, double[]? Bbox);

/// <summary>Filters of <c>fn_map_zone_list_json</c>; null = any. <c>Query</c> is part of the name, region, county or
/// municipality; <c>Limit</c> null = 500 (the database caps it at 5000).</summary>
public sealed record MapZoneFilter(string? Country = null, string? State = null, string? Level = null,
    string? County = null, string? Query = null, int? Limit = null);

/// <summary>
/// The values one <c>sp_map_zone_insert</c> / <c>_update</c> call writes. On update a null field keeps the stored
/// value, and an empty State / Region / County / Municipality / Code / Name / Source clears it.
/// </summary>
/// <param name="GeometryJson">A compact GeoJSON Polygon / MultiPolygon (<see cref="RegulationZoneShape"/>).</param>
public sealed record MapZoneRecord(string? Level, string? Country, string? State, string? Region, string? County,
    string? Municipality, string? Code, string? Name, string? Source, string? GeometryJson);

/// <summary>Result of <c>sp_map_zone_insert</c>; <c>Id</c> is null for <c>invalid_level</c> / <c>invalid_shape</c>.</summary>
public sealed record MapZoneWriteResult(int? Id, string Status);

/// <summary>The envmap database is down, slow, behind an open breaker, or not configured → 503.</summary>
public sealed class EnvmapStoreUnavailableException : Exception
{
    public EnvmapStoreUnavailableException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>Bad input → 400.</summary>
public sealed class EnvmapRequestException : Exception
{
    public EnvmapRequestException(string message) : base(message)
    {
    }
}

/// <summary>An unknown id → 404.</summary>
public sealed class EnvmapNotFoundException : Exception
{
    public EnvmapNotFoundException(string message) : base(message)
    {
    }
}

/// <summary>A write that would duplicate another attachment of the same water body → 409.</summary>
public sealed class EnvmapConflictException : Exception
{
    public EnvmapConflictException(string message) : base(message)
    {
    }
}

/// <summary>Stands in when <c>MYSQL_ENVMAP_URL</c> is not set: every call is a 503.</summary>
public sealed class UnconfiguredEnvmapStore : IEnvmapStore
{
    private static EnvmapStoreUnavailableException Off() => new("The envmap database is not configured (MYSQL_ENVMAP_URL)");

    public Task<JsonElement?> LakeShapesAsync(string lakeId, int? detail, CancellationToken ct) => throw Off();
    public Task<JsonElement?> LakeDepthAsync(string lakeId, int? detail, int? limit, CancellationToken ct) => throw Off();
    public Task<JsonElement> ShapesInBoxAsync(MapBox box, int zoom, int? limit, CancellationToken ct) => throw Off();
    public Task<JsonElement> LakeBarriersAsync(string lakeId, CancellationToken ct) => throw Off();
    public Task<JsonElement> BarriersInBoxAsync(MapBox box, int? limit, CancellationToken ct) => throw Off();
    public Task<IReadOnlyList<LakeMapRow>> ListMapsAsync(string lakeId, CancellationToken ct) => throw Off();
    public Task<long?> MapFileSizeAsync(string lakeId, int mapId, CancellationToken ct) => throw Off();
    public Task<byte[]?> MapFilePartAsync(string lakeId, int mapId, long offset, int length, CancellationToken ct) =>
        throw Off();
    public Task<LakeMapWriteResult> InsertMapAsync(string lakeId, LakeMapRecord record, CancellationToken ct) => throw Off();
    public Task<string> UpdateMapAsync(string lakeId, int mapId, LakeMapRecord record, CancellationToken ct) => throw Off();
    public Task<bool> DeleteMapAsync(string lakeId, int mapId, CancellationToken ct) => throw Off();
    public Task<IReadOnlyList<LakeDocumentRow>> ListDocumentsAsync(string lakeId, CancellationToken ct) => throw Off();
    public Task<byte[]?> DocumentFilePartAsync(string lakeId, int documentId, long offset, int length,
        CancellationToken ct) => throw Off();
    public Task<LakeDocumentWriteResult> InsertDocumentAsync(string lakeId, LakeDocumentRecord record,
        CancellationToken ct) => throw Off();
    public Task<bool> DeleteDocumentAsync(string lakeId, int documentId, CancellationToken ct) => throw Off();
    public Task<IReadOnlyList<RegulationZoneRow>> ListRegulationZonesAsync(string? country, string? state,
        CancellationToken ct) => throw Off();
    public Task<JsonElement?> RegulationZoneAsync(int zoneId, CancellationToken ct) => throw Off();
    public Task<IReadOnlyList<RegulationZoneRow>> RegulationZonesAtAsync(string? country, string? state, double lon,
        double lat, CancellationToken ct) => throw Off();
    public Task<IReadOnlyList<RegulationZoneOverlap>?> RegulationZoneOverlapsAsync(int zoneId, CancellationToken ct) =>
        throw Off();
    public Task<RegulationZoneWriteResult> InsertRegulationZoneAsync(RegulationZoneRecord record, CancellationToken ct) =>
        throw Off();
    public Task<string> UpdateRegulationZoneAsync(int zoneId, RegulationZoneRecord record, CancellationToken ct) =>
        throw Off();
    public Task<bool> DeleteRegulationZoneAsync(int zoneId, CancellationToken ct) => throw Off();
    public Task<IReadOnlyList<MapZoneRow>> ListMapZonesAsync(MapZoneFilter filter, CancellationToken ct) =>
        throw Off();
    public Task<JsonElement?> MapZoneAsync(int zoneId, CancellationToken ct) => throw Off();
    public Task<IReadOnlyList<MapZoneRow>> MapZonesAtAsync(string? country, string? level, double lon, double lat,
        CancellationToken ct) => throw Off();
    public Task<MapZoneWriteResult> InsertMapZoneAsync(MapZoneRecord record, CancellationToken ct) => throw Off();
    public Task<string> UpdateMapZoneAsync(int zoneId, MapZoneRecord record, CancellationToken ct) => throw Off();
    public Task<bool> DeleteMapZoneAsync(int zoneId, CancellationToken ct) => throw Off();
    public Task PingAsync(CancellationToken ct) => throw Off();
}
