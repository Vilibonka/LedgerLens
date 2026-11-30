using System.Net.Http.Json;
using System.Text.Json;
using LedgerLens.Domain.Reconciliation;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static LedgerLens.Api.Tests.ReconciliationIntegrationTests;

namespace LedgerLens.Api.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class ReviewedReconciliationMigrationTests
{
    private const string M5 = "20261129194911_ReviewedReconciliationM5";
    private const string M4 = "20261129190603_DeterministicReconciliationM4";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UpgradeFromPopulatedM4PreservesPostingsBalancesAuditAndCanonicalEvidence()
    {
        var database = "ledgerlens_m5_upgrade_" + Guid.NewGuid().ToString("N");
        var adminSettings = Settings("LEDGERLENS_TEST_OWNER_CONNECTION");
        Assert.Equal("ledgerlens_owner", adminSettings.Username);
        adminSettings.Database = "postgres";
        await using var owner = new NpgsqlConnection(adminSettings.ConnectionString);
        await owner.OpenAsync(Ct);
        await ExecuteAsync(owner, $"""CREATE DATABASE "{database}" OWNER ledgerlens_migrator""", Ct);
        try
        {
            await ExecuteAsync(owner, $"""
                REVOKE CONNECT, TEMPORARY ON DATABASE "{database}" FROM PUBLIC;
                GRANT CONNECT ON DATABASE "{database}" TO ledgerlens_runtime;
                """, Ct);
            var migratorSettings = Settings("LEDGERLENS_TEST_MIGRATOR_CONNECTION");
            var runtimeSettings = Settings("LEDGERLENS_TEST_CONNECTION");
            migratorSettings.Database = database;
            runtimeSettings.Database = database;
            await using var migrator = new LedgerLensDbContext(new DbContextOptionsBuilder<LedgerLensDbContext>()
                .UseNpgsql(migratorSettings.ConnectionString).Options);
            await migrator.Database.ExecuteSqlRawAsync("REVOKE ALL ON SCHEMA public FROM PUBLIC; GRANT USAGE ON SCHEMA public TO ledgerlens_runtime", Ct);
            await migrator.GetService<IMigrator>().MigrateAsync(M4, Ct);
            Assert.Equal(M4, (await migrator.Database.GetAppliedMigrationsAsync(Ct)).Last());

            await using var app = new PostgreSqlApplication(runtimeSettings.ConnectionString);
            var fixture = await SetUpAsync(app, 10_000);
            var paymentA = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "m4-first", 3_000);
            var paymentB = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "m4-second", 2_000, day: 5);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
            var invoice = await db.Invoices.AsNoTracking().SingleAsync(value => value.Id == fixture.InvoiceId, Ct);
            var bank = await db.BankAccounts.AsNoTracking().SingleAsync(value => value.Id == fixture.FirstAccount, Ct);
            var inputs = await db.BankTransactions.AsNoTracking().OrderBy(value => value.BookingDate).ToArrayAsync(Ct);
            var snapshot = new ReconciliationSnapshot(fixture.OrganizationId, bank.Id, bank.Source, new(2026, 11, 30),
                [new(invoice.Id, invoice.OrganizationId, invoice.ImportBatchId, invoice.Source, invoice.InvoiceNumber, invoice.SourceUuid,
                    invoice.IssuerKey, invoice.BuyerKey, invoice.IssueDate, invoice.Currency, invoice.SourceLocation, 10_000, 10_000)],
                inputs.Select(value => new PaymentInput(value.Id, value.OrganizationId, value.BankAccountId, value.ImportBatchId,
                    value.Source, value.ExternalKey, value.Reference, value.CounterpartyKey, value.BookingDate, value.Currency,
                    value.SourceLocation, value.AmountMinor, value.AmountMinor)).ToArray());
            var outcome = ExactReferenceEngine.Run(snapshot);
            var now = DateTimeOffset.UtcNow;
            var originalSnapshot = ReconciliationEvidence.Serialize(snapshot);
            var originalOutcome = ReconciliationEvidence.Serialize(outcome);
            var run = new ReconciliationRun
            {
                OrganizationId = fixture.OrganizationId, BankAccountId = bank.Id, ActorId = fixture.Finance.User.Id,
                RequestId = Guid.NewGuid(), Cutoff = snapshot.Cutoff, AlgorithmVersion = ExactReferenceEngine.LegacyVersion,
                ConfigurationFingerprint = ReconciliationEvidence.LegacyConfigurationFingerprint, FinancialRevision = 0,
                InputFingerprint = ReconciliationEvidence.Digest(originalSnapshot), ResultFingerprint = ReconciliationEvidence.Digest(originalOutcome),
                StartedAt = now, CompletedAt = now, CorrelationId = "synthetic-m4-upgrade", Allocations = 2, Unresolved = 0
            };
            db.Add(run);
            db.ReconciliationRunEvidence.Add(new() { RunId = run.Id, Snapshot = originalSnapshot, Outcome = originalOutcome });
            db.AuditEvents.Add(new()
            {
                OrganizationId = fixture.OrganizationId, ActorId = fixture.Finance.User.Id, ResourceId = run.Id,
                CorrelationId = run.CorrelationId, Action = "reconciliation.completed", OccurredAt = now
            });
            await using (var seed = await db.Database.BeginTransactionAsync(Ct))
            {
                await db.SaveChangesAsync(Ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "ReconciliationAllocations" ("OrganizationId", "BankTransactionId", "BankAccountId", "RunId",
                        "InvoiceId", "Currency", "AmountMinor", "InvoiceBefore", "InvoiceAfter")
                    VALUES ({fixture.OrganizationId}, {paymentA}, {bank.Id}, {run.Id}, {invoice.Id}, 'TRY', 3000, 10000, 7000),
                           ({fixture.OrganizationId}, {paymentB}, {bank.Id}, {run.Id}, {invoice.Id}, 'TRY', 2000, 7000, 5000)
                    """, Ct);
                await FinancialRevision.AdvanceAsync(db, fixture.OrganizationId, Ct);
                await seed.CommitAsync(Ct);
            }

            await migrator.GetService<IMigrator>().MigrateAsync(M5, Ct);
            Assert.Equal(M5, (await migrator.Database.GetAppliedMigrationsAsync(Ct)).Last());
            var postings = await db.ReconciliationAllocations.AsNoTracking().OrderBy(value => value.AmountMinor).ToArrayAsync(Ct);
            Assert.Equal([2_000L, 3_000L], postings.Select(value => value.AmountMinor));
            Assert.All(postings, value =>
            {
                Assert.NotEqual(Guid.Empty, value.Id);
                Assert.Null(value.ReviewDecisionId);
                Assert.Equal(run.Id, value.RunId);
            });
            Assert.NotEqual(postings[0].Id, postings[1].Id);
            var migratedBalances = await db.PaymentBalances.Select(value => value.RemainingMinor).ToArrayAsync(Ct);
            Assert.Equal([0L, 0L], migratedBalances);
            Assert.Equal(5_000, (await db.InvoiceBalances.SingleAsync(Ct)).RemainingMinor);
            Assert.Equal(1, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
            Assert.Equal(run.Id, (await db.AuditEvents.SingleAsync(value => value.Action == "reconciliation.completed", Ct)).ResourceId);
            var historical = await db.ReconciliationRunEvidence.AsNoTracking().SingleAsync(Ct);
            Assert.Equal(originalSnapshot, historical.Snapshot);
            Assert.Equal(originalOutcome, historical.Outcome);

            var reviewerIdentity = await app.CreateUserAsync();
            await GrantAsync(app, fixture.OrganizationId, reviewerIdentity.User.Id, OrganizationRole.Reviewer);
            var audit = new InvestigationCase
            {
                OrganizationId = fixture.OrganizationId, BankAccountId = bank.Id, Kind = DiscrepancyKind.AllocationReview,
                ConditionKey = "synthetic-retained-review", OpenedAt = now, ObservedAt = now, LatestRunId = run.Id, Version = 1
            };
            var observation = new InvestigationObservation
            {
                OrganizationId = fixture.OrganizationId, BankAccountId = bank.Id, CaseId = audit.Id, RunId = run.Id,
                ObservedAt = now, AlgorithmVersion = InvestigationEngine.Version,
                Evidence = ReconciliationEvidence.Serialize(new Discrepancy(DiscrepancyKind.AllocationReview, audit.ConditionKey,
                    paymentB, invoice.Id, [], 2_000, 2_000, 0, ["Original source"], [], [], null, 0, []))
            };
            var decision = new InvestigationDecision
            {
                OrganizationId = fixture.OrganizationId, BankAccountId = bank.Id, CaseId = audit.Id, RunId = run.Id,
                ActorId = reviewerIdentity.User.Id, RequestId = Guid.NewGuid(), IntentFingerprint = new string('0', 64),
                Action = ReviewAction.Reverse, BeforeStatus = InvestigationStatus.Open, AfterStatus = InvestigationStatus.Open,
                CaseVersion = 1, FinancialRevision = 1, DecidedAt = DateTimeOffset.UtcNow, Reason = "Synthetic correction before M6 upgrade.",
                Details = """{"candidateInvoiceId":null,"postings":[],"reversal":null}"""
            };
            var reversal = new AllocationReversal
            {
                OrganizationId = fixture.OrganizationId, BankAccountId = bank.Id, AllocationId = postings[0].Id,
                ReviewDecisionId = decision.Id, AmountMinor = 500
            };
            await using (var nativeM5 = await db.Database.BeginTransactionAsync(Ct))
            {
                db.AddRange(audit, observation, decision, reversal);
                db.AuditEvents.Add(new()
                {
                    OrganizationId = fixture.OrganizationId, ActorId = reviewerIdentity.User.Id, ResourceId = decision.Id,
                    Action = "investigation.reverse", CorrelationId = "synthetic-native-m5-upgrade", OccurredAt = decision.DecidedAt
                });
                await db.SaveChangesAsync(Ct);
                await FinancialRevision.AdvanceAsync(db, fixture.OrganizationId, Ct);
                await nativeM5.CommitAsync(Ct);
            }
            await migrator.Database.MigrateAsync(Ct);
            var migrated = (await migrator.Database.GetAppliedMigrationsAsync(Ct)).ToArray();
            Assert.Contains(migrated, entry => entry.EndsWith("TemporalMarketplaceM6", StringComparison.Ordinal));
            Assert.EndsWith("AuthenticatorTokenPermissions", migrated.Last());
            Assert.Equal(500, (await db.AllocationReversals.AsNoTracking().SingleAsync(Ct)).AmountMinor);
            Assert.Equal(decision.Id, (await db.InvestigationDecisions.AsNoTracking().SingleAsync(Ct)).Id);
            Assert.Equal(observation.Evidence, (await db.InvestigationObservations.AsNoTracking().SingleAsync(Ct)).Evidence);
            Assert.Equal(5_500, (await db.InvoiceBalances.AsNoTracking().SingleAsync(Ct)).RemainingMinor);
            Assert.Equal(500, (await db.PaymentBalances.AsNoTracking().SingleAsync(value => value.BankTransactionId == paymentB, Ct)).RemainingMinor);
            Assert.Equal(2, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
            Assert.Equal(1, await db.Invoices.CountAsync(Ct));
            Assert.Equal(2, await db.BankTransactions.CountAsync(Ct));
            Assert.True(await db.AuditEvents.AnyAsync(value => value.ResourceId == decision.Id, Ct));

            using var analyst = app.CreateBrowser();
            await PostgreSqlApplication.SignInAsync(analyst, fixture.Finance);
            var runs = $"/api/v1/organizations/{fixture.OrganizationId}/reconciliation/runs";
            var reproduced = await analyst.GetFromJsonAsync<JsonElement>($"{runs}/{run.Id}/reproduce", Ct);
            Assert.True(reproduced.GetProperty("matchesStored").GetBoolean());
            Assert.Equal(run.ResultFingerprint, reproduced.GetProperty("resultFingerprint").GetString());
            using var newRun = await StartAsync(analyst, fixture.OrganizationId, bank.Id, Guid.NewGuid());
            newRun.EnsureSuccessStatusCode();
            Assert.Equal(0, (await newRun.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("allocations").GetInt32());
            Assert.Equal(2, await db.ReconciliationAllocations.CountAsync(Ct));
        }
        finally
        {
            await ExecuteAsync(owner, $"""DROP DATABASE "{database}" WITH (FORCE)""", CancellationToken.None);
        }
    }

    private static NpgsqlConnectionStringBuilder Settings(string variable)
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(variable)
            ?? throw new InvalidOperationException($"Set {variable} for the disposable PostgreSQL migration test."));
        Assert.Contains(settings.Host, new[] { "localhost", "127.0.0.1", "::1" });
        settings.Pooling = false;
        return settings;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }
}
