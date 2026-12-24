using EnvMap.Maps;

namespace EnvMap.Web;

/// <summary>
/// Sends a stored file in parts of <see cref="FilePartBytes"/>, so memory use does not grow with the file size.
/// MySqlConnector holds a whole row in memory: a file read in one piece needs its full size (plus copies) in the
/// 160 MB container; a 27 MB map killed the service (0.1.1). Used by the map and the document file routes.
/// </summary>
internal static class FilePartStreamer
{
    /// <summary>Bytes per database read. 2 MiB parts take about 5 ms each on mysql-local.</summary>
    internal const int FilePartBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Sets the headers and writes <paramref name="fileSize"/> bytes read by <paramref name="readPart"/>
    /// (offset, length → bytes, null when the file is gone). <paramref name="downloadFileName"/> null = inline.
    /// A file that changes while it is sent: 404 before the first write, else the connection is aborted, so a short
    /// body under the old Content-Length never looks complete to the client.
    /// </summary>
    internal static async Task SendAsync(HttpContext context, long fileSize, string contentType,
        string? downloadFileName, string what, Func<long, int, CancellationToken, Task<byte[]?>> readPart,
        CancellationToken ct)
    {
        HttpResponse response = context.Response;
        response.ContentType = contentType;
        response.ContentLength = fileSize;
        response.Headers.XContentTypeOptions = "nosniff";
        if (downloadFileName is not null)
        {
            var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(downloadFileName);
            response.Headers.ContentDisposition = disposition.ToString();
        }
        // Errors before the first write still become a JSON 404/503: the response has not started yet.
        long offset = 0;
        while (offset < fileSize)
        {
            int partLength = (int)Math.Min(FilePartBytes, fileSize - offset);
            byte[]? part = await readPart(offset, partLength, ct);
            if (part is null || part.Length != partLength)
            {
                if (!response.HasStarted)
                {
                    throw new EnvmapNotFoundException($"{what} changed while it was read");
                }
                context.Abort();
                return;
            }
            await response.Body.WriteAsync(part, ct);
            offset += partLength;
        }
    }
}
