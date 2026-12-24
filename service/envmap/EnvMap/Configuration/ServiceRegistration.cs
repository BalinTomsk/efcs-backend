using EnvMap.Maps;
using EnvMap.Web;
using Microsoft.AspNetCore.Mvc;

namespace EnvMap.Configuration;

/// <summary>
/// Registers the envmap service. The database is <c>MYSQL_ENVMAP_URL</c> (+ <c>_USERNAME</c>/<c>_PASSWORD</c>); unset,
/// every <c>/api/v1/envmap/*</c> route answers 503 and <c>/health</c> still answers.
/// </summary>
public static class ServiceRegistration
{
    /// <returns><c>true</c> when the envmap database is configured.</returns>
    public static bool AddEnvMapServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<EnvMapOptions>(configuration.GetSection(EnvMapOptions.SectionName));

        string? mysqlUrl = configuration["MYSQL_ENVMAP_URL"];
        bool configured = !string.IsNullOrWhiteSpace(mysqlUrl);
        if (configured)
        {
            string connectionString = MySqlUrl.Build(mysqlUrl!,
                configuration["MYSQL_ENVMAP_USERNAME"], configuration["MYSQL_ENVMAP_PASSWORD"]);
            services.AddSingleton<EnvmapDbGuard>();
            services.AddSingleton<IEnvmapStore>(sp =>
                new MySqlEnvmapStore(connectionString, sp.GetRequiredService<EnvmapDbGuard>()));
        }
        else
        {
            services.AddSingleton<IEnvmapStore, UnconfiguredEnvmapStore>();
        }

        // A malformed body is our own 400 envelope, never ASP.NET's ProblemDetails; a non-nullable property is not
        // implicitly [Required]. PostConfigure: AddControllers registers its defaults after this method runs.
        services.PostConfigure<MvcOptions>(o => o.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true);
        services.PostConfigure<ApiBehaviorOptions>(o => o.InvalidModelStateResponseFactory = context =>
        {
            string message = context.ModelState
                .Where(e => e.Value?.Errors.Count > 0)
                .Select(e => $"{(string.IsNullOrEmpty(e.Key) ? "body" : e.Key)}: {e.Value!.Errors[0].ErrorMessage}")
                .FirstOrDefault() ?? "invalid request";
            return new BadRequestObjectResult(ApiResponse.Fail("invalid_request", message));
        });

        services.AddExceptionHandler<ApiExceptionHandler>();
        services.AddProblemDetails();
        return configured;
    }
}
