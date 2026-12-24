using System.Text;

namespace EnvMap.Maps;

/// <summary>
/// The file rules of water-body documents (<c>lake_doc</c>): allowed extensions, MIME type, inline or download, and a
/// content check, so a file is what its name says. Formats: PDF, Word (doc, docx), OpenDocument text (odt), RTF and
/// plain-text formats (UTF-8). HTML and SVG are not allowed: a browser runs their scripts.
/// </summary>
public static class DocumentFileTypes
{
    private enum ContentRule
    {
        Pdf,
        OleCompound,
        Zip,
        Rtf,
        Utf8Text,
    }

    private sealed record FileFormat(string ContentType, bool Inline, ContentRule Rule);

    private static readonly Dictionary<string, FileFormat> FormatByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pdf"] = new("application/pdf", true, ContentRule.Pdf),
        ["doc"] = new("application/msword", false, ContentRule.OleCompound),
        ["docx"] = new("application/vnd.openxmlformats-officedocument.wordprocessingml.document", false, ContentRule.Zip),
        ["odt"] = new("application/vnd.oasis.opendocument.text", false, ContentRule.Zip),
        ["rtf"] = new("application/rtf", false, ContentRule.Rtf),
        ["txt"] = new("text/plain; charset=utf-8", true, ContentRule.Utf8Text),
        ["text"] = new("text/plain; charset=utf-8", true, ContentRule.Utf8Text),
        ["log"] = new("text/plain; charset=utf-8", true, ContentRule.Utf8Text),
        ["md"] = new("text/markdown; charset=utf-8", false, ContentRule.Utf8Text),
        ["markdown"] = new("text/markdown; charset=utf-8", false, ContentRule.Utf8Text),
        ["csv"] = new("text/csv; charset=utf-8", false, ContentRule.Utf8Text),
        ["tsv"] = new("text/tab-separated-values; charset=utf-8", false, ContentRule.Utf8Text),
        ["xml"] = new("application/xml; charset=utf-8", false, ContentRule.Utf8Text),
        ["json"] = new("application/json; charset=utf-8", false, ContentRule.Utf8Text),
        ["yaml"] = new("application/yaml; charset=utf-8", false, ContentRule.Utf8Text),
        ["yml"] = new("application/yaml; charset=utf-8", false, ContentRule.Utf8Text),
    };

    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();
    private static readonly byte[] OleMagic = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    private static readonly byte[] ZipMagic = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] RtfMagic = @"{\rtf"u8.ToArray();
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static IReadOnlyCollection<string> AllowedExtensions => FormatByExtension.Keys;

    public static bool IsAllowed(string? fileName) =>
        FormatByExtension.ContainsKey(MapFileTypes.Extension(fileName));

    /// <summary>A short format name for the editor list, e.g. "PDF", "Word", "Text".</summary>
    public static string TypeName(string? fileName) => MapFileTypes.Extension(fileName) switch
    {
        "pdf" => "PDF",
        "doc" or "docx" => "Word",
        "odt" => "OpenDocument",
        "rtf" => "RTF",
        "md" or "markdown" => "Markdown",
        "csv" => "CSV",
        "tsv" => "TSV",
        "xml" => "XML",
        "json" => "JSON",
        "yaml" or "yml" => "YAML",
        "txt" or "text" or "log" => "Text",
        _ => "File",
    };

    /// <summary>MIME type and whether the browser may show the file inline (PDF, plain text) or must download it.</summary>
    public static (string ContentType, bool Inline) ContentTypeOf(string? fileName) =>
        FormatByExtension.TryGetValue(MapFileTypes.Extension(fileName), out FileFormat? format)
            ? (format.ContentType, format.Inline)
            : ("application/octet-stream", false);

    /// <summary>
    /// True when the bytes match the format of the file name: the signature of PDF, OLE (doc), ZIP (docx, odt) and RTF
    /// files; for the text formats valid UTF-8 (a BOM is allowed) without NUL bytes.
    /// </summary>
    public static bool ContentMatches(string? fileName, byte[] file)
    {
        if (!FormatByExtension.TryGetValue(MapFileTypes.Extension(fileName), out FileFormat? format))
        {
            return false;
        }
        ReadOnlySpan<byte> bytes = file;
        return format.Rule switch
        {
            ContentRule.Pdf => bytes.StartsWith(PdfMagic),
            ContentRule.OleCompound => bytes.StartsWith(OleMagic),
            ContentRule.Zip => bytes.StartsWith(ZipMagic),
            ContentRule.Rtf => bytes.StartsWith(RtfMagic),
            ContentRule.Utf8Text => IsUtf8Text(bytes),
            _ => false,
        };
    }

    private static bool IsUtf8Text(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(Utf8Bom))
        {
            bytes = bytes[Utf8Bom.Length..];
        }
        if (bytes.IndexOf((byte)0) >= 0)
        {
            return false;
        }
        try
        {
            StrictUtf8.GetCharCount(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
