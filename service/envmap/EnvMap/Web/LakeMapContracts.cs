using EnvMap.Maps;

namespace EnvMap.Web;

/// <summary>
/// Body of <c>POST</c> / <c>PUT /api/v1/envmap/lake/{lakeId}/maps[/{mapId}]</c>, the fields of the Editor "Maps" tab.
/// A file entry carries <see cref="Data"/> (base64) and <see cref="Label"/> (the original file name, whose extension
/// sets the format); a link entry has no data and a non-blank <see cref="Link"/>. On PUT, no data keeps the stored file.
/// </summary>
public sealed record LakeMapWriteRequest(
    int? Kind,
    string? Source,
    string? Author,
    string? Link,
    string? Label,
    string? Location,
    double? Lat,
    double? Lon,
    string? Tag,
    DateTime? Stamp,
    string? Data);

/// <summary>One attachment as the API returns it (no bytes; <c>hasFile</c> says whether <c>/file</c> serves some).</summary>
public sealed record LakeMapItem(int Id, int? Type, string TypeName, int? Kind, string KindName, bool HasFile,
    string? Source, string? Author, string? Link, string? Label, string? Location, double? Lat, double? Lon,
    string? Tag, string? Stamp)
{
    public static LakeMapItem From(LakeMapRow row) => new(row.Id, row.Type, MapFileTypes.TypeName(row.Type), row.Kind,
        MapFileTypes.KindName(row.Kind), row.Type is not null && row.Type != MapFileTypes.LinkType, row.Source,
        row.Author, row.Link, row.Label, row.Location, row.Lat, row.Lon, row.Tag, row.Stamp);
}

/// <summary>Result of a write: the attachment id and <c>created</c> / <c>existing</c> / <c>updated</c> / <c>deleted</c>.</summary>
public sealed record LakeMapWriteResponse(string LakeId, int Id, string Status);

/// <summary>
/// Body of <c>POST /api/v1/envmap/lake/{lakeId}/documents</c>: <see cref="Name"/> is the original file name (its
/// extension sets the format, <see cref="DocumentFileTypes"/>), <see cref="Data"/> the file as base64.
/// </summary>
public sealed record LakeDocumentWriteRequest(
    string? Name,
    string? Data,
    string? Title,
    string? Source,
    string? Author,
    DateTime? Stamp);

/// <summary>One document as the API returns it (no bytes; <c>/file</c> serves them).</summary>
public sealed record LakeDocumentItem(int Id, string Name, string TypeName, string ContentType, long Size,
    string? Title, string? Source, string? Author, string? Stamp)
{
    public static LakeDocumentItem From(LakeDocumentRow row) => new(row.Id, row.Name,
        DocumentFileTypes.TypeName(row.Name), DocumentFileTypes.ContentTypeOf(row.Name).ContentType, row.Size,
        row.Title, row.Source, row.Author, row.Stamp);
}

/// <summary>Result of a document write: the document id and <c>created</c> / <c>existing</c> / <c>deleted</c>.</summary>
public sealed record LakeDocumentWriteResponse(string LakeId, int Id, string Status);

/// <summary>
/// Body of <c>POST /api/v1/envmap/zones</c> and <c>PATCH /api/v1/envmap/zones/{zoneId}</c>. <see cref="Geometry"/> is
/// GeoJSON (Polygon, MultiPolygon, Feature or FeatureCollection of polygons, [longitude, latitude]). On PATCH a missing
/// or null field keeps the stored value, and an empty <see cref="Name"/> / <see cref="Source"/> clears it.
/// </summary>
public sealed record RegulationZoneWriteRequest(
    string? Country,
    string? State,
    int? Zone,
    string? Name,
    string? Source,
    System.Text.Json.JsonElement? Geometry);

/// <summary>
/// Result of a zone write: the zone id and <c>created</c> / <c>updated</c> / <c>deleted</c>. After a create or update,
/// <see cref="Overlaps"/> lists the stored zones that share area with this one (any country: border waters, special
/// areas). Overlaps are allowed; this is a warning only. Left out after a delete, and when it could not be read.
/// </summary>
public sealed record RegulationZoneWriteResponse(int Id, string Status,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<RegulationZoneOverlap>? Overlaps = null);

/// <summary>
/// Body of <c>POST /api/v1/envmap/map-zones</c> and <c>PATCH /api/v1/envmap/map-zones/{zoneId}</c>. <see cref="Level"/>
/// is <c>country</c>, <c>state</c>, <c>region</c>, <c>county</c> or <c>municipality</c> and says which names are set:
/// country only; + state; + state + region; + state + county; + state + municipality (county optional). <see cref="Geometry"/> is GeoJSON as for
/// regulation zones. On PATCH a missing or null field keeps the stored value, and an empty string clears State, Region, County,
/// Municipality, Code, Name or Source.
/// </summary>
public sealed record MapZoneWriteRequest(
    string? Level,
    string? Country,
    string? State,
    string? Region,
    string? County,
    string? Municipality,
    string? Code,
    string? Name,
    string? Source,
    System.Text.Json.JsonElement? Geometry);

/// <summary>Result of a map-zone write: the area id and <c>created</c> / <c>updated</c> / <c>deleted</c>.</summary>
public sealed record MapZoneWriteResponse(int Id, string Status);
