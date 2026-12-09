using System.Text.Json;
using System.Text.RegularExpressions;
using EnvMap.Configuration;
using EnvMap.Maps;
using EnvMap.Status;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace EnvMap.Web.Controllers;

/// <summary>
/// Regulation zones (<c>regulation_zone</c>): the boundary polygon of one fishing-regulation zone per country, state /
/// province and zone number (the number stored in MSSQL <c>dbo.Tributaries.zone</c>). List, one zone with its shape,
/// create, update, delete.
/// <para><strong>Internal.</strong> docapi is the only caller and lets only admins through (all five routes). Writes
/// trust their caller.</para>
/// <para>Inputs are checked here first, so a bad value is a 400 and never a database fault that counts against the
/// breaker.</para>
/// </summary>
[ApiController]
[Route("api/v1/envmap/zones")]
[Produces("application/json")]
public sealed partial class RegulationZoneController : ControllerBase
{
    internal const int MaxZone = 9999;
    internal const int MaxTextLength = 255;

    private readonly IEnvmapStore _store;
    private readonly EnvMapOptions _options;
    private readonly ServiceActivity? _activity;

    public RegulationZoneController(IEnvmapStore store, IOptions<EnvMapOptions> options, ServiceActivity? activity = null)
    {
        _store = store;
        _options = options.Value;
        _activity = activity;
    }

    /// <summary><c>GET /zones?country=CA&amp;state=ON</c>: the zones, ordered by country, state, zone, without the
    /// shape. Both filters are optional; <c>state</c> needs <c>country</c>.</summary>
    [HttpGet("")]
    public async Task<ApiResponse<IReadOnlyList<RegulationZoneRow>>> ListZones([FromQuery] string? country,
        [FromQuery] string? state, CancellationToken ct)
    {
        _activity?.Record("zone list");
        string? c = Country(country, required: false);
        string? s = State(state, required: false);
        if (s is not null && c is null)
        {
            throw new EnvmapRequestException("state needs country");
        }
        return ApiResponse<IReadOnlyList<RegulationZoneRow>>.Ok(await _store.ListRegulationZonesAsync(c, s, ct));
    }

    /// <summary><c>GET /zones/at?lon=&amp;lat=[&amp;country=&amp;state=]</c>: every zone whose shape contains the point,
    /// ordered by country, state, zone, without shapes. Zones may overlap (border waters, special areas), so the list
    /// can hold several, of one or both countries; give the point's country / state to keep one jurisdiction's.</summary>
    [HttpGet("at")]
    public async Task<ApiResponse<IReadOnlyList<RegulationZoneRow>>> ZonesAt([FromQuery] double? lon,
        [FromQuery] double? lat, [FromQuery] string? country, [FromQuery] string? state, CancellationToken ct)
    {
        _activity?.Record("zones at point");
        if (lon is null || lat is null)
        {
            throw new EnvmapRequestException("lon and lat are required");
        }
        if (lon is < -180 or > 180 || lat is < -90 or > 90 || double.IsNaN(lon.Value) || double.IsNaN(lat.Value))
        {
            throw new EnvmapRequestException("lon must be -180..180 and lat -90..90");
        }
        string? c = Country(country, required: false);
        string? s = State(state, required: false);
        if (s is not null && c is null)
        {
            throw new EnvmapRequestException("state needs country");
        }
        return ApiResponse<IReadOnlyList<RegulationZoneRow>>.Ok(
            await _store.RegulationZonesAtAsync(c, s, lon.Value, lat.Value, ct));
    }

    /// <summary><c>GET /zones/{zoneId}</c>: one zone as a GeoJSON Feature with its shape; 404 when unknown.</summary>
    [HttpGet("{zoneId:int}")]
    public async Task<ApiResponse<JsonElement>> GetZone(int zoneId, CancellationToken ct)
    {
        _activity?.Record("zone get");
        JsonElement? zone = await _store.RegulationZoneAsync(ZoneId(zoneId), ct);
        return ApiResponse<JsonElement>.Ok(zone ?? throw NotFound(zoneId));
    }

    /// <summary><c>POST /zones</c>: 201 <c>created</c>; 409 when the zone of this country and state is already stored
    /// (update it instead); 400 for a shape the database finds invalid (for example self-intersecting).</summary>
    [HttpPost("")]
    public async Task<IActionResult> CreateZone([FromBody] RegulationZoneWriteRequest? request, CancellationToken ct)
    {
        _activity?.Record("zone create");
        if (request is null)
        {
            throw new EnvmapRequestException("request body is required");
        }
        if (request.Geometry is null || request.Geometry.Value.ValueKind == JsonValueKind.Null)
        {
            throw new EnvmapRequestException("geometry (the zone shape as GeoJSON) is required");
        }
        var record = new RegulationZoneRecord(Country(request.Country, required: true),
            State(request.State, required: true), Zone(request.Zone, required: true), Text(request.Name, "name"),
            Text(request.Source, "source"), Shape(request.Geometry));
        RegulationZoneWriteResult result = await _store.InsertRegulationZoneAsync(record, ct);
        return result.Status switch
        {
            "created" => StatusCode(StatusCodes.Status201Created, ApiResponse<RegulationZoneWriteResponse>.Ok(
                new RegulationZoneWriteResponse(result.Id!.Value, "created", await OverlapsAsync(result.Id.Value, ct)))),
            "duplicate" => throw new EnvmapConflictException(
                $"Zone {record.Zone} of {record.Country} {record.State} is already stored as id {result.Id}; update it instead"),
            _ => throw InvalidShape(),
        };
    }

    /// <summary><c>PATCH /zones/{zoneId}</c>: changes the given fields; 404 unknown, 409 when the new country / state /
    /// zone is another zone's, 400 for an invalid shape.</summary>
    [HttpPatch("{zoneId:int}")]
    public async Task<ApiResponse<RegulationZoneWriteResponse>> UpdateZone(int zoneId,
        [FromBody] RegulationZoneWriteRequest? request, CancellationToken ct)
    {
        _activity?.Record("zone update");
        int id = ZoneId(zoneId);
        if (request is null)
        {
            throw new EnvmapRequestException("request body is required");
        }
        var record = new RegulationZoneRecord(Country(request.Country, required: false),
            State(request.State, required: false), Zone(request.Zone, required: false), Patch(request.Name, "name"),
            Patch(request.Source, "source"), Shape(request.Geometry));
        if (record == new RegulationZoneRecord(null, null, null, null, null, null))
        {
            throw new EnvmapRequestException("give at least one of country, state, zone, name, source, geometry");
        }
        return await _store.UpdateRegulationZoneAsync(id, record, ct) switch
        {
            "updated" => ApiResponse<RegulationZoneWriteResponse>.Ok(
                new RegulationZoneWriteResponse(id, "updated", await OverlapsAsync(id, ct))),
            "not_found" => throw NotFound(id),
            "duplicate" => throw new EnvmapConflictException(
                "Another zone already has this country, state and zone number"),
            _ => throw InvalidShape(),
        };
    }

    /// <summary><c>DELETE /zones/{zoneId}</c>: 404 when unknown.</summary>
    [HttpDelete("{zoneId:int}")]
    public async Task<ApiResponse<RegulationZoneWriteResponse>> DeleteZone(int zoneId, CancellationToken ct)
    {
        _activity?.Record("zone delete");
        int id = ZoneId(zoneId);
        return await _store.DeleteRegulationZoneAsync(id, ct)
            ? ApiResponse<RegulationZoneWriteResponse>.Ok(new RegulationZoneWriteResponse(id, "deleted"))
            : throw NotFound(id);
    }

    /// <summary>The overlap warning after a write. The write is already done, so a failed read leaves the warning out
    /// (null) instead of turning the answer into a 503.</summary>
    private async Task<IReadOnlyList<RegulationZoneOverlap>?> OverlapsAsync(int zoneId, CancellationToken ct)
    {
        try
        {
            return await _store.RegulationZoneOverlapsAsync(zoneId, ct);
        }
        catch (EnvmapStoreUnavailableException)
        {
            return null;
        }
    }

    // ---- input checks -------------------------------------------------------------------------------------------

    private static EnvmapNotFoundException NotFound(int zoneId) => new($"No regulation zone {zoneId}");

    private static EnvmapRequestException InvalidShape() =>
        new("the shape is not a valid polygon (for example a ring crosses itself)");

    private static int ZoneId(int zoneId) =>
        zoneId > 0 ? zoneId : throw new EnvmapRequestException("zone id must be a positive integer");

    [GeneratedRegex("^[A-Za-z]{2}$")]
    private static partial Regex CountryPattern();

    [GeneratedRegex("^[A-Za-z0-9]{1,3}$")]
    private static partial Regex StatePattern();

    internal static string? Country(string? value, bool required)
    {
        string? trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is null)
        {
            return required ? throw new EnvmapRequestException("country (CA or US) is required") : null;
        }
        return CountryPattern().IsMatch(trimmed)
            ? trimmed.ToUpperInvariant()
            : throw new EnvmapRequestException("country must be a 2-letter code (CA, US)");
    }

    internal static string? State(string? value, bool required)
    {
        string? trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (trimmed is null)
        {
            return required ? throw new EnvmapRequestException("state (the province / state code, e.g. ON) is required") : null;
        }
        return StatePattern().IsMatch(trimmed)
            ? trimmed.ToUpperInvariant()
            : throw new EnvmapRequestException("state must be the province / state code, 1-3 letters or digits (ON, AL)");
    }

    private static int? Zone(int? value, bool required) => value switch
    {
        null when required => throw new EnvmapRequestException($"zone (the zone number 1..{MaxZone}) is required"),
        null => null,
        < 1 or > MaxZone => throw new EnvmapRequestException($"zone must be 1..{MaxZone}"),
        _ => value,
    };

    /// <summary>Create: blank is null.</summary>
    private static string? Text(string? value, string name)
    {
        string? trimmed = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return trimmed is { Length: > MaxTextLength } || trimmed?.Any(char.IsControl) == true
            ? throw new EnvmapRequestException($"{name} must be at most {MaxTextLength} characters, without control characters")
            : trimmed;
    }

    /// <summary>Update: null keeps the stored value, blank clears it (empty string to the procedure).</summary>
    private static string? Patch(string? value, string name) =>
        value is null ? null : Text(value, name) ?? string.Empty;

    private string? Shape(JsonElement? geometry) =>
        geometry is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } g
            ? RegulationZoneShape.ToGeometryJson(g, _options.MaxFileBytes)
            : null;
}
