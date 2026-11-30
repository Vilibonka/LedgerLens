using System.Data;
using System.Diagnostics;
using LedgerLens.Domain;
using LedgerLens.Domain.Reconciliation;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerLens.Benchmarks;

internal static class CaptureBenchmark
{
    public static async Task<int> RunAsync(string path)
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("LEDGERLENS_TEST_CONNECTION")
            ?? throw new InvalidOperationException("Set LEDGERLENS_TEST_CONNECTION for the disposable loopback PostgreSQL instance."));
        if (connection.Host is not ("127.0.0.1" or "localhost") || connection.Username != "ledgerlens_runtime")
            throw new InvalidOperationException("Use the runtime role on the disposable loopback PostgreSQL instance.");
        var input = ReconciliationEvidence.Deserialize<CaptureInput>(await File.ReadAllTextAsync(path));
        if (input.Warmups < 1 || input.Samples < 3)
            throw new ArgumentException("Capture requires at least one warm-up and three samples.");

        var options = new DbContextOptionsBuilder<LedgerLensDbContext>()
            .UseNpgsql(connection.ConnectionString, postgres => postgres.CommandTimeout(3)).Options;
        var samples = new List<CaptureSample>();
        for (var index = 0; index < input.Warmups + input.Samples; index++)
        {
            await using var db = new LedgerLensDbContext(options);
            var started = Stopwatch.GetTimestamp();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
            var account = await db.BankAccounts.AsNoTracking().SingleAsync(value =>
                value.OrganizationId == input.OrganizationId && value.Id == input.BankAccountId && value.Currency == TryMoney.Currency);
            await FinancialRevision.ReadAsync(db, input.OrganizationId, CancellationToken.None);
            var snapshot = await ReconciliationQueries.CaptureAsync(db, account, input.Cutoff, CancellationToken.None)
                ?? throw new InvalidOperationException("The capture scope exceeds the production input bound.");
            await transaction.CommitAsync();
            var captureMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            started = Stopwatch.GetTimestamp();
            var json = ReconciliationEvidence.Serialize(snapshot);
            var snapshotHash = ReconciliationEvidence.Digest(json);
            var serializationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

            if (index >= input.Warmups)
                samples.Add(new(captureMs, serializationMs, System.Text.Encoding.UTF8.GetByteCount(json),
                    snapshot.Invoices.Length, snapshot.Transactions.Length, snapshotHash));
        }

        if (samples.Select(value => value.SnapshotHash).Distinct().Count() != 1)
            throw new InvalidOperationException("The financial snapshot changed between samples.");
        Console.WriteLine(ReconciliationEvidence.Serialize(new { input.Warmups, input.Samples, Readings = samples }));
        return 0;
    }

    private sealed record CaptureInput(Guid OrganizationId, Guid BankAccountId, DateOnly Cutoff, int Warmups, int Samples);
    private sealed record CaptureSample(double CaptureMs, double SerializeAndHashMs, int Utf8Bytes,
        int Invoices, int Transactions, string SnapshotHash);
}
