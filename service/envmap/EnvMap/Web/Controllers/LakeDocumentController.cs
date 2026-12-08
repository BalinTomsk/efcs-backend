using EnvMap.Configuration;
using EnvMap.Maps;
using EnvMap.Status;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace EnvMap.Web.Controllers;

/// <summary>
/// Documents of a water body (<c>lake_doc</c>): PDF, Word, OpenDocument text, RTF and plain-text formats
/// (<see cref="DocumentFileTypes"/>). List, one item, file bytes, add, delete.
/// <para><strong>Internal.</strong> docapi is the only caller (frontend → cproxy → docapi → here), as for the map
/// attachments of <see cref="EnvMapController"/>. Writes trust their caller: docapi checks the admin role first.</para>
/// <para>Inputs are checked here first, so a bad value is a 400 and never a database fault that counts against the
/// breaker.</para>
/// </summary>
[ApiController]
[Route("api/v1/envmap/lake/{lakeId}/documents")]
[Produces("application/json")]
public sealed class LakeDocumentController : ControllerBase
{
    internal const int MaxTextLength = 255;

    private readonly IEnvmapStore _store;
    private readonly EnvMapOptions _options;
    private readonly ServiceActivity? _activity;

    public LakeDocumentController(IEnvmapStore store, IOptions<EnvMapOptions> options, ServiceActivity? activity = null)
    {
        _store = store;
        _options = options.Value;
        _activity = activity;
    }

    /// <summary><c>GET /lake/{lakeId}/documents</c>: every document, oldest first, without bytes.</summary>
    [HttpGet("")]
    public async Task<ApiResponse<IReadOnlyList<LakeDocumentItem>>> ListDocuments(string lakeId, CancellationToken ct)
    {
        _activity?.Record("document list");
        IReadOnlyList<LakeDocumentRow> rows = await _store.ListDocumentsAsync(EnvMapController.LakeId(lakeId), ct);
        return ApiResponse<IReadOnlyList<LakeDocumentItem>>.Ok(rows.Select(LakeDocumentItem.From).ToList());
    }

    /// <summary><c>GET /lake/{lakeId}/documents/{documentId}</c>: one document; 404 when it is not one of this water
    /// body.</summary>
    [HttpGet("{documentId:int}")]
    public async Task<ApiResponse<LakeDocumentItem>> GetDocument(string lakeId, int documentId, CancellationToken ct)
    {
        _activity?.Record("document get");
        LakeDocumentRow row = await FindAsync(EnvMapController.LakeId(lakeId), documentId, ct);
        return ApiResponse<LakeDocumentItem>.Ok(LakeDocumentItem.From(row));
    }

    /// <summary><c>GET /lake/{lakeId}/documents/{documentId}/file</c>: the stored bytes; PDF and plain text inline,
    /// other formats as a download with the original file name. Sent in 2 MiB parts.</summary>
    [HttpGet("{documentId:int}/file")]
    [Produces("application/octet-stream", "application/json")]
    public async Task DocumentFile(string lakeId, int documentId, CancellationToken ct)
    {
        _activity?.Record("document file");
        string lake = EnvMapController.LakeId(lakeId);
        LakeDocumentRow row = await FindAsync(lake, documentId, ct);
        (string contentType, bool inline) = DocumentFileTypes.ContentTypeOf(row.Name);
        await FilePartStreamer.SendAsync(HttpContext, row.Size, contentType, inline ? null : row.Name,
            $"Document {documentId}",
            (offset, length, t) => _store.DocumentFilePartAsync(lake, documentId, offset, length, t), ct);
    }

    /// <summary><c>POST /lake/{lakeId}/documents</c>: add a document → 201 <c>created</c>, or 200 <c>existing</c>
    /// when the same file is already a document of this water body (its id is returned).</summary>
    [HttpPost("")]
    public async Task<IActionResult> CreateDocument(string lakeId, [FromBody] LakeDocumentWriteRequest? request,
        CancellationToken ct)
    {
        _activity?.Record("document create");
        string lake = EnvMapController.LakeId(lakeId);
        LakeDocumentRecord record = Validate(request);
        LakeDocumentWriteResult result = await _store.InsertDocumentAsync(lake, record, ct);
        var body = ApiResponse<LakeDocumentWriteResponse>.Ok(new LakeDocumentWriteResponse(lake, result.Id, result.Status));
        return result.Status == "created" ? StatusCode(StatusCodes.Status201Created, body) : Ok(body);
    }

    /// <summary><c>DELETE /lake/{lakeId}/documents/{documentId}</c>: 404 when it is not one of this water body.</summary>
    [HttpDelete("{documentId:int}")]
    public async Task<ApiResponse<LakeDocumentWriteResponse>> DeleteDocument(string lakeId, int documentId,
        CancellationToken ct)
    {
        _activity?.Record("document delete");
        string lake = EnvMapController.LakeId(lakeId);
        return await _store.DeleteDocumentAsync(lake, documentId, ct)
            ? ApiResponse<LakeDocumentWriteResponse>.Ok(new LakeDocumentWriteResponse(lake, documentId, "deleted"))
            : throw new EnvmapNotFoundException($"No document {documentId} on water body {lake}");
    }

    // ---- input checks -------------------------------------------------------------------------------------------

    private async Task<LakeDocumentRow> FindAsync(string lake, int documentId, CancellationToken ct) =>
        (await _store.ListDocumentsAsync(lake, ct)).FirstOrDefault(r => r.Id == documentId)
        ?? throw new EnvmapNotFoundException($"No document {documentId} on water body {lake}");

    /// <summary>
    /// A document needs a file name with an allowed extension (a path is cut to its last part) and base64 bytes whose
    /// content matches that format. Title, source and author are optional text of at most 255 characters.
    /// </summary>
    internal LakeDocumentRecord Validate(LakeDocumentWriteRequest? request)
    {
        if (request is null)
        {
            throw new EnvmapRequestException("request body is required");
        }
        string name = FileName(request.Name);
        byte[] file = Decode(request.Data);
        if (!DocumentFileTypes.ContentMatches(name, file))
        {
            throw new EnvmapRequestException(
                $"the file content is not {DocumentFileTypes.TypeName(name)} (text formats must be UTF-8)");
        }
        DateTime? stamp = request.Stamp is { } s
            ? (s.Kind == DateTimeKind.Local ? s.ToUniversalTime() : DateTime.SpecifyKind(s, DateTimeKind.Utc))
            : null;
        return new LakeDocumentRecord(file, name, Text(request.Title, "title"), Text(request.Source, "source"),
            Text(request.Author, "author"), stamp);
    }

    private static string FileName(string? value)
    {
        string name = (value ?? string.Empty).Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..].Trim();
        if (name.Length == 0)
        {
            throw new EnvmapRequestException("name (the file name) is required");
        }
        if (name.Length > MaxTextLength || name.Any(char.IsControl))
        {
            throw new EnvmapRequestException($"name must be at most {MaxTextLength} characters, without control characters");
        }
        return DocumentFileTypes.IsAllowed(name)
            ? name
            : throw new EnvmapRequestException(
                "name must be a file name with one of: " + string.Join(", ", DocumentFileTypes.AllowedExtensions));
    }

    private byte[] Decode(string? data)
    {
        if (string.IsNullOrEmpty(data))
        {
            throw new EnvmapRequestException("data (the file as base64) is required");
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
