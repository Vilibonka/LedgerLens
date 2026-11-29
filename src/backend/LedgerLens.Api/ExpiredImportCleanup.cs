using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Ingestion;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Api;

internal sealed class ExpiredImportCleanup(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ExpiredImportCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
                await db.ExpiredPreviews(clock.GetUtcNow()).ExecuteDeleteAsync(stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning("Expired import preview cleanup failed. It will be retried on the next interval.");
            }
        }
    }
}
