using LedgerLens.Domain;
using LedgerLens.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LedgerLens.Api.Tests;

public sealed class TryMoneyTests
{
    [Fact]
    public void ExactConversionsPreserveSignedBigintBoundaries()
    {
        Assert.Equal(12345L, TryMoney.ToMinorUnits(123.45m, "TRY"));
        Assert.Equal(-12345L, TryMoney.ToMinorUnits(-123.45m, "TRY"));
        Assert.Equal(long.MaxValue, TryMoney.ToMinorUnits(92233720368547758.07m, "TRY"));
        Assert.Equal(long.MinValue, TryMoney.ToMinorUnits(-92233720368547758.08m, "TRY"));
    }

    [Fact]
    public void RejectsFractionalKurusOverflowAndUnsupportedCurrency()
    {
        Assert.Throws<ArgumentException>(() => TryMoney.ToMinorUnits(1.001m, "TRY"));
        Assert.Throws<ArgumentException>(() => TryMoney.ToMinorUnits(1m, "USD"));
        Assert.Throws<OverflowException>(() => TryMoney.ToMinorUnits(92233720368547758.08m, "TRY"));
        Assert.Throws<OverflowException>(() => TryMoney.ToMinorUnits(-92233720368547758.09m, "TRY"));
        Assert.Throws<OverflowException>(() => TryMoney.ToMinorUnits(decimal.MaxValue, "TRY"));
    }
}

[Trait("Category", "PostgreSQL")]
public sealed class FinancialPersistenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PostgreSqlEnforcesCurrencyOrganizationAndSourceRelationships()
    {
        await using var app = new PostgreSqlApplication();
        var first = await app.CreateOrganizationAsync((await app.CreateUserAsync()).User);
        var second = await app.CreateOrganizationAsync((await app.CreateUserAsync()).User);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var firstBatch = Batch(first.Id, "bank");
        var secondBatch = Batch(second.Id, "bank");
        var account = Account(first.Id);
        db.AddRange(firstBatch, secondBatch, account);
        await db.SaveChangesAsync(Ct);

        await RejectAsync(db, Account(second.Id, currency: "USD"), PostgresErrorCodes.CheckViolation);
        await RejectAsync(db, Transaction(first.Id, account.Id, secondBatch.Id), PostgresErrorCodes.ForeignKeyViolation);
        await RejectAsync(db, Transaction(second.Id, account.Id, secondBatch.Id), PostgresErrorCodes.ForeignKeyViolation);
        var otherSource = Batch(first.Id, "other-bank");
        db.Add(otherSource);
        await db.SaveChangesAsync(Ct);
        await RejectAsync(db, Transaction(first.Id, account.Id, otherSource.Id), PostgresErrorCodes.ForeignKeyViolation);

        var invoice = Invoice(first.Id, firstBatch.Id);
        db.Invoices.Add(invoice);
        await db.SaveChangesAsync(Ct);
        var line = new InvoiceLine
        {
            OrganizationId = second.Id, InvoiceId = invoice.Id, ExternalKey = "1",
            AmountMinor = 10L, OriginalAmount = "0.10", SourceLocation = "/fixture/line"
        };
        await RejectAsync(db, line, PostgresErrorCodes.ForeignKeyViolation);
        await RejectAsync(db, Invoice(first.Id, secondBatch.Id, issuer: "cross-batch"), PostgresErrorCodes.ForeignKeyViolation);
    }

    [Fact]
    public async Task UniqueSourceKeysAndBigintValuesArePreserved()
    {
        await using var app = new PostgreSqlApplication();
        var organization = await app.CreateOrganizationAsync((await app.CreateUserAsync()).User);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var batch = Batch(organization.Id, "bank");
        var account = Account(organization.Id);
        var invoice = Invoice(organization.Id, batch.Id);
        var transaction = Transaction(organization.Id, account.Id, batch.Id);
        db.AddRange(batch, account, invoice, transaction);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        var persisted = await db.BankTransactions.SingleAsync(value => value.Id == transaction.Id, Ct);
        Assert.Equal(long.MinValue, persisted.AmountMinor);
        Assert.Equal("-92.233.720.368.547.758,08", persisted.OriginalAmount);
        Assert.Equal(batch.Id, persisted.ImportBatchId);
        Assert.Equal(long.MaxValue, await db.Invoices.Where(value => value.Id == invoice.Id).Select(value => value.PayableMinor).SingleAsync(Ct));

        await RejectAsync(db, Account(organization.Id), PostgresErrorCodes.UniqueViolation);
        await RejectAsync(db, Batch(organization.Id, "bank"), PostgresErrorCodes.UniqueViolation);
        await RejectAsync(db, Transaction(organization.Id, account.Id, batch.Id), PostgresErrorCodes.UniqueViolation);
        await RejectAsync(db, Invoice(organization.Id, batch.Id), PostgresErrorCodes.UniqueViolation);
        await RejectAsync(db, Invoice(organization.Id, batch.Id, issuer: "different", uuid: invoice.SourceUuid), PostgresErrorCodes.UniqueViolation);

        db.Invoices.Add(Invoice(organization.Id, batch.Id, issuer: "different"));
        await db.SaveChangesAsync(Ct);
        Assert.Equal(2, await db.Invoices.CountAsync(value => value.OrganizationId == organization.Id, Ct));
    }

    [Fact]
    public async Task RuntimeRoleCannotChangeAuditOrSourceHistoryAndRollsBackFailedTransactions()
    {
        await using var app = new PostgreSqlApplication();
        var admin = (await app.CreateUserAsync()).User;
        var organization = await app.CreateOrganizationAsync(admin);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var account = Account(organization.Id);
        var audit = new AuditEvent
        {
            OrganizationId = organization.Id, ActorId = admin.Id, Action = "test.rollback", CorrelationId = Guid.NewGuid().ToString()
        };

        await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
        {
            db.AddRange(account, audit);
            await db.SaveChangesAsync(Ct);
            await RejectAsync(db, Account(organization.Id, currency: "USD"), PostgresErrorCodes.CheckViolation);
            await transaction.RollbackAsync(Ct);
        }

        Assert.False(await db.AuditEvents.AnyAsync(value => value.Id == audit.Id, Ct));
        Assert.False(await db.BankAccounts.AnyAsync(value => value.Id == account.Id, Ct));

        db.AddRange(account, audit, Batch(organization.Id, "bank"));
        await db.SaveChangesAsync(Ct);
        var update = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"AuditEvents\" SET \"Action\" = 'changed' WHERE \"Id\" = {audit.Id}", Ct));
        var delete = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM \"AuditEvents\" WHERE \"Id\" = {audit.Id}", Ct));
        var truncate = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("TRUNCATE \"AuditEvents\"", Ct));
        var sourceUpdate = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"ImportBatches\" SET \"ParserVersion\" = 'changed' WHERE \"OrganizationId\" = {organization.Id}", Ct));
        var schemaWrite = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(
            "CREATE TABLE public.ledgerlens_unexpected (id integer)", Ct));
        Assert.All(new[] { update, delete, truncate, sourceUpdate, schemaWrite },
            error => Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState));
    }

    private static async Task RejectAsync(LedgerLensDbContext db, object value, string sqlState)
    {
        db.Add(value);
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        Assert.Equal(sqlState, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
        db.ChangeTracker.Clear();
    }

    private static BankAccount Account(Guid organizationId, string currency = "TRY") => new()
    {
        OrganizationId = organizationId, Source = "bank", ExternalKey = "example", DisplayName = "Synthetic account", Currency = currency
    };

    private static ImportBatch Batch(Guid organizationId, string source) => new()
    {
        OrganizationId = organizationId, Source = source, Sha256 = new string('b', 64),
        ParserVersion = "fixture", RecordedAt = DateTimeOffset.UtcNow
    };

    private static BankTransaction Transaction(Guid organizationId, Guid accountId, Guid batchId) => new()
    {
        OrganizationId = organizationId, BankAccountId = accountId, ImportBatchId = batchId, Source = "bank",
        ExternalKey = "transaction", BookingDate = new(2026, 11, 29), AmountMinor = long.MinValue,
        OriginalAmount = "-92.233.720.368.547.758,08", SourceLocation = "row:2"
    };

    private static Invoice Invoice(Guid organizationId, Guid batchId, string issuer = "issuer", Guid? uuid = null) => new()
    {
        OrganizationId = organizationId, ImportBatchId = batchId, Source = "bank", IssuerKey = issuer, InvoiceNumber = "number",
        SourceUuid = uuid ?? Guid.NewGuid(), IssueDate = new(2026, 11, 29), PayableMinor = long.MaxValue,
        OriginalAmount = "92233720368547758.07", SourceLocation = "/fixture"
    };
}
