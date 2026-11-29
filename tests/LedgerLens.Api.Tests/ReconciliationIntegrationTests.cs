using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LedgerLens.Domain;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LedgerLens.Api.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class ReconciliationIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Payer = "VKN:0000000001";
    internal const string Reference = "SYN2026000000001";

    [Fact]
    public async Task AppliesExactPartialPaymentsPersistsEvidenceAndEnforcesScopePermissionsAndRetryKey()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 100_000);
        var foreign = await SetUpAsync(app, 100_000);
        var observer = await app.CreateUserAsync();
        await GrantAsync(app, fixture.OrganizationId, observer.User.Id, OrganizationRole.Auditor);
        var bank = fixture.FirstAccount;
        var first = await AddPaymentAsync(app, fixture, bank, "600", 60_000, 4);
        var second = await AddPaymentAsync(app, fixture, bank, "400", 40_000, 5);
        await AddPaymentAsync(app, fixture, bank, "over", 40_000, 6);
        var other = await AddPaymentAsync(app, fixture, fixture.SecondAccount, "other-account", 10_000, 5);
        using var finance = app.CreateBrowser();
        using var reader = app.CreateBrowser();
        using var outsider = app.CreateBrowser();
        using var anonymous = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(finance, fixture.Finance);
        await PostgreSqlApplication.SignInAsync(reader, observer);
        await PostgreSqlApplication.SignInAsync(outsider, foreign.Finance);

        var requestId = Guid.NewGuid();
        using var denied = await StartAsync(reader, fixture.OrganizationId, bank, requestId);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var unauthorized = await StartAsync(anonymous, fixture.OrganizationId, bank, requestId, csrf: false);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using var csrf = await StartAsync(finance, fixture.OrganizationId, bank, requestId, csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        using var foreignAccount = await StartAsync(finance, fixture.OrganizationId, foreign.FirstAccount, requestId);
        Assert.Equal(HttpStatusCode.NotFound, foreignAccount.StatusCode);
        using var forbiddenField = await PostgreSqlApplication.SendAsync(finance, HttpMethod.Post, Route(fixture.OrganizationId),
            new { requestId, bankAccountId = bank, cutoff = "2026-11-30", allocatedMinor = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, forbiddenField.StatusCode);

        using var applied = await StartAsync(finance, fixture.OrganizationId, bank, requestId);
        Assert.Equal(HttpStatusCode.Created, applied.StatusCode);
        var run = await applied.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var runId = run.GetProperty("id").GetGuid();
        Assert.Equal("Completed", run.GetProperty("status").GetString());
        Assert.Equal(2, run.GetProperty("allocations").GetInt32());
        using var retry = await StartAsync(finance, fixture.OrganizationId, bank, requestId);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(runId, (await retry.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid());
        using var changed = await StartAsync(finance, fixture.OrganizationId, fixture.SecondAccount, requestId);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);

        var url = Route(fixture.OrganizationId) + "/" + runId;
        await PostgreSqlApplication.AssertGetAsync(outsider, url, HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(outsider, url + "/reproduce", HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(finance, Route(fixture.OrganizationId) + "?accountId=" + foreign.FirstAccount, HttpStatusCode.NotFound);
        var original = await reader.GetStringAsync(url, Ct);
        var detail = JsonDocument.Parse(original).RootElement;
        var outcomes = detail.GetProperty("outcome");
        Assert.Equal("0", Assert.Single(outcomes.GetProperty("invoices").EnumerateArray()).GetProperty("outstandingAfter").GetString());
        Assert.Equal([first, second], outcomes.GetProperty("transactions").EnumerateArray()
            .Where(value => value.GetProperty("allocatedMinor").GetString() != "0").Select(value => value.GetProperty("transactionId").GetGuid()));
        Assert.DoesNotContain(other, detail.GetProperty("snapshot").GetProperty("transactions").EnumerateArray()
            .Select(value => value.GetProperty("id").GetGuid()));
        var reproduced = await reader.GetFromJsonAsync<JsonElement>(url + "/reproduce", Ct);
        Assert.True(reproduced.GetProperty("matchesStored").GetBoolean());

        using var repeated = await StartAsync(finance, fixture.OrganizationId, bank, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, repeated.StatusCode);
        var next = await repeated.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(0, next.GetProperty("allocations").GetInt32());
        var nextEvidence = await finance.GetFromJsonAsync<JsonElement>(Route(fixture.OrganizationId) + "/" + next.GetProperty("id").GetGuid(), Ct);
        var nextResults = nextEvidence.GetProperty("outcome").GetProperty("transactions").EnumerateArray().ToArray();
        Assert.Equal(2, nextResults.Count(value => value.GetProperty("reason").GetString() == "AlreadyAllocated"));
        Assert.Contains(nextResults, value => value.GetProperty("reason").GetString() == "InvoiceAlreadyPaid"
            && value.GetProperty("availableAfter").GetString() == "40000");
        Assert.Equal(original, await reader.GetStringAsync(url, Ct));

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(2, await db.ReconciliationAllocations.CountAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.Equal(0L, (await db.InvoiceBalances.SingleAsync(value => value.InvoiceId == fixture.InvoiceId, Ct)).RemainingMinor);
        var audits = await db.AuditEvents.Where(value => value.OrganizationId == fixture.OrganizationId
            && value.Action == "reconciliation.completed").ToArrayAsync(Ct);
        Assert.Equal(2, audits.Length);
        Assert.Contains(audits, value => value.ResourceId == runId && value.ActorId == fixture.Finance.User.Id
            && value.CorrelationId == run.GetProperty("correlationId").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentRunsCannotConsumeTheSamePaymentOrInvoice(bool sameAccount)
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        await AddPaymentAsync(app, fixture, fixture.FirstAccount, "first", 10_000);
        var secondAccount = sameAccount ? fixture.FirstAccount : fixture.SecondAccount;
        if (!sameAccount)
            await AddPaymentAsync(app, fixture, secondAccount, "second", 10_000);
        using var firstClient = app.CreateBrowser();
        using var secondClient = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(firstClient, fixture.Finance);
        await PostgreSqlApplication.SignInAsync(secondClient, fixture.Finance);

        await using var holder = await ConnectAsync();
        await using var observer = await ConnectAsync();
        await using var gate = await holder.BeginTransactionAsync(Ct);
        await LockOrganizationAsync(holder, gate, fixture.OrganizationId);
        var first = StartAsync(firstClient, fixture.OrganizationId, fixture.FirstAccount, Guid.NewGuid());
        var second = StartAsync(secondClient, fixture.OrganizationId, secondAccount, Guid.NewGuid());
        await WaitForAdvisoryAsync(observer, fixture.OrganizationId, false, 2);
        await gate.CommitAsync(Ct);

        using var left = await first;
        using var right = await second;
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], new[] { left.StatusCode, right.StatusCode }.Order());
        var stale = left.StatusCode == HttpStatusCode.Conflict ? left : right;
        var problem = await stale.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("urn:ledgerlens:stale-snapshot", problem.GetProperty("type").GetString());

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Single(await db.ReconciliationRuns.Where(value => value.OrganizationId == fixture.OrganizationId).ToListAsync(Ct));
        Assert.Single(await db.ReconciliationAllocations.Where(value => value.OrganizationId == fixture.OrganizationId).ToListAsync(Ct));
        Assert.Equal(0L, (await db.InvoiceBalances.SingleAsync(value => value.InvoiceId == fixture.InvoiceId, Ct)).RemainingMinor);
    }

    [Fact]
    public async Task ConcurrentRetryReturnsOneCommittedRunAndOnePosting()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        await AddPaymentAsync(app, fixture, fixture.FirstAccount, "payment", 10_000);
        using var a = app.CreateBrowser();
        using var b = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(a, fixture.Finance);
        await PostgreSqlApplication.SignInAsync(b, fixture.Finance);
        await using var holder = await ConnectAsync();
        await using var observer = await ConnectAsync();
        await using var gate = await holder.BeginTransactionAsync(Ct);
        await LockOrganizationAsync(holder, gate, fixture.OrganizationId);
        var key = Guid.NewGuid();
        var left = StartAsync(a, fixture.OrganizationId, fixture.FirstAccount, key);
        var right = StartAsync(b, fixture.OrganizationId, fixture.FirstAccount, key);
        await WaitForAdvisoryAsync(observer, fixture.OrganizationId, false, 2);
        await gate.CommitAsync(Ct);
        using var leftResponse = await left;
        using var rightResponse = await right;
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], new[] { leftResponse.StatusCode, rightResponse.StatusCode }.Order());
        var first = await leftResponse.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var second = await rightResponse.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Single(await db.ReconciliationAllocations.Where(value => value.OrganizationId == fixture.OrganizationId).ToListAsync(Ct));
        Assert.Equal(1, await db.AuditEvents.CountAsync(value => value.OrganizationId == fixture.OrganizationId
            && value.Action == "reconciliation.completed", Ct));
    }

    [Fact]
    public async Task ConcurrentImportInvalidatesCapturedRevisionAndRetriedRunSeesImportedPayment()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 50_000);
        using var importer = app.CreateBrowser();
        using var runner = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(importer, fixture.Finance);
        await PostgreSqlApplication.SignInAsync(runner, fixture.Finance);
        var previewPath = $"/api/v1/organizations/{fixture.OrganizationId}/imports/previews";
        var content = ImportParserTests.Header + $"\nfirst;new-payment;2026-11-04;500,00;TRY;{Reference};{Payer};\n";
        using var upload = new HttpRequestMessage(HttpMethod.Post, previewPath + "?format=bank-csv-v1&source=fixture-bank")
        {
            Content = new StringContent(content, Encoding.UTF8, "text/csv")
        };
        upload.Headers.Add("X-CSRF-TOKEN", await PostgreSqlApplication.VerificationTokenAsync(importer));
        using var uploaded = await importer.SendAsync(upload, Ct);
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var preview = await uploaded.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var previewId = preview.GetProperty("previewId").GetGuid();

        await using var holder = await ConnectAsync();
        await using var observer = await ConnectAsync();
        await using var gate = await holder.BeginTransactionAsync(Ct);
        await using var block = new NpgsqlCommand("""SELECT 1 FROM "ImportPreviews" WHERE "Id" = @id FOR UPDATE""", holder, gate);
        block.Parameters.AddWithValue("id", previewId);
        Assert.Equal(1, await block.ExecuteScalarAsync(Ct));
        var confirmation = PostgreSqlApplication.SendAsync(importer, HttpMethod.Post, previewPath + $"/{previewId}/confirm");
        await WaitForAdvisoryAsync(observer, fixture.OrganizationId, true, 1);
        var requestId = Guid.NewGuid();
        var start = StartAsync(runner, fixture.OrganizationId, fixture.FirstAccount, requestId);
        await WaitForAdvisoryAsync(observer, fixture.OrganizationId, false, 1);
        await gate.CommitAsync(Ct);
        using var confirmed = await confirmation;
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        using var result = await start;
        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        Assert.Equal("urn:ledgerlens:stale-snapshot", (await result.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString());

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.False(await db.ReconciliationRuns.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.Single(await db.BankTransactions.Where(value => value.OrganizationId == fixture.OrganizationId).ToListAsync(Ct));
        Assert.Equal(1L, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));

        using var retry = await StartAsync(runner, fixture.OrganizationId, fixture.FirstAccount, requestId);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        var allocation = Assert.Single(await db.ReconciliationAllocations.Where(value => value.OrganizationId == fixture.OrganizationId).ToListAsync(Ct));
        Assert.Equal(50_000L, allocation.AmountMinor);
        Assert.Equal(2L, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
    }

    [Fact]
    public async Task RechecksLiveRoleAfterSnapshotBeforePosting()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        await AddPaymentAsync(app, fixture, fixture.FirstAccount, "payment", 10_000);
        using var user = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(user, fixture.Finance);
        await using var holder = await ConnectAsync();
        await using var observer = await ConnectAsync();
        await using var gate = await holder.BeginTransactionAsync(Ct);
        await LockOrganizationAsync(holder, gate, fixture.OrganizationId);
        var pending = StartAsync(user, fixture.OrganizationId, fixture.FirstAccount, Guid.NewGuid());
        await WaitForAdvisoryAsync(observer, fixture.OrganizationId, false, 1);
        await using var revoke = new NpgsqlCommand("""
            UPDATE "Memberships" SET "Role" = @role WHERE "OrganizationId" = @org AND "UserId" = @user
            """, holder, gate);
        revoke.Parameters.AddWithValue("role", (int)OrganizationRole.Reviewer);
        revoke.Parameters.AddWithValue("org", fixture.OrganizationId);
        revoke.Parameters.AddWithValue("user", fixture.Finance.User.Id);
        Assert.Equal(1, await revoke.ExecuteNonQueryAsync(Ct));
        await gate.CommitAsync(Ct);
        using var response = await pending;
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.False(await db.ReconciliationRuns.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.False(await db.InvoiceBalances.AnyAsync(value => value.InvoiceId == fixture.InvoiceId, Ct));
        Assert.False(await db.ReconciliationAllocations.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
    }

    [Fact]
    public async Task DatabaseRejectsExcessCrossAccountAndDuplicatePostingsAndProtectsBalances()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var posted = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "posted", 6_000);
        var excess = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "too-much", 6_000, 5);
        var crossAccount = await AddPaymentAsync(app, fixture, fixture.SecondAccount, "other", 2_000);
        var unrelatedInvoice = await AddInvoiceAsync(app, fixture.OrganizationId, "SYN2026000000002", 10_000);
        var foreign = await SetUpAsync(app, 10_000);
        using var user = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(user, fixture.Finance);
        using var run = await StartAsync(user, fixture.OrganizationId, fixture.FirstAccount, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, run.StatusCode);
        var runId = (await run.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var differentAccount = new ReconciliationAllocation
        {
            OrganizationId = fixture.OrganizationId, BankAccountId = fixture.SecondAccount, BankTransactionId = crossAccount,
            RunId = runId, InvoiceId = fixture.InvoiceId, AmountMinor = 2_000, InvoiceBefore = 4_000, InvoiceAfter = 2_000
        };
        await AssertRejectedAsync(db, differentAccount, PostgresErrorCodes.ForeignKeyViolation);
        await AssertRejectedAsync(db, new ReconciliationAllocation
        {
            OrganizationId = fixture.OrganizationId, BankAccountId = fixture.FirstAccount, BankTransactionId = excess,
            RunId = runId, InvoiceId = fixture.InvoiceId, AmountMinor = 6_000, InvoiceBefore = 8_000, InvoiceAfter = 2_000
        }, PostgresErrorCodes.CheckViolation);
        await AssertRejectedAsync(db, new ReconciliationAllocation
        {
            OrganizationId = fixture.OrganizationId, BankAccountId = fixture.FirstAccount, BankTransactionId = posted,
            RunId = runId, InvoiceId = unrelatedInvoice, AmountMinor = 6_000, InvoiceBefore = 10_000, InvoiceAfter = 4_000
        }, PostgresErrorCodes.UniqueViolation);

        await AssertRejectedAsync(db, new ReconciliationAllocation
        {
            OrganizationId = fixture.OrganizationId, BankAccountId = fixture.FirstAccount, BankTransactionId = excess,
            RunId = runId, InvoiceId = foreign.InvoiceId, AmountMinor = 6_000, InvoiceBefore = 10_000, InvoiceAfter = 4_000
        }, PostgresErrorCodes.CheckViolation);
        Assert.Single(await db.ReconciliationAllocations.Where(value => value.OrganizationId == fixture.OrganizationId).ToListAsync(Ct));
        Assert.False(await db.InvoiceBalances.AnyAsync(value => value.InvoiceId == unrelatedInvoice || value.InvoiceId == foreign.InvoiceId, Ct));
        Assert.Equal(4_000L, (await db.InvoiceBalances.SingleAsync(value => value.InvoiceId == fixture.InvoiceId, Ct)).RemainingMinor);
        var deniedUpdate = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "InvoiceBalances" SET "RemainingMinor" = 0 WHERE "InvoiceId" = {fixture.InvoiceId}
            """, Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, deniedUpdate.SqlState);
    }

    [Fact]
    public async Task DeferredAuditFailureRollsBackRunEvidenceAllocationBalanceAndRevision()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        await AddPaymentAsync(app, fixture, fixture.FirstAccount, "payment", 10_000);
        using var user = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(user, fixture.Finance);
        await using var connection = await ConnectAsync(migrator: true);
        var name = "m4_rollback_" + Guid.NewGuid().ToString("N");
        await using var inject = new NpgsqlCommand($"""
            CREATE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql AS $test$
            BEGIN RAISE EXCEPTION 'Synthetic reconciliation verification failure' USING ERRCODE = '23514'; END;
            $test$;
            CREATE CONSTRAINT TRIGGER {name} AFTER INSERT ON "AuditEvents" DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW WHEN (NEW."OrganizationId" = '{fixture.OrganizationId:D}' AND NEW."Action" = 'reconciliation.completed')
            EXECUTE FUNCTION {name}();
            """, connection);
        await inject.ExecuteNonQueryAsync(Ct);
        var key = Guid.NewGuid();
        try
        {
            using var failed = await StartAsync(user, fixture.OrganizationId, fixture.FirstAccount, key);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.DoesNotContain("Synthetic reconciliation", await failed.Content.ReadAsStringAsync(Ct));
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
            Assert.False(await db.ReconciliationRuns.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
            Assert.False(await db.ReconciliationAllocations.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
            Assert.False(await db.InvoiceBalances.AnyAsync(value => value.InvoiceId == fixture.InvoiceId, Ct));
            Assert.False(await db.AuditEvents.AnyAsync(value => value.OrganizationId == fixture.OrganizationId
                && value.Action == "reconciliation.completed", Ct));
            Assert.Equal(0L, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
        }
        finally
        {
            await using var remove = new NpgsqlCommand($"""DROP TRIGGER {name} ON "AuditEvents"; DROP FUNCTION {name}();""", connection);
            await remove.ExecuteNonQueryAsync(CancellationToken.None);
        }
        using var retry = await StartAsync(user, fixture.OrganizationId, fixture.FirstAccount, key);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
    }

    private static async Task AssertRejectedAsync(LedgerLensDbContext db, ReconciliationAllocation allocation, string sqlState)
    {
        db.ReconciliationAllocations.Add(allocation);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        Assert.Equal(sqlState, Assert.IsType<PostgresException>(error.InnerException).SqlState);
        db.ChangeTracker.Clear();
    }

    internal static Task<HttpResponseMessage> StartAsync(HttpClient client, Guid organizationId, Guid accountId, Guid key,
        bool csrf = true)
        => PostgreSqlApplication.SendAsync(client, HttpMethod.Post, Route(organizationId),
            new { requestId = key, bankAccountId = accountId, cutoff = "2026-11-30" }, csrf);

    private static string Route(Guid organizationId) => $"/api/v1/organizations/{organizationId}/reconciliation/runs";

    internal static async Task<Fixture> SetUpAsync(PostgreSqlApplication app, long total)
    {
        var owner = await app.CreateUserAsync();
        var finance = await app.CreateUserAsync();
        var organization = await app.CreateOrganizationAsync(owner.User);
        await GrantAsync(app, organization.Id, finance.User.Id, OrganizationRole.FinanceAnalyst);
        var invoiceId = await AddInvoiceAsync(app, organization.Id, Reference, total);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var first = new BankAccount { OrganizationId = organization.Id, Source = "fixture-bank", ExternalKey = "first", DisplayName = "First" };
        var second = new BankAccount { OrganizationId = organization.Id, Source = "fixture-bank", ExternalKey = "second", DisplayName = "Second" };
        var batch = Batch(organization.Id, "fixture-bank");
        db.AddRange(first, second, batch);
        await db.SaveChangesAsync(Ct);
        return new(organization.Id, first.Id, second.Id, invoiceId, batch.Id, finance);
    }

    internal static async Task GrantAsync(PostgreSqlApplication app, Guid organization, Guid user, OrganizationRole role)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        db.Memberships.Add(new() { OrganizationId = organization, UserId = user, Role = role });
        await db.SaveChangesAsync(Ct);
    }

    internal static async Task<Guid> AddInvoiceAsync(PostgreSqlApplication app, Guid organization, string reference, long total, DateOnly? due = null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var batch = Batch(organization, "ubl-tr");
        var invoice = new Invoice
        {
            OrganizationId = organization, ImportBatchId = batch.Id, Source = batch.Source, IssuerKey = "VKN:0000000000",
            BuyerKey = Payer, InvoiceNumber = reference, SourceUuid = Guid.NewGuid(), IssueDate = new(2026, 11, 1),
            DueDate = due, PayableMinor = total, OriginalAmount = "synthetic", SourceLocation = "/fixture"
        };
        db.AddRange(batch, invoice);
        await db.SaveChangesAsync(Ct);
        return invoice.Id;
    }

    internal static async Task<Guid> AddPaymentAsync(PostgreSqlApplication app, Fixture fixture, Guid account, string key, long minor, int day = 4, string? reference = Reference)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var row = new BankTransaction
        {
            OrganizationId = fixture.OrganizationId, BankAccountId = account, ImportBatchId = fixture.BankBatchId,
            Source = "fixture-bank", ExternalKey = key, BookingDate = new(2026, 11, day), Reference = reference, CounterpartyKey = Payer,
            AmountMinor = minor, OriginalAmount = "synthetic", SourceLocation = "row:2"
        };
        db.BankTransactions.Add(row);
        await db.SaveChangesAsync(Ct);
        return row.Id;
    }

    private static ImportBatch Batch(Guid organization, string source) => new()
    {
        OrganizationId = organization, Source = source, Sha256 = Guid.NewGuid().ToString("N").PadRight(64, '0'),
        ParserVersion = "fixture", RecordedAt = DateTimeOffset.UtcNow
    };

    internal static async Task<NpgsqlConnection> ConnectAsync(bool migrator = false)
    {
        var name = migrator ? "LEDGERLENS_TEST_MIGRATOR_CONNECTION" : "LEDGERLENS_TEST_CONNECTION";
        var connection = new NpgsqlConnection(Environment.GetEnvironmentVariable(name)
            ?? throw new InvalidOperationException($"Set {name} for the disposable PostgreSQL test."));
        await connection.OpenAsync(Ct);
        return connection;
    }

    internal static async Task LockOrganizationAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid organizationId)
    {
        await using var command = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended(CAST(@org AS text), 0))", connection, transaction);
        command.Parameters.AddWithValue("org", organizationId);
        await command.ExecuteNonQueryAsync(Ct);
    }

    internal static async Task WaitForAdvisoryAsync(NpgsqlConnection connection, Guid organization, bool granted, int count)
    {
        await using var command = new NpgsqlCommand("""
            WITH lock_key AS (SELECT hashtextextended(CAST(@org AS text), 0) AS value)
            SELECT count(*) FROM pg_locks CROSS JOIN lock_key
            WHERE locktype = 'advisory' AND objsubid = 1 AND granted = @granted
              AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
              AND classid = ((value >> 32) & 4294967295)::oid AND objid = (value & 4294967295)::oid
            """, connection);
        command.Parameters.AddWithValue("org", organization);
        command.Parameters.AddWithValue("granted", granted);
        var deadline = DateTime.UtcNow.AddMilliseconds(1600);
        do
        {
            if ((long)(await command.ExecuteScalarAsync(Ct))! >= count)
                return;
            await Task.Delay(15, Ct);
        } while (DateTime.UtcNow < deadline);
        Assert.Fail("Expected independent PostgreSQL sessions did not reach the advisory lock gate.");
    }

    internal sealed record Fixture(Guid OrganizationId, Guid FirstAccount, Guid SecondAccount, Guid InvoiceId, Guid BankBatchId,
        (ApplicationUser User, string Password) Finance);
}
