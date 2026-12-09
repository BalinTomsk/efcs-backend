using System.Globalization;
using System.Text;
using System.Text.Json;

namespace EnvMap.Maps;

/// <summary>
/// Reads the shape of a regulation zone from GeoJSON and writes it back as one compact <c>Polygon</c> or
/// <c>MultiPolygon</c> geometry, the input of <c>sp_regulation_zone_insert</c> / <c>_update</c>. Accepted: a
/// Polygon or MultiPolygon geometry, a Feature with one, or a FeatureCollection whose features are all polygons
/// (they become one MultiPolygon). Positions are [longitude, latitude] in degrees (WGS 84); a third value (height) is
/// dropped and an open ring is closed. The structure is checked here so a bad shape is a 400 before the database; the
/// database still refuses a self-intersecting shape (<c>invalid_shape</c>).
/// </summary>
public static class RegulationZoneShape
{
    /// <summary>Converts <paramref name="geometry"/> (a GeoJSON object, or a string that holds one) to compact geometry
    /// JSON; throws <see cref="EnvmapRequestException"/> with the reason when it is not a polygon shape.</summary>
    public static string ToGeometryJson(JsonElement geometry, int maxCharacters)
    {
        JsonElement root = geometry;
        if (geometry.ValueKind == JsonValueKind.String)
        {
            try
            {
                root = JsonDocument.Parse(geometry.GetString()!).RootElement;
            }
            catch (JsonException)
            {
                throw new EnvmapRequestException("geometry must be GeoJSON (an object, or a string that holds one)");
            }
        }
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new EnvmapRequestException("geometry must be a GeoJSON Polygon, MultiPolygon, Feature or FeatureCollection");
        }

        List<List<List<(double Lon, double Lat)>>> polygons = [];
        Collect(root, polygons, allowCollection: true);
        if (polygons.Count == 0)
        {
            throw new EnvmapRequestException("geometry has no polygon");
        }

        var json = new StringBuilder();
        json.Append(polygons.Count == 1 ? """{"type":"Polygon","coordinates":""" : """{"type":"MultiPolygon","coordinates":[""");
        for (int p = 0; p < polygons.Count; p++)
        {
            if (p > 0)
            {
                json.Append(',');
            }
            AppendPolygon(json, polygons[p]);
        }
        json.Append(polygons.Count == 1 ? "}" : "]}");
        if (json.Length > maxCharacters)
        {
            throw new EnvmapRequestException($"the shape must be at most {maxCharacters} characters of GeoJSON; simplify it");
        }
        return json.ToString();
    }

    private static void Collect(JsonElement node, List<List<List<(double, double)>>> polygons, bool allowCollection)
    {
        string type = node.TryGetProperty("type", out JsonElement t) && t.ValueKind == JsonValueKind.String
            ? t.GetString()!
            : throw new EnvmapRequestException("geometry needs a GeoJSON \"type\"");
        switch (type)
        {
            case "Polygon":
                polygons.Add(Polygon(Coordinates(node)));
                break;
            case "MultiPolygon":
                JsonElement multi = Coordinates(node);
                foreach (JsonElement polygon in Array(multi, "MultiPolygon coordinates"))
                {
                    polygons.Add(Polygon(polygon));
                }
                break;
            case "Feature":
                if (!node.TryGetProperty("geometry", out JsonElement g) || g.ValueKind != JsonValueKind.Object)
                {
                    throw new EnvmapRequestException("the Feature has no geometry");
                }
                Collect(g, polygons, allowCollection: false);
                break;
            case "FeatureCollection" when allowCollection:
                if (!node.TryGetProperty("features", out JsonElement features) || features.ValueKind != JsonValueKind.Array)
                {
                    throw new EnvmapRequestException("the FeatureCollection has no features array");
                }
                foreach (JsonElement feature in features.EnumerateArray())
                {
                    if (feature.ValueKind != JsonValueKind.Object
                        || !feature.TryGetProperty("type", out JsonElement ft) || ft.GetString() != "Feature")
                    {
                        throw new EnvmapRequestException("every item of features must be a Feature");
                    }
                    Collect(feature, polygons, allowCollection: false);
                }
                break;
            default:
                throw new EnvmapRequestException(
                    $"geometry type {type} is not a zone shape: use Polygon, MultiPolygon, Feature or FeatureCollection");
        }
    }

    private static JsonElement Coordinates(JsonElement node) =>
        node.TryGetProperty("coordinates", out JsonElement c) && c.ValueKind == JsonValueKind.Array
            ? c
            : throw new EnvmapRequestException("geometry needs a \"coordinates\" array");

    private static JsonElement.ArrayEnumerator Array(JsonElement node, string what) =>
        node.ValueKind == JsonValueKind.Array
            ? node.EnumerateArray()
            : throw new EnvmapRequestException($"{what} must be an array");

    private static List<List<(double, double)>> Polygon(JsonElement polygon)
    {
        List<List<(double, double)>> rings = [];
        foreach (JsonElement ring in Array(polygon, "a polygon"))
        {
            List<(double Lon, double Lat)> positions = [];
            foreach (JsonElement position in Array(ring, "a ring"))
            {
                positions.Add(Position(position));
            }
            if (positions.Count > 0 && positions[0] != positions[^1])
            {
                positions.Add(positions[0]);
            }
            if (positions.Count < 4)
            {
                throw new EnvmapRequestException("every ring needs at least 3 different positions");
            }
            rings.Add(positions);
        }
        return rings.Count > 0 ? rings : throw new EnvmapRequestException("a polygon needs an outer ring");
    }

    private static (double, double) Position(JsonElement position)
    {
        if (position.ValueKind != JsonValueKind.Array || position.GetArrayLength() < 2
            || position[0].ValueKind != JsonValueKind.Number || position[1].ValueKind != JsonValueKind.Number)
        {
            throw new EnvmapRequestException("a position must be [longitude, latitude]");
        }
        double lon = position[0].GetDouble(), lat = position[1].GetDouble();
        return lon is >= -180 and <= 180 && lat is >= -90 and <= 90
            ? (lon, lat)
            : throw new EnvmapRequestException("a position must be [longitude -180..180, latitude -90..90]");
    }

    private static void AppendPolygon(StringBuilder json, List<List<(double Lon, double Lat)>> rings)
    {
        json.Append('[');
        for (int r = 0; r < rings.Count; r++)
        {
            json.Append(r > 0 ? ",[" : "[");
            for (int i = 0; i < rings[r].Count; i++)
            {
                (double lon, double lat) = rings[r][i];
                json.Append(i > 0 ? ",[" : "[").Append(lon.ToString("R", CultureInfo.InvariantCulture)).Append(',')
                    .Append(lat.ToString("R", CultureInfo.InvariantCulture)).Append(']');
            }
            json.Append(']');
        }
        json.Append(']');
    }
}
