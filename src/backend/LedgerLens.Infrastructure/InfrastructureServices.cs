using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LedgerLens.Infrastructure;

public static class InfrastructureServices
{
    public static IServiceCollection AddLedgerLensInfrastructure(this IServiceCollection services)
    {
        services.AddDbContext<LedgerLensDbContext>((provider, options) =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>();
            options.UseNpgsql(
                configuration.GetConnectionString("LedgerLens"),
                postgres => postgres.CommandTimeout(3));
        });

        services.AddHealthChecks().AddCheck<PostgreSqlReadinessCheck>(
            "postgresql",
            tags: ["ready"],
            timeout: TimeSpan.FromSeconds(5));

        return services;
    }
}
