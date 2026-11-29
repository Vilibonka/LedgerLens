using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace LedgerLens.Api;

internal static class HealthEndpoints
{
    public static void MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var health = endpoints.MapGroup("/health").WithTags("Health");

        health.MapGet("/live", (HealthCheckService checks, HttpContext context) =>
            ReportAsync(checks, _ => false, context))
            .WithName("GetLiveness")
            .WithSummary("Check whether the API is responsive.")
            .Produces<HealthResponse>();

        health.MapGet("/ready", (HealthCheckService checks, HttpContext context) =>
            ReportAsync(checks, check => check.Tags.Contains("ready"), context))
            .WithName("GetReadiness")
            .WithSummary("Check whether the API can query PostgreSQL.")
            .Produces<HealthResponse>()
            .Produces<HealthResponse>(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> ReportAsync(
        HealthCheckService service,
        Func<HealthCheckRegistration, bool> predicate,
        HttpContext context)
    {
        var report = await service.CheckHealthAsync(predicate, context.RequestAborted);
        context.Response.Headers.CacheControl = "no-store";
        var statusCode = report.Status == HealthStatus.Healthy
            ? StatusCodes.Status200OK
            : StatusCodes.Status503ServiceUnavailable;

        return Results.Json(new HealthResponse(report.Status.ToString()), statusCode: statusCode);
    }
}

internal sealed record HealthResponse(string Status);
