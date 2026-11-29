using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace LedgerLens.Infrastructure;

internal sealed class PostgreSqlReadinessCheck(LedgerLensDbContext database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database.Database.GetConnectionString()))
        {
            return HealthCheckResult.Unhealthy("PostgreSQL is not configured.");
        }

        try
        {
            await database.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (NpgsqlException)
        {
            return HealthCheckResult.Unhealthy("The PostgreSQL probe failed.");
        }
        catch (ArgumentException)
        {
            return HealthCheckResult.Unhealthy("The PostgreSQL configuration is invalid.");
        }
    }
}
