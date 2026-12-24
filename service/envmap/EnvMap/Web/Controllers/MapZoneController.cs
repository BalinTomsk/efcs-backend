using System.Text.Json;
using EnvMap.Configuration;
using EnvMap.Maps;
using EnvMap.Status;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace EnvMap.Web.Controllers;

/// <summary>
/// Administrative areas (<c>map_zone</c>) that fishing regulations name: the boundary polygon of a country, a state /
/// province, a region, a county or a municipality. List, the areas at a point, one area with its shape, create, update, delete.
/// <para><strong>Internal.</strong> docapi is the only caller and lets only admins through (all six routes). Writes
/// trust their caller.</para>
/// <para>Inputs are checked here first, so a bad value is a 400 and never a database fault that counts against the
/// breaker.</para>
/// </summary>
[ApiController]
[Route("api/v1/envmap/map-zones")]
[Produces("application/json")]
public sealed class MapZoneController : ControllerBase
{
    internal const int MaxCountyLength = 100;
    internal const int MaxMunicipalityLength = 150;
    internal const int MaxCodeLength = 20;
    internal const int MaxTextLength = 255;
    internal const int MaxLimit = 5000;
    internal static readonly string[] Levels = ["country", "state", "region", "county", "municipality"];

    private readonly IEnvmapStore _store;
    private readonly EnvMapOptions _options;
    private readonly ServiceActivity? _activity;

    public MapZoneController(IEnvmapStore store, IOptions<EnvMapOptions> options, ServiceActivity? activity = null)
    {
        _store = store;
        _options = options.Value;
        _activity = activity;
    }

    /// <summary><c>GET /map-zones?country=&amp;state=&amp;level=&amp;county=&amp;q=&amp;limit=</c>: the areas, ordered by
    /// country, state, level, county, municipality, without the shape. Every filter is optional; <c>state</c> needs
    /// <c>country</c>, <c>county</c> needs <c>state</c>. <c>q</c> is part of the name, county or municipality;
    /// <c>limit</c> 1..5000 (default 500).</summary>
    [HttpGet("")]
    public async Task<ApiResponse<IReadOnlyList<MapZoneRow>>> ListZones([FromQuery] string? country,
        [FromQuery] string? state, [FromQuery] string? level, [FromQuery] string? county, [FromQuery] string? q,
        [FromQuery] int? limit, CancellationToken ct)
    {
        _activity?.Record("map zone list");
        string? c = RegulationZoneController.Country(country, required: false);
        string? s = RegulationZoneController.State(state, required: false);
        string? n = Text(county, "county", MaxCountyLength);
        if (s is not null && c is null)
        {
            throw new EnvmapRequestException("state needs country");
        }
        if (n is not null && s is null)
        {
            throw new EnvmapRequestException("county needs country and state");
        }
        if (limit is < 1 or > MaxLimit)
        {
            throw new EnvmapRequestException($"limit must be 1..{MaxLimit}");
        }
        var filter = new MapZoneFilter(c, s, Level(level, required: false), n,
            Text(q, "q", MaxMunicipalityLength), limit);
        return ApiResponse<IReadOnlyList<MapZoneRow>>.Ok(await _store.ListMapZonesAsync(filter, ct));
    }

    /// <summary><c>GET /map-zones/at?lon=&amp;lat=[&amp;country=&amp;level=]</c>: every area whose shape contains the
    /// point (its country, state, county, municipality, as stored), ordered from country down, without shapes.</summary>
    [HttpGet("at")]
    public async Task<ApiResponse<IReadOnlyList<MapZoneRow>>> ZonesAt([FromQuery] double? lon, [FromQuery] double? lat,
        [FromQuery] string? country, [FromQuery] string? level, CancellationToken ct)
    {
        _activity?.Record("map zones at point");
        if (lon is null || lat is null)
        {
            throw new EnvmapRequestException("lon and lat are required");
        }
        if (lon is < -180 or > 180 || lat is < -90 or > 90 || double.IsNaN(lon.Value) || double.IsNaN(lat.Value))
        {
            throw new EnvmapRequestException("lon must be -180..180 and lat -90..90");
        }
        return ApiResponse<IReadOnlyList<MapZoneRow>>.Ok(await _store.MapZonesAtAsync(
            RegulationZoneController.Country(country, required: false), Level(level, required: false), lon.Value,
            lat.Value, ct));
    }

    /// <summary><c>GET /map-zones/{zoneId}</c>: one area as a GeoJSON Feature with its shape; 404 when unknown.</summary>
    [HttpGet("{zoneId:int}")]
    public async Task<ApiResponse<JsonElement>> GetZone(int zoneId, CancellationToken ct)
    {
        _activity?.Record("map zone get");
        JsonElement? zone = await _store.MapZoneAsync(ZoneId(zoneId), ct);
        return ApiResponse<JsonElement>.Ok(zone ?? throw NotFound(zoneId));
    }

    /// <summary><c>POST /map-zones</c>: 201 <c>created</c>; 409 when this area is already stored (update it instead);
    /// 400 when the names do not fit the level, or for a shape the database finds invalid.</summary>
    [HttpPost("")]
    public async Task<IActionResult> CreateZone([FromBody] MapZoneWriteRequest? request, CancellationToken ct)
    {
        _activity?.Record("map zone create");
        if (request is null)
        {
            throw new EnvmapRequestException("request body is required");
        }
        if (request.Geometry is null || request.Geometry.Value.ValueKind == JsonValueKind.Null)
        {
            throw new EnvmapRequestException("geometry (the area shape as GeoJSON) is required");
        }
        var record = new MapZoneRecord(Level(request.Level, required: true),
            RegulationZoneController.Country(request.Country, required: true),
            RegulationZoneController.State(request.State, required: false),
            Text(request.Region, "region", MaxCountyLength),
            Text(request.County, "county", MaxCountyLength),
            Text(request.Municipality, "municipality", MaxMunicipalityLength),
            Text(request.Code, "code", MaxCodeLength), Text(request.Name, "name", MaxTextLength),
            Text(request.Source, "source", MaxTextLength), Shape(request.Geometry));
        CheckLevel(record);
        MapZoneWriteResult result = await _store.InsertMapZoneAsync(record, ct);
        return result.Status switch
        {
            "created" => StatusCode(StatusCodes.Status201Created,
                ApiResponse<MapZoneWriteResponse>.Ok(new MapZoneWriteResponse(result.Id!.Value, "created"))),
            "duplicate" => throw new EnvmapConflictException(
                $"This {record.Level} is already stored as id {result.Id}; update it instead"),
            "invalid_level" => throw InvalidLevel(),
            _ => throw InvalidShape(),
        };
    }

    /// <summary><c>PATCH /map-zones/{zoneId}</c>: changes the given fields; 404 unknown, 409 when the new names are
    /// another area's, 400 when the names no longer fit the level or for an invalid shape.</summary>
    [HttpPatch("{zoneId:int}")]
    public async Task<ApiResponse<MapZoneWriteResponse>> UpdateZone(int zoneId, [FromBody] MapZoneWriteRequest? request,
        CancellationToken ct)
    {
        _activity?.Record("map zone update");
        int id = ZoneId(zoneId);
        if (request is null)
        {
            throw new EnvmapRequestException("request body is required");
        }
        var record = new MapZoneRecord(Level(request.Level, required: false),
            RegulationZoneController.Country(request.Country, required: false),
            request.State is null ? null : RegulationZoneController.State(request.State, required: false) ?? string.Empty,
            Patch(request.Region, "region", MaxCountyLength),
            Patch(request.County, "county", MaxCountyLength),
            Patch(request.Municipality, "municipality", MaxMunicipalityLength),
            Patch(request.Code, "code", MaxCodeLength), Patch(request.Name, "name", MaxTextLength),
            Patch(request.Source, "source", MaxTextLength), Shape(request.Geometry));
        if (record == new MapZoneRecord(null, null, null, null, null, null, null, null, null, null))
        {
            throw new EnvmapRequestException(
                "give at least one of level, country, state, region, county, municipality, code, name, source, geometry");
        }
        return await _store.UpdateMapZoneAsync(id, record, ct) switch
        {
            "updated" => ApiResponse<MapZoneWriteResponse>.Ok(new MapZoneWriteResponse(id, "updated")),
            "not_found" => throw NotFound(id),
            "duplicate" => throw new EnvmapConflictException("Another area already has this level and these names"),
            "invalid_level" => throw InvalidLevel(),
            _ => throw InvalidShape(),
        };
    }

    /// <summary><c>DELETE /map-zones/{zoneId}</c>: 404 when unknown.</summary>
    [HttpDelete("{zoneId:int}")]
    public async Task<ApiResponse<MapZoneWriteResponse>> DeleteZone(int zoneId, CancellationToken ct)
    {
        _activity?.Record("map zone delete");
        int id = ZoneId(zoneId);
        return await _store.DeleteMapZoneAsync(id, ct)
            ? ApiResponse<MapZoneWriteResponse>.Ok(new MapZoneWriteResponse(id, "deleted"))
            : throw NotFound(id);
    }

    // ---- input checks -------------------------------------------------------------------------------------------

    private static EnvmapNotFoundException NotFound(int zoneId) => new($"No map zone {zoneId}");

    private static EnvmapRequestException InvalidShape() =>
        new("the shape is not a valid polygon (for example a ring crosses itself)");

    private static EnvmapRequestException InvalidLevel() =>
        new("the names do not fit the level: country = country only; state = + state; region = + state + region; " +
            "county = + state + county; municipality = + state + municipality (county optional)");

    private static int ZoneId(int zoneId) =>
        zoneId > 0 ? zoneId : throw new EnvmapRequestException("zone id must be a positive integer");

    private static string? Level(string? value, bool required)
    {
        string? trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
        if (trimmed is null)
        {
            return required ? throw new EnvmapRequestException("level (country, state, region, county or municipality) is required") : null;
        }
        return Levels.Contains(trimmed)
            ? trimmed
            : throw new EnvmapRequestException("level must be country, state, region, county or municipality");
    }

    /// <summary>On create the names must fit the level (the database checks it again, and on update).</summary>
    private static void CheckLevel(MapZoneRecord r)
    {
        bool ok = r.Level switch
        {
            "country" => r.State is null && r.Region is null && r.County is null && r.Municipality is null,
            "state" => r.State is not null && r.Region is null && r.County is null && r.Municipality is null,
            "region" => r.State is not null && r.Region is not null && r.County is null && r.Municipality is null,
            "county" => r.State is not null && r.Region is null && r.County is not null && r.Municipality is null,
            _ => r.State is not null && r.Region is null && r.Municipality is not null,
        };
        if (!ok)
        {
            throw InvalidLevel();
        }
    }

    /// <summary>Create: blank is null.</summary>
    private static string? Text(string? value, string name, int max)
    {
        string? trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return trimmed is not null && (trimmed.Length > max || trimmed.Any(char.IsControl))
            ? throw new EnvmapRequestException($"{name} must be at most {max} characters, without control characters")
            : trimmed;
    }

    /// <summary>Update: null keeps the stored value, blank clears it (empty string to the procedure).</summary>
    private static string? Patch(string? value, string name, int max) =>
        value is null ? null : Text(value, name, max) ?? string.Empty;

    private string? Shape(JsonElement? geometry) =>
        geometry is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } g
            ? RegulationZoneShape.ToGeometryJson(g, _options.MaxFileBytes)
            : null;
}
