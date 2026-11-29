using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LedgerLens.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic.FileIO;
using Npgsql;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static LedgerLens.Api.Tests.PostgreSqlApplication;
using static LedgerLens.Api.Tests.ReconciliationIntegrationTests;

namespace LedgerLens.Api.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class ReportingIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BookingScopeUsesInclusiveDatesAndExactTotalsIndependentOfPagination()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 80_000);
        await AddInvoiceAsync(app, fixture.OrganizationId, "OTHER-INVOICE", 50_000,
            DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30));
        await AddPaymentAsync(app, fixture, fixture.FirstAccount, "installment", 50_000);
        await AddPaymentAsync(app, fixture, fixture.FirstAccount, "unmatched", 20_000, 5, null);
        await AddPaymentAsync(app, fixture, fixture.FirstAccount, "debit", -10_000, 5, null);
        await AddPaymentAsync(app, fixture, fixture.FirstAccount, "later", 12_345, 6, null);
        await AddPaymentAsync(app, fixture, fixture.SecondAccount, "other", 9_007_199_254_740_993, 5, null);
        using var analyst = app.CreateBrowser();
        await SignInAsync(analyst, fixture.Finance);
        using var run = await StartAsync(analyst, fixture.OrganizationId, fixture.FirstAccount, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, run.StatusCode);

        var reports = $"/api/v1/organizations/{fixture.OrganizationId}/reporting";
        var scope = $"?bankAccountId={fixture.FirstAccount}&from=2026-11-04&to=2026-11-05";
        var overview = await Get(analyst, reports + "/overview" + scope);
        Assert.Equal("130000", Text(overview, "invoiceMinor"));
        Assert.Equal("80000", Text(overview, "outstandingMinor"));
        Assert.Equal("70000", Text(overview, "eligibleBankMinor"));
        Assert.Equal("50000", Text(overview, "netReconciledMinor"));
        Assert.Equal("20000", Text(overview, "unallocatedBankMinor"));
        Assert.Equal("71.43", Text(overview, "reconciliationRate"));
        Assert.Equal("50000", Text(overview.GetProperty("invoiceAging")[1], "amountMinor"));
        Assert.Equal("30000", Text(overview.GetProperty("invoiceAging")[4], "amountMinor"));
        Assert.Equal("70000", Text(Assert.Single(overview.GetProperty("activity").EnumerateArray()), "receivedMinor"));

        var bank = await Get(analyst, reports + "/unallocatedBank" + scope + "&pageSize=1");
        Assert.Equal("20000", Text(bank.GetProperty("totals"), "remaining"));
        Assert.Equal("unmatched", Text(Assert.Single(bank.GetProperty("rows").EnumerateArray()), "reference"));
        var sizeOne = await Get(analyst, reports + "/invoices?status=Partial&pageSize=1");
        Assert.Equal("30000", Text(sizeOne.GetProperty("totals"), "remaining"));
        var pageTwo = await Get(analyst, reports + "/outstandingInvoices?page=2&pageSize=1&sort=oldest");
        Assert.Equal(2, pageTwo.GetProperty("totalCount").GetInt64());
        Assert.Single(pageTwo.GetProperty("rows").EnumerateArray());
        Assert.Equal("80000", Text(pageTwo.GetProperty("totals"), "remaining"));

        var large = await Get(analyst, reports + $"/overview?bankAccountId={fixture.SecondAccount}&from=2026-11-05&to=2026-11-05");
        Assert.Equal("9007199254740993", Text(large, "eligibleBankMinor"));
        Assert.Equal("0.00", Text(large, "reconciliationRate"));
        var emptyCohort = await Get(analyst, reports + "/overview?from=2026-11-07&to=2026-11-07");
        Assert.Null(Text(emptyCohort, "reconciliationRate"));
        Assert.Equal("80000", Text(emptyCohort, "outstandingMinor"));
        await AssertGetAsync(analyst, reports + "/overview?from=2026-11-07&to=2026-11-05", HttpStatusCode.BadRequest);
        await AssertGetAsync(analyst, reports + "/invoices?status=Resolved", HttpStatusCode.BadRequest);
        await AssertGetAsync(analyst, reports + "/runs?pageSize=101", HttpStatusCode.BadRequest);

        var findings = await Get(analyst, reports + "/openDiscrepancies?discrepancyType=UnmatchedBankTransaction");
        Assert.True(findings.GetProperty("totalCount").GetInt64() > 0);
        Assert.Null(Text(findings.GetProperty("totals"), "remaining"));
        var recentCount = overview.GetProperty("openDiscrepancyCount").GetInt64();
        Assert.True(recentCount > 0);
        Assert.Equal("80000", Text(overview, "openInvoiceExposureMinor"));
        Assert.Equal(recentCount, overview.GetProperty("discrepancyAging")[0].GetProperty("count").GetInt64());
        app.ImportClock.Offset = TimeSpan.FromDays(31);
        var aged = await Get(analyst, reports + "/overview");
        Assert.Equal(recentCount, aged.GetProperty("discrepancyAging")[2].GetProperty("count").GetInt64());
        var runs = await Get(analyst, reports + "/runs");
        Assert.Equal("2026-11-30", Text(Assert.Single(runs.GetProperty("rows").EnumerateArray()), "dueDate"));
        var imports = await Get(analyst, reports + "/imports?status=StatisticsUnavailable");
        Assert.Equal(3, imports.GetProperty("unknownCountRows").GetInt64());
        Assert.All(imports.GetProperty("rows").EnumerateArray(), row => Assert.Equal(JsonValueKind.Null, row.GetProperty("firstCount").ValueKind));
    }

    [Fact]
    public async Task ExportsOnlyAuthorizedFilteredRowsAndAuditsSuccess()
    {
        await using var app = new PostgreSqlApplication();
        var primary = await SetUpAsync(app, 10_000);
        var other = await SetUpAsync(app, 1);
        var auditorIdentity = await app.CreateUserAsync();
        var administratorIdentity = await app.CreateUserAsync();
        var empty = await app.CreateOrganizationAsync(administratorIdentity.User);
        await GrantAsync(app, primary.OrganizationId, auditorIdentity.User.Id, OrganizationRole.Auditor);
        await GrantAsync(app, empty.Id, auditorIdentity.User.Id, OrganizationRole.Reviewer);

        // Exercise formula markers, leading whitespace, and record separators in persisted source fields.
        var unsafeKey = " \t=1+2,\" across\r\nlines";
        var unsafeReference = "\u200B　＋1;2";
        await AddPaymentAsync(app, primary, primary.FirstAccount, unsafeKey, 1_234, 4, unsafeReference);
        await AddPaymentAsync(app, primary, primary.FirstAccount, "+second-day", 5_678, 5, "@note");
        await AddPaymentAsync(app, other, other.FirstAccount, "foreign-reference", 9999, 4, null);
        using var auditor = app.CreateBrowser();
        using var analyst = app.CreateBrowser();
        using var administrator = app.CreateBrowser();
        using var anonymous = app.CreateBrowser();
        await SignInAsync(auditor, auditorIdentity);
        await SignInAsync(analyst, primary.Finance);
        await SignInAsync(administrator, administratorIdentity);
        var reports = $"/api/v1/organizations/{primary.OrganizationId}/reporting";
        var foreign = $"/api/v1/organizations/{other.OrganizationId}/reporting";
        var emptyReports = $"/api/v1/organizations/{empty.Id}/reporting";
        var export = reports + "/unallocatedBank/export?from=2026-11-04&to=2026-11-04";
        await AssertGetAsync(anonymous, reports + "/overview", HttpStatusCode.Unauthorized);
        await AssertGetAsync(auditor, foreign + "/overview", HttpStatusCode.NotFound);
        await AssertGetAsync(auditor, foreign + "/invoices", HttpStatusCode.NotFound);
        await AssertGetAsync(auditor, reports + $"/overview?bankAccountId={other.FirstAccount}", HttpStatusCode.NotFound);
        await AssertGetAsync(administrator, emptyReports + "/overview", HttpStatusCode.Forbidden);
        var blank = await Get(auditor, emptyReports + "/overview");
        Assert.Equal("0", Text(blank, "outstandingMinor"));
        Assert.Null(Text(blank, "marketplaceGapMinor"));
        Assert.Null(Text(blank, "reconciliationRate"));
        Assert.Equal(0, (await Get(auditor, emptyReports + "/invoices")).GetProperty("totalCount").GetInt64());

        using var noCsrf = await SendAsync(auditor, HttpMethod.Post, export, csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        using var denied = await SendAsync(analyst, HttpMethod.Post, export);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var wrongOrganization = await SendAsync(auditor, HttpMethod.Post, foreign + "/invoices/export");
        Assert.Equal(HttpStatusCode.NotFound, wrongOrganization.StatusCode);
        using var invalid = await SendAsync(auditor, HttpMethod.Post, export + "&page=1");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var response = await SendAsync(auditor, HttpMethod.Post, export);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Matches("^ledgerlens-unallocatedbank-\\d{4}-\\d{2}-\\d{2}\\.csv$", response.Content.Headers.ContentDisposition?.FileNameStar ?? "");
        var csv = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("\"Text:  \t=1+2,\"\" across\r\nlines\"", csv);
        Assert.Contains("\"Text: " + unsafeReference + "\"", csv);
        Assert.EndsWith(",TRY,1234,0,1234\r\n", csv);
        Assert.DoesNotContain("second-day", csv);
        Assert.DoesNotContain("foreign-reference", csv);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var audit = await db.AuditEvents.SingleAsync(row => row.OrganizationId == primary.OrganizationId
            && row.Action.StartsWith("report.exported"), Ct);
        Assert.Equal("report.exported.UnallocatedBank", audit.Action);
        Assert.Equal(auditorIdentity.User.Id, audit.ActorId);
        Assert.Equal(0, await db.PaymentBalances.CountAsync(row => row.OrganizationId == primary.OrganizationId, Ct));
    }

    [Fact]
    public async Task CsvReadsAsRecordBoundedTextAndRejectsOversizeExports()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var reviewer = await app.CreateUserAsync();
        await GrantAsync(app, fixture.OrganizationId, reviewer.User.Id, OrganizationRole.Reviewer);
        using var browser = app.CreateBrowser();
        await SignInAsync(browser, reviewer);
        var report = $"/api/v1/organizations/{fixture.OrganizationId}/reporting/unallocatedBank/export";
        string[] references = ["+1", "-1", "@note", "＝1", "　\t-1", "\nline", " \"=1", "normal; with comma, and \"quotes\""];
        foreach (var text in references)
            await AddPaymentAsync(app, fixture, fixture.FirstAccount, Guid.NewGuid().ToString(), 123, reference: text);

        using var result = await SendAsync(browser, HttpMethod.Post, report);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var csv = await result.Content.ReadAsStringAsync(Ct);
        using var reader = new TextFieldParser(new StringReader(csv)) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        reader.SetDelimiters(",");
        Assert.Equal(11, reader.ReadFields()!.Length);
        var exported = new List<string>();
        while (!reader.EndOfData)
        {
            var fields = reader.ReadFields()!;
            Assert.Equal(11, fields.Length);
            Assert.Equal("123", fields[10]);
            exported.Add(fields[4]);
        }
        Assert.Equal(references.Take(references.Length - 1).Select(text => "Text: " + text)
            .Append(references[^1]).Order(StringComparer.Ordinal), exported.Order(StringComparer.Ordinal));

        await using var db = await ConnectAsync();
        await using var create = new NpgsqlCommand("""
            INSERT INTO "BankTransactions" ("Id", "OrganizationId", "BankAccountId", "ImportBatchId", "Source",
                "BookingDate", "ExternalKey", "Currency", "AmountMinor", "OriginalAmount", "SourceLocation")
            SELECT gen_random_uuid(), $1, $2, $3, 'fixture-bank', DATE '2026-11-05', 'bounded-' || i, 'TRY', 500, 'synthetic', 'row:2'
            FROM generate_series(1, 5001) i
            """, db);
        create.Parameters.AddWithValue(fixture.OrganizationId);
        create.Parameters.AddWithValue(fixture.FirstAccount);
        create.Parameters.AddWithValue(fixture.BankBatchId);
        Assert.Equal(5001, await create.ExecuteNonQueryAsync(Ct));
        using var oversize = await SendAsync(browser, HttpMethod.Post, report);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, oversize.StatusCode);
        using var sameDate = await SendAsync(browser, HttpMethod.Post, report + "?from=2026-11-04&to=2026-11-04");
        Assert.Equal(HttpStatusCode.OK, sameDate.StatusCode);
    }

    private static async Task<JsonElement> Get(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static string? Text(JsonElement element, string name) => element.GetProperty(name).GetString();
}
