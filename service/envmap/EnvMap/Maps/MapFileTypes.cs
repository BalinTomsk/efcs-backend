namespace EnvMap.Maps;

/// <summary>
/// The file rules of the Editor "Maps" tab, ported from <c>fishfind-frontend/aspnet/Editor/LakeMap.aspx.cs</c>
/// (allowed extensions → <c>lake_map_type</c>, labels) and <c>Editor/HandlerImage.ashx.cs</c> (MIME type, inline or
/// download). Keep the three in step.
/// </summary>
public static class MapFileTypes
{
    /// <summary><c>lake_map_type</c> of an external link entry (no stored file).</summary>
    public const int LinkType = 0;

    /// <summary><c>lake_map_kind</c> editor categories.</summary>
    public const int KindMap = 1, KindDocument = 2, KindLink = 4, KindImage = 8;

    private static readonly Dictionary<string, int> TypeByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jpg"] = 1, ["jpeg"] = 1, ["png"] = 2, ["gif"] = 3, ["bmp"] = 4,
        ["tif"] = 5, ["tiff"] = 5, ["webp"] = 6, ["pdf"] = 8,
        ["doc"] = 9, ["docx"] = 9, ["xls"] = 10, ["xlsx"] = 10,
        ["kml"] = 20, ["kmz"] = 21, ["geojson"] = 22, ["json"] = 22, ["gpx"] = 23,
    };

    public static IReadOnlyCollection<string> AllowedExtensions => TypeByExtension.Keys;

    /// <summary>The lower-case extension of a file name without the dot, or "".</summary>
    public static string Extension(string? fileName)
    {
        string name = fileName ?? string.Empty;
        int dot = name.LastIndexOf('.');
        return dot >= 0 && dot < name.Length - 1 ? name[(dot + 1)..].ToLowerInvariant() : string.Empty;
    }

    /// <summary>The <c>lake_map_type</c> of an allowed file name, or null.</summary>
    public static int? TypeOf(string? fileName) =>
        TypeByExtension.TryGetValue(Extension(fileName), out int type) ? type : null;

    public static bool IsKnownKind(int kind) => kind is KindMap or KindDocument or KindLink or KindImage;

    public static string TypeName(int? type) => type switch
    {
        0 => "Link", 1 => "JPG", 2 => "PNG", 3 => "GIF", 4 => "BMP", 5 => "TIFF", 6 => "WEBP", 8 => "PDF",
        9 => "Word", 10 => "Excel", 20 => "KML", 21 => "KMZ", 22 => "GeoJSON", 23 => "GPX", _ => "File",
    };

    public static string KindName(int? kind) => kind switch
    {
        KindMap => "Map", KindDocument => "Document", KindImage => "Image", KindLink => "Link", _ => "",
    };

    /// <summary>MIME type and whether the browser may show the file inline (images, PDF) or must download it.</summary>
    public static (string ContentType, bool Inline) ContentTypeOf(string? fileName) => Extension(fileName) switch
    {
        "jpg" or "jpeg" => ("image/jpeg", true),
        "png" => ("image/png", true),
        "gif" => ("image/gif", true),
        "bmp" => ("image/bmp", true),
        "webp" => ("image/webp", true),
        "tif" or "tiff" => ("image/tiff", true),
        "pdf" => ("application/pdf", true),
        "kml" => ("application/vnd.google-earth.kml+xml", false),
        "kmz" => ("application/vnd.google-earth.kmz", false),
        "geojson" or "json" => ("application/geo+json", false),
        "gpx" => ("application/gpx+xml", false),
        "doc" => ("application/msword", false),
        "docx" => ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", false),
        "xls" => ("application/vnd.ms-excel", false),
        "xlsx" => ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", false),
        _ => ("application/octet-stream", false),
    };
}
