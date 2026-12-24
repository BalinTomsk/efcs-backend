using EnvMap.Maps;
using Microsoft.AspNetCore.Diagnostics;

namespace EnvMap.Web;

/// <summary>
/// Exceptions → the <see cref="ApiResponse{T}"/> error envelope: bad input 400, unknown id 404, duplicate 409, the
/// database down 503 with <c>Retry-After</c>, anything else a logged, generic 500.
/// </summary>
public sealed class ApiExceptionHandler : IExceptionHandler
{
    private readonly ILogger<ApiExceptionHandler> _logger;

    public ApiExceptionHandler(ILogger<ApiExceptionHandler> logger)
    {
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        (int status, string code, string message) = exception switch
        {
            EnvmapRequestException e => (StatusCodes.Status400BadRequest, "invalid_request", e.Message),
            BadHttpRequestException e => (e.StatusCode, "invalid_request", e.Message),
            EnvmapNotFoundException e => (StatusCodes.Status404NotFound, "not_found", e.Message),
            EnvmapConflictException e => (StatusCodes.Status409Conflict, "conflict", e.Message),
            EnvmapStoreUnavailableException => (StatusCodes.Status503ServiceUnavailable, "unavailable",
                "The envmap database is temporarily unavailable"),
            _ => (StatusCodes.Status500InternalServerError, "internal_error", "An unexpected error occurred"),
        };

        if (status == StatusCodes.Status500InternalServerError)
        {
            _logger.LogError(exception, "Unhandled error serving {Method} {Path}",
                httpContext.Request.Method, httpContext.Request.Path);
        }

        httpContext.Response.StatusCode = status;
        if (status == StatusCodes.Status503ServiceUnavailable)
        {
            httpContext.Response.Headers.RetryAfter = "30";
        }

        await httpContext.Response.WriteAsJsonAsync(ApiResponse.Fail(code, message), cancellationToken).ConfigureAwait(false);
        return true;
    }
}
