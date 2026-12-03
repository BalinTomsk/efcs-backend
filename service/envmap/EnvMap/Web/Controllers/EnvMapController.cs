using System.Text.Json;
using EnvMap.Configuration;
using EnvMap.Maps;
using EnvMap.Status;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace EnvMap.Web.Controllers;

/// <summary>
/// The envmap API: the map layers of <c>Resources/wfRiverViewer.aspx</c> (water-body contours from <c>Lake_Shape</c>,
/// dams, waterfalls) and the attachments of <c>Editor/LakeMap.aspx</c> (<c>lake_map</c>, read and write).
/// <para><strong>Internal.</strong> docapi is the only caller (frontend → cproxy → docapi → here). The host port is bound
/// to localhost + the csnode VPC address; cproxy never routes <c>/api/v1/envmap/</c>. Writes trust their caller: docapi
/// checks the admin role first.</para>
/// <para>Inputs are checked here first, so a bad value is a 400 and never a database fault that counts against the
/// breaker.</para>
/// </summary>
[ApiController]
[Route("api/v1/envmap")]
[Produces("application/json")]
public sealed class EnvMapController : ControllerBase
{
    internal const int MaxDetail = 100_000;
    internal const int MaxLimit = 2000;
    internal const int MaxTextLength = 255;

    /// <summary>Bytes per database read of a file. MySqlConnector holds a whole row in memory, so a file read in one
    /// piece needs its full size (plus copies) in the 160 MB container: a 27 MB map killed the service. 2 MiB parts
    /// take about 5 ms each on mysql-local.</summary>
    internal const int FilePartBytes = 2 * 1024 * 1024;

    private readonly IEnvmapStore _store;
    private readonly EnvMapOptions _options;
    private readonly ServiceActivity? _activity;

    public EnvMapController(IEnvmapStore store, IOptions<EnvMapOptions> options, ServiceActivity? activity = null)
    {
        _store = store;
        _options = options.Value;
        _activity = activity;
    }

    // ---- wfRiverViewer layers -----------------------------------------------------------------------------------

    /// <summary><c>GET /lake/{lakeId}/shapes?detail=</c>: the water body's contours as a GeoJSON FeatureCollection;
    /// empty <c>features</c> when it has none. <c>detail</c> ≈ vertices to keep (omit = as stored).</summary>
    [HttpGet("lake/{lakeId}/shapes")]
    public async Task<ApiResponse<JsonElement>> LakeShapes(string lakeId, [FromQuery] int? detail, CancellationToken ct)
    {
        Record("lake shapes");
        string lake = LakeId(lakeId);
        if (detail is < 1 or > MaxDetail)
        {
            throw new EnvmapRequestException($"detail must be 1..{MaxDetail}");
        }
        JsonElement? shapes = await _store.LakeShapesAsync(lake, detail, ct);
        return ApiResponse<JsonElement>.Ok(shapes ?? EmptyCollection(lake));
    }

    /// <summary><c>GET /shapes?west=&amp;south=&amp;east=&amp;north=&amp;zoom=&amp;limit=</c>: the map-tile read.</summary>
    [HttpGet("shapes")]
    public async Task<ApiResponse<JsonElement>> ShapesInBox([FromQuery] double? west, [FromQuery] double? south,
        [FromQuery] double? east, [FromQuery] double? north, [FromQuery] int? zoom, [FromQuery] int? limit,
        CancellationToken ct)
    {
        Record("shapes box");
        MapBox box = MapBox.Parse(west, south, east, north);
        if (zoom is null or < 0 or > 22)
        {
            throw new EnvmapRequestException("zoom is required, 0..22");
        }
        return ApiResponse<JsonElement>.Ok(await _store.ShapesInBoxAsync(box, zoom.Value, Limit(limit), ct));
    }

    /// <summary><c>GET /lake/{lakeId}/barriers</c>: <c>{lakeId, waterfalls:[…], dams:[…]}</c>.</summary>
    [HttpGet("lake/{lakeId}/barriers")]
    public async Task<ApiResponse<JsonElement>> LakeBarriers(string lakeId, CancellationToken ct)
    {
        Record("lake barriers");
        return ApiResponse<JsonElement>.Ok(await _store.LakeBarriersAsync(LakeId(lakeId), ct));
    }

    /// <summary><c>GET /barriers?west=&amp;south=&amp;east=&amp;north=&amp;limit=</c>: dams and waterfalls as GeoJSON points.</summary>
    [HttpGet("barriers")]
    public async Task<ApiResponse<JsonElement>> BarriersInBox([FromQuery] double? west, [FromQuery] double? south,
        [FromQuery] double? east, [FromQuery] double? north, [FromQuery] int? limit, CancellationToken ct)
    {
        Record("barriers box");
        MapBox box = MapBox.Parse(west, south, east, north);
        return ApiResponse<JsonElement>.Ok(await _store.BarriersInBoxAsync(box, Limit(limit), ct));
    }

    // ---- LakeMap attachments (CRUD) -----------------------------------------------------------------------------

    /// <summary><c>GET /lake/{lakeId}/maps</c>: every attachment, oldest first, without bytes.</summary>
    [HttpGet("lake/{lakeId}/maps")]
    public async Task<ApiResponse<IReadOnlyList<LakeMapItem>>> ListMaps(string lakeId, CancellationToken ct)
    {
        Record("map list");
        IReadOnlyList<LakeMapRow> rows = await _store.ListMapsAsync(LakeId(lakeId), ct);
        return ApiResponse<IReadOnlyList<LakeMapItem>>.Ok(rows.Select(LakeMapItem.From).ToList());
    }

    /// <summary><c>GET /lake/{lakeId}/maps/{mapId}</c>: one attachment; 404 when it is not one of this water body.</summary>
    [HttpGet("lake/{lakeId}/maps/{mapId:int}")]
    public async Task<ApiResponse<LakeMapItem>> GetMap(string lakeId, int mapId, CancellationToken ct)
    {
        Record("map get");
        return ApiResponse<LakeMapItem>.Ok(LakeMapItem.From(await FindAsync(LakeId(lakeId), mapId, ct)));
    }

    /// <summary><c>GET /lake/{lakeId}/maps/{mapId}/file</c>: the stored bytes; images and PDF inline, other formats
    /// as a download with the original file name. 404 for a link entry or an unknown id. The bytes are read and sent in
    /// <see cref="FilePartBytes"/> parts, so memory use does not grow with the file size.</summary>
    [HttpGet("lake/{lakeId}/maps/{mapId:int}/file")]
    [Produces("application/octet-stream", "application/json")]
    public async Task MapFile(string lakeId, int mapId, CancellationToken ct)
    {
        Record("map file");
        string lake = LakeId(lakeId);
        LakeMapRow row = await FindAsync(lake, mapId, ct);
        long? fileSize = await _store.MapFileSizeAsync(lake, mapId, ct);
        if (fileSize is not > 0)
        {
            throw new EnvmapNotFoundException($"Attachment {mapId} has no file");
        }
        (string contentType, bool inline) = MapFileTypes.ContentTypeOf(row.Label);
        Response.ContentType = contentType;
        Response.ContentLength = fileSize;
        if (!inline)
        {
            string fileName = string.IsNullOrWhiteSpace(row.Label)
                ? $"lakemap-{mapId}.{MapFileTypes.Extension(row.Label)}"
                : row.Label;
            var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(fileName);
            Response.Headers.ContentDisposition = disposition.ToString();
        }
        // Errors before the first write still become a JSON 404/503: the response has not started yet.
        long offset = 0;
        while (offset < fileSize)
        {
            int partLength = (int)Math.Min(FilePartBytes, fileSize.Value - offset);
            byte[]? part = await _store.MapFilePartAsync(lake, mapId, offset, partLength, ct);
            if (part is null || part.Length != partLength)
            {
                // The file was replaced or deleted while it was sent. Stop: a short body under the old
                // Content-Length must not look complete to the client.
                if (!Response.HasStarted)
                {
                    throw new EnvmapNotFoundException($"Attachment {mapId} changed while it was read");
                }
                HttpContext.Abort();
                return;
            }
            await Response.Body.WriteAsync(part, ct);
            offset += partLength;
        }
    }

    /// <summary><c>POST /lake/{lakeId}/maps</c>: add a file or a link → 201 <c>created</c>, or 200 <c>existing</c>
    /// when the same file/link is already attached (its id is returned).</summary>
    [HttpPost("lake/{lakeId}/maps")]
    public async Task<IActionResult> CreateMap(string lakeId, [FromBody] LakeMapWriteRequest? request, CancellationToken ct)
    {
        Record("map create");
        string lake = LakeId(lakeId);
        LakeMapRecord record = Validate(request, existing: null);
        LakeMapWriteResult result = await _store.InsertMapAsync(lake, record, ct);
        var body = ApiResponse<LakeMapWriteResponse>.Ok(new LakeMapWriteResponse(lake, result.Id, result.Status));
        return result.Status == "created" ? StatusCode(StatusCodes.Status201Created, body) : Ok(body);
    }

    /// <summary><c>PUT /lake/{lakeId}/maps/{mapId}</c>: replace the fields; no <c>data</c> keeps the stored file.
    /// 404 unknown id, 409 when the result equals another attachment of the water body.</summary>
    [HttpPut("lake/{lakeId}/maps/{mapId:int}")]
    public async Task<ApiResponse<LakeMapWriteResponse>> UpdateMap(string lakeId, int mapId,
        [FromBody] LakeMapWriteRequest? request, CancellationToken ct)
    {
        Record("map update");
        string lake = LakeId(lakeId);
        LakeMapRow existing = await FindAsync(lake, mapId, ct);
        LakeMapRecord record = Validate(request, existing);
        string status = await _store.UpdateMapAsync(lake, mapId, record, ct);
        return status switch
        {
            "updated" => ApiResponse<LakeMapWriteResponse>.Ok(new LakeMapWriteResponse(lake, mapId, status)),
            "duplicate" => throw new EnvmapConflictException(
                "The same file or link is already attached to this water body"),
            _ => throw new EnvmapNotFoundException($"No attachment {mapId} on water body {lake}"),
        };
    }

    /// <summary><c>DELETE /lake/{lakeId}/maps/{mapId}</c>: 404 when it is not one of this water body.</summary>
    [HttpDelete("lake/{lakeId}/maps/{mapId:int}")]
    public async Task<ApiResponse<LakeMapWriteResponse>> DeleteMap(string lakeId, int mapId, CancellationToken ct)
    {
        Record("map delete");
        string lake = LakeId(lakeId);
        return await _store.DeleteMapAsync(lake, mapId, ct)
            ? ApiResponse<LakeMapWriteResponse>.Ok(new LakeMapWriteResponse(lake, mapId, "deleted"))
            : throw new EnvmapNotFoundException($"No attachment {mapId} on water body {lake}");
    }

    /// <summary><c>GET /ping</c>: 200 when MySQL answers, else 503.</summary>
    [HttpGet("ping")]
    public async Task<ApiResponse<object>> Ping(CancellationToken ct)
    {
        _activity?.Record("envmap ping", request: false);
        await _store.PingAsync(ct);
        return ApiResponse<object>.Ok(new { mysql = "up" });
    }

    // ---- input checks -------------------------------------------------------------------------------------------

    private void Record(string action) => _activity?.Record(action);

    /// <summary>A water-body id is a GUID; envmap stores it lower case.</summary>
    internal static string LakeId(string? lakeId) =>
        Guid.TryParse(lakeId?.Trim(), out Guid id) && id != Guid.Empty
            ? id.ToString("D")
            : throw new EnvmapRequestException("lakeId must be a GUID");

    private static int? Limit(int? limit) =>
        limit is < 1 or > MaxLimit ? throw new EnvmapRequestException($"limit must be 1..{MaxLimit}") : limit;

    private static JsonElement EmptyCollection(string lakeId) => JsonSerializer.SerializeToElement(new
    {
        type = "FeatureCollection",
        lakeId,
        features = Array.Empty<object>(),
    });

    private async Task<LakeMapRow> FindAsync(string lake, int mapId, CancellationToken ct) =>
        (await _store.ListMapsAsync(lake, ct)).FirstOrDefault(r => r.Id == mapId)
        ?? throw new EnvmapNotFoundException($"No attachment {mapId} on water body {lake}");

    /// <summary>
    /// The rules of <c>LakeMap.aspx ButtonSubmit_Click</c>: a file wins over a link; a file needs an allowed extension
    /// and its category cannot be Link (then Image); without a file the entry is a Link (type 0, kind 4) and needs a URL.
    /// On update without data, a stored file stays a file (its new name must keep an allowed extension) and a link stays
    /// a link.
    /// </summary>
    internal LakeMapRecord Validate(LakeMapWriteRequest? request, LakeMapRow? existing)
    {
        if (request is null)
        {
            throw new EnvmapRequestException("request body is required");
        }
        int kindSelected = request.Kind ?? MapFileTypes.KindImage;
        if (!MapFileTypes.IsKnownKind(kindSelected))
        {
            throw new EnvmapRequestException("kind must be 1 (map), 2 (document), 4 (link) or 8 (image)");
        }
        string source = Text(request.Source, "source") ?? string.Empty;
        string author = Text(request.Author, "author") ?? string.Empty;
        string link = Text(request.Link, "link") ?? string.Empty;
        string? label = Text(request.Label, "label");
        string? location = Text(request.Location, "location");
        string? tag = Text(request.Tag, "tag");
        if (request.Lat is < -90 or > 90 || request.Lon is < -180 or > 180)
        {
            throw new EnvmapRequestException("lat must be -90..90 and lon -180..180");
        }
        if (link.Length > 0 && !(Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https"))
        {
            throw new EnvmapRequestException("link must be an http or https URL");
        }
        DateTime? stamp = request.Stamp is { } s
            ? (s.Kind == DateTimeKind.Local ? s.ToUniversalTime() : DateTime.SpecifyKind(s, DateTimeKind.Utc))
            : null;

        byte[]? file = Decode(request.Data);
        bool storedFile = existing is { Type: not null and not MapFileTypes.LinkType };
        if (file is not null || (existing is not null && storedFile))
        {
            int type = MapFileTypes.TypeOf(label) ?? throw new EnvmapRequestException(
                "label must be a file name with one of: " + string.Join(", ", MapFileTypes.AllowedExtensions));
            int kind = kindSelected == MapFileTypes.KindLink ? MapFileTypes.KindImage : kindSelected;
            return new LakeMapRecord(file, type, kind, source, author, link, label, location, request.Lat, request.Lon,
                tag, stamp);
        }
        if (link.Length == 0)
        {
            throw new EnvmapRequestException("give data (a base64 file) with a label, or a link");
        }
        return new LakeMapRecord(null, MapFileTypes.LinkType, MapFileTypes.KindLink, source, author, link, label,
            location, request.Lat, request.Lon, tag, stamp);
    }

    private byte[]? Decode(string? data)
    {
        if (string.IsNullOrEmpty(data))
        {
            return null;
        }
        if ((long)data.Length * 3 / 4 > _options.MaxFileBytes + 3)
        {
            throw new EnvmapRequestException($"the file must be at most {_options.MaxFileBytes} bytes");
        }
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(data);
        }
        catch (FormatException)
        {
            throw new EnvmapRequestException("data must be base64");
        }
        return bytes.Length == 0 || bytes.Length > _options.MaxFileBytes
            ? throw new EnvmapRequestException($"the file must be 1..{_options.MaxFileBytes} bytes")
            : bytes;
    }

    private static string? Text(string? value, string name)
    {
        string? trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return trimmed is { Length: > MaxTextLength }
            ? throw new EnvmapRequestException($"{name} must be at most {MaxTextLength} characters")
            : trimmed;
    }
}
