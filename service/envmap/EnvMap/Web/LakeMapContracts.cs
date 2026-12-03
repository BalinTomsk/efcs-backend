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
