using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LedgerLens.Domain;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Ingestion;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace LedgerLens.Api.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class ImportIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string BankRows = "acct;tx1;29.11.2026;1.234,56;TRY;ref;;abc\nacct;tx2;2026-11-29;1.234,56;TRY;ref;;abc\n";
    private static string Csv(string rows) => ImportParserTests.Header + "\n" + rows;

    [Fact]
    public async Task CsvImportPersistsExactValuesAndSeparatesFileRecordAndConflictIdentities()
    {
        await using var app = new PostgreSqlApplication();
        var (id, analyst) = await SetUpAsync(app);
        using var user = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(user, analyst);
        var payload = Csv(BankRows);
        var preview = await PreviewAsync(user, id, payload, bank: true);
        Assert.Equal(2, preview.Accepted);
        Assert.All(preview.Rows, row => Assert.Equal("123456", row.AmountMinor));
        var confirmation = await ConfirmAsync(user, id, preview);
        Assert.Equal(2, confirmation.Inserted);
        Assert.Equal(confirmation, await ConfirmAsync(user, id, preview));

        var identical = await PreviewAsync(user, id, payload, bank: true);
        Assert.True(identical.IdenticalFile);
        Assert.Equal(2, identical.Duplicates);
        Assert.Equal(confirmation.BatchId, (await ConfirmAsync(user, id, identical)).BatchId);

        var equivalent = await PreviewAsync(user, id, Csv("acct;tx1;2026-11-29;1234,56;TRY;ref;;abc\n"), bank: true);
        Assert.Equal(1, equivalent.Duplicates);
        Assert.Equal(ImportRowStatus.DuplicateRecord, Assert.Single(equivalent.Rows).Status);
        Assert.Equal(0, (await ConfirmAsync(user, id, equivalent)).Inserted);
        var conflict = await PreviewAsync(user, id, payload.Replace("1.234,56", "1.234,57"), bank: true);
        Assert.False(conflict.CanConfirm);
        Assert.Null(conflict.PreviewId);
        Assert.Equal(2, conflict.Conflicts);

        using var original = await user.GetAsync($"/api/v1/organizations/{id}/imports/{confirmation.BatchId}/original", Ct);
        original.EnsureSuccessStatusCode();
        Assert.Equal(Encoding.UTF8.GetBytes(payload), await original.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("attachment", original.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Equal("application/octet-stream", original.Content.Headers.ContentType!.MediaType);
        Assert.True(original.Headers.TryGetValues("X-Content-Type-Options", out _));
        Assert.DoesNotContain("traversal", original.Content.Headers.ContentDisposition!.ToString());

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var rows = await db.BankTransactions.Where(row => row.OrganizationId == id).OrderBy(row => row.ExternalKey).ToListAsync(Ct);
        Assert.Equal(2, rows.Count);
        Assert.Equal("1.234,56", rows[0].OriginalAmount);
        Assert.Equal("row:2", rows[0].SourceLocation);
        Assert.Equal("abc", rows[0].Description);
        var events = await db.AuditEvents.Where(row => row.OrganizationId == id && row.Action.StartsWith("import.")).ToListAsync(Ct);
        Assert.Equal(3, events.Count(value => value.Action is "import.confirmed" or "import.reused"));
        Assert.Equal(2, events.Count(value => value.Action == "import.conflict-observed"));
        Assert.All(events, entry => Assert.Equal(analyst.User.Id, entry.ActorId));
        Assert.Equal(2, await db.ImportBatches.CountAsync(row => row.OrganizationId == id, Ct));
        var history = await user.GetFromJsonAsync<JsonElement[]>($"/api/v1/organizations/{id}/imports", Ct);
        Assert.Equal(2, history!.Length);
    }

    [Fact]
    public async Task InvoiceReimportsUseIssuerAndUuidAndPersistLinesAndProvenance()
    {
        await using var app = new PostgreSqlApplication();
        var (id, analyst) = await SetUpAsync(app);
        using var user = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(user, analyst);
        var input = ImportParserTests.Invoice;
        var preview = await PreviewAsync(user, id, input);
        Assert.Equal("12345", Assert.Single(preview.Rows).AmountMinor);
        var receipt = await ConfirmAsync(user, id, preview);
        Assert.Equal(1, receipt.Inserted);
        var identical = await PreviewAsync(user, id, input);
        Assert.True(identical.IdenticalFile);
        var record = await PreviewAsync(user, id, input.Replace("123.450", "123.45"));
        Assert.Equal(ImportRowStatus.DuplicateRecord, Assert.Single(record.Rows).Status);
        var conflict = await PreviewAsync(user, id, input.Replace("123.450", "123.46"));
        Assert.Equal(1, conflict.Conflicts);
        var alternateIssuer = await PreviewAsync(user, id, input.Replace("0000000000<", "0000000002<")
            .Replace("8c8daec0-70d6-447f-b6b3-5ac23ee11f17", Guid.NewGuid().ToString()));
        Assert.Equal(1, alternateIssuer.Accepted);
        await ConfirmAsync(user, id, alternateIssuer);

        var listing = await user.GetFromJsonAsync<JsonElement[]>($"/api/v1/organizations/{id}/invoices?q=SYN2026000000001", Ct);
        Assert.Equal(2, listing!.Length);
        var invoice = Assert.Single(listing!, item => item.GetProperty("importBatchId").GetGuid() == receipt.BatchId);
        var detail = await user.GetFromJsonAsync<JsonElement>($"/api/v1/organizations/{id}/invoices/{invoice.GetProperty("id").GetGuid()}", Ct);
        Assert.Equal("TCKN:00000000001", detail.GetProperty("buyerKey").GetString());
        Assert.Equal("123.450", detail.GetProperty("originalAmount").GetString());
        var line = Assert.Single(detail.GetProperty("lines").EnumerateArray());
        Assert.Equal("10099", line.GetProperty("amountMinor").GetString());
        Assert.Equal("/Invoice[1]/InvoiceLine[1]", line.GetProperty("sourceLocation").GetString());
    }

    [Fact]
    public async Task UploadPreviewConfirmationAndOriginalsEnforceRoleTenantOwnerCsrfExpiryAndFileLimit()
    {
        await using var app = new PostgreSqlApplication();
        var (id, analyst) = await SetUpAsync(app);
        var (otherId, peer) = await SetUpAsync(app, accountKey: "foreign-account");
        var otherAnalyst = await app.CreateUserAsync();
        var reviewer = await app.CreateUserAsync();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
            db.Memberships.AddRange(
                new OrganizationMembership { OrganizationId = id, UserId = otherAnalyst.User.Id, Role = OrganizationRole.FinanceAnalyst },
                new OrganizationMembership { OrganizationId = id, UserId = reviewer.User.Id, Role = OrganizationRole.Reviewer });
            await db.SaveChangesAsync(Ct);
        }

        using var anonymous = app.CreateBrowser();
        using var owner = app.CreateBrowser();
        using var outside = app.CreateBrowser();
        using var colleague = app.CreateBrowser();
        using var reader = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(owner, analyst);
        await PostgreSqlApplication.SignInAsync(outside, peer);
        await PostgreSqlApplication.SignInAsync(colleague, otherAnalyst);
        await PostgreSqlApplication.SignInAsync(reader, reviewer);

        using var unauthorized = await UploadAsync(anonymous, id, ImportParserTests.Invoice, csrf: false);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using var wrongRole = await UploadAsync(reader, id, ImportParserTests.Invoice);
        Assert.Equal(HttpStatusCode.Forbidden, wrongRole.StatusCode);
        using var wrongTenant = await UploadAsync(outside, id, ImportParserTests.Invoice);
        Assert.Equal(HttpStatusCode.NotFound, wrongTenant.StatusCode);
        using var wrongToken = await UploadAsync(owner, id, ImportParserTests.Invoice, csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, wrongToken.StatusCode);
        using var oversize = await UploadAsync(owner, id, new string('x', ImportFormats.MaxBytes + 1));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversize.StatusCode);
        using var unexpectedType = await UploadAsync(owner, id, ImportParserTests.Invoice, media: "application/octet-stream");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, unexpectedType.StatusCode);
        var foreign = await PreviewAsync(owner, id, Csv(BankRows.Replace("acct;", "foreign-account;")), bank: true);
        Assert.Equal(2, foreign.Rejected);
        Assert.False(foreign.CanConfirm);
        Assert.Null(foreign.PreviewId);

        var preview = await PreviewAsync(owner, id, ImportParserTests.Invoice);
        var link = $"/api/v1/organizations/{id}/imports/previews/{preview.PreviewId}";
        await PostgreSqlApplication.AssertGetAsync(outside, link, HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(colleague, link, HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(owner, link, HttpStatusCode.OK);
        foreach (var other in new[] { outside, colleague })
        {
            using var response = await PostgreSqlApplication.SendAsync(other, HttpMethod.Post, link + "/confirm");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
            var membership = db.Memberships.Where(value => value.OrganizationId == id && value.UserId == analyst.User.Id);
            await membership.ExecuteUpdateAsync(update => update.SetProperty(value => value.Role, OrganizationRole.Reviewer), Ct);
            using var revokedRole = await PostgreSqlApplication.SendAsync(owner, HttpMethod.Post, link + "/confirm");
            Assert.Equal(HttpStatusCode.Forbidden, revokedRole.StatusCode);
            Assert.False(await db.ImportBatches.AnyAsync(value => value.OrganizationId == id, Ct));
            await membership.ExecuteUpdateAsync(update => update.SetProperty(value => value.Role, OrganizationRole.FinanceAnalyst), Ct);
        }

        app.ImportClock.Offset = TimeSpan.FromHours(25);
        using var expired = await PostgreSqlApplication.SendAsync(owner, HttpMethod.Post, link + "/confirm");
        Assert.Equal(HttpStatusCode.Gone, expired.StatusCode);
        var valid = await PreviewAsync(owner, id, ImportParserTests.Invoice);
        var receipt = await ConfirmAsync(owner, id, valid);
        await PostgreSqlApplication.AssertGetAsync(owner, link, HttpStatusCode.NotFound);
        var original = $"/api/v1/organizations/{id}/imports/{receipt.BatchId}/original";
        await PostgreSqlApplication.AssertGetAsync(outside, original, HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(reader, original, HttpStatusCode.OK);
    }

    [Fact]
    public async Task ConcurrentConfirmationsAreIdempotentAndRevalidateConflicts()
    {
        await using var app = new PostgreSqlApplication();
        var (id, analyst) = await SetUpAsync(app);
        using var user = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(user, analyst);
        var payload = Csv(BankRows);
        var first = await PreviewAsync(user, id, payload, bank: true);
        var identical = await PreviewAsync(user, id, payload, bank: true);
        var staleConflict = await PreviewAsync(user, id, payload.Replace("1.234,56", "2,01"), bank: true);
        Assert.True(staleConflict.CanConfirm);
        var completed = await Task.WhenAll(ConfirmAsync(user, id, first), ConfirmAsync(user, id, first), ConfirmAsync(user, id, identical));
        Assert.Single(completed.Select(value => value.BatchId).Distinct());
        Assert.Equal(completed[0], completed[1]);

        var conflictPath = $"/api/v1/organizations/{id}/imports/previews/{staleConflict.PreviewId}/confirm";
        using var response = await PostgreSqlApplication.SendAsync(user, HttpMethod.Post, conflictPath);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var report = await ReadAsync<ImportReport>(response);
        Assert.Equal(2, report.Conflicts);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(2, await db.BankTransactions.CountAsync(value => value.OrganizationId == id, Ct));
        Assert.Single(await db.ImportBatches.Where(value => value.OrganizationId == id).ToListAsync(Ct));
        Assert.Equal(2, await db.AuditEvents.CountAsync(value => value.OrganizationId == id
            && (value.Action == "import.confirmed" || value.Action == "import.reused"), Ct));
        Assert.Equal(2, await db.AuditEvents.CountAsync(value => value.OrganizationId == id && value.Action == "import.conflict-observed", Ct));
    }

    [Fact]
    public async Task ADatabaseCommitFailureRollsBackSourceRecordsReceiptAndAudit()
    {
        await using var app = new PostgreSqlApplication();
        var (id, analyst) = await SetUpAsync(app);
        using var user = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(user, analyst);
        var preview = await PreviewAsync(user, id, Csv(BankRows), bank: true);

        var migrator = Environment.GetEnvironmentVariable("LEDGERLENS_TEST_MIGRATOR_CONNECTION")
            ?? throw new InvalidOperationException("Set LEDGERLENS_TEST_MIGRATOR_CONNECTION for the disposable PostgreSQL rollback test.");
        await using var admin = new NpgsqlConnection(migrator);
        await admin.OpenAsync(Ct);
        var name = "m3_rollback_" + Guid.NewGuid().ToString("N");
        await using var inject = new NpgsqlCommand($"""
            CREATE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql AS $test$
            BEGIN RAISE EXCEPTION 'Synthetic deferred verification failure' USING ERRCODE = '23514'; END;
            $test$;
            CREATE CONSTRAINT TRIGGER {name} AFTER INSERT ON "AuditEvents" DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW WHEN (NEW."OrganizationId" = '{id:D}' AND NEW."Action" = 'import.confirmed')
            EXECUTE FUNCTION {name}();
            """, admin);
        await inject.ExecuteNonQueryAsync(Ct);
        try
        {
            var route = $"/api/v1/organizations/{id}/imports/previews/{preview.PreviewId}/confirm";
            using var rejected = await PostgreSqlApplication.SendAsync(user, HttpMethod.Post, route);
            Assert.Equal(HttpStatusCode.InternalServerError, rejected.StatusCode);
            Assert.DoesNotContain("Synthetic deferred", await rejected.Content.ReadAsStringAsync(Ct));
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
            Assert.False(await db.BankTransactions.AnyAsync(value => value.OrganizationId == id, Ct));
            Assert.False(await db.ImportBatches.AnyAsync(value => value.OrganizationId == id, Ct));
            Assert.False(await db.AuditEvents.AnyAsync(value => value.OrganizationId == id && value.Action == "import.confirmed", Ct));
            var unconfirmed = await db.ImportPreviews.SingleAsync(value => value.Id == preview.PreviewId, Ct);
            Assert.Null(unconfirmed.BatchId);
            Assert.NotNull(unconfirmed.Content);
        }
        finally
        {
            await using var remove = new NpgsqlCommand($"""DROP TRIGGER {name} ON "AuditEvents"; DROP FUNCTION {name}();""", admin);
            await remove.ExecuteNonQueryAsync(CancellationToken.None);
        }
        Assert.Equal(2, (await ConfirmAsync(user, id, preview)).Inserted);
    }

    private static async Task<(Guid, (ApplicationUser User, string Password))> SetUpAsync(PostgreSqlApplication app, string accountKey = "acct")
    {
        var admin = await app.CreateUserAsync();
        var analyst = await app.CreateUserAsync();
        var organization = await app.CreateOrganizationAsync(admin.User);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        db.Memberships.Add(new OrganizationMembership { OrganizationId = organization.Id, UserId = analyst.User.Id, Role = OrganizationRole.FinanceAnalyst });
        db.BankAccounts.Add(new BankAccount { OrganizationId = organization.Id, Source = "bank", ExternalKey = accountKey, DisplayName = "Synthetic account" });
        await db.SaveChangesAsync(Ct);
        return (organization.Id, analyst);
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid id, string payload, bool bank = false,
        bool csrf = true, string? media = null)
    {
        using var body = new ByteArrayContent(Encoding.UTF8.GetBytes(payload));
        body.Headers.ContentType = MediaTypeHeaderValue.Parse(media ?? (bank ? "text/csv" : "application/xml"));
        body.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "../../traversal-name.csv" };
        var format = bank ? "bank-csv-v1&source=bank" : "ubl-tr-xml";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/organizations/{id}/imports/previews?format={format}") { Content = body };
        if (csrf)
            request.Headers.Add("X-CSRF-TOKEN", await PostgreSqlApplication.VerificationTokenAsync(client));
        return await client.SendAsync(request, Ct);
    }

    private static async Task<ImportReport> PreviewAsync(HttpClient client, Guid id, string file, bool bank = false)
    {
        using var response = await UploadAsync(client, id, file, bank);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadAsync<ImportReport>(response);
    }

    private static async Task<ImportReceipt> ConfirmAsync(HttpClient client, Guid id, ImportReport report)
    {
        Assert.NotNull(report.PreviewId);
        using var response = await PostgreSqlApplication.SendAsync(client, HttpMethod.Post,
            $"/api/v1/organizations/{id}/imports/previews/{report.PreviewId}/confirm");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadAsync<ImportReceipt>(response);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        return (await response.Content.ReadFromJsonAsync<T>(options, Ct))!;
    }
}
