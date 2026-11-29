using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LedgerLens.Domain.Marketplace;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Ingestion;
using LedgerLens.Infrastructure.Marketplace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static LedgerLens.Api.Tests.PostgreSqlApplication;
using static LedgerLens.Api.Tests.ReconciliationIntegrationTests;

namespace LedgerLens.Api.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class MarketplaceIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Header = "Type;Marketplace;Merchant;Id;OrderId;SettlementId;EventDate;BookingDate;Currency;Amount;Gross;Commission;ProcessingFee;TransactionFee;Refund;OtherDeduction;RefundMode;BankSource;BankAccount;SourceReference\n";
    private const string Original = "Order;market;seller;order;;payout;2026-11-14;;TRY;10000,00;;;;;;;;;;order-source\n";
    private const string Report = "Settlement;market;seller;payout;;;2026-11-16;2026-11-16;TRY;8100,00;10000;1600;100;0;0;0;;fixture-bank;first;payout-source\n";
    private const string Cash = "Refund;market;seller;cash;order;;2026-11-18;;TRY;150;;;;;;;Cash;fixture-bank;first;refund-source\n";
    private const string BankHeader = "AccountId;TransactionId;BookingDate;Amount;Currency;Reference;CounterpartyId\n";
    private const string Bank = "first;deposit;2026-11-16;8100;TRY;MKT/market/seller/payout;seller\nfirst;debit;2026-11-19;-150;TRY;REF/market/seller/cash;seller\n";

    [Fact]
    public async Task ReplaysAfterSupersessionAndCounterfactualWithoutChangingAuthoritativeEvidence()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        using var analyst = await Browser(app, fixture, OrganizationRole.FinanceAnalyst);
        using var admin = await Browser(app, fixture, OrganizationRole.Administrator);
        using var auditor = await Browser(app, fixture, OrganizationRole.Auditor);
        var root = Root(fixture);
        var commission = await RulesAsync(admin, root);

        var accepted = await PreviewAsync(analyst, root, Header + Original + Report, "marketplace-csv-v1");
        Assert.Equal(2, accepted.Accepted);
        var receipt = await ConfirmAsync(analyst, root, accepted);
        Assert.Equal(2, receipt.GetProperty("inserted").GetInt32());
        var repeat = await PreviewAsync(analyst, root, Header + Original + Report, "marketplace-csv-v1");
        Assert.True(repeat.IdenticalFile);
        Assert.Equal(receipt.GetProperty("batchId").GetGuid(), (await ConfirmAsync(analyst, root, repeat)).GetProperty("batchId").GetGuid());
        await ConfirmAsync(analyst, root, await PreviewAsync(analyst, root, BankHeader + Bank, "bank-csv-v1&source=fixture-bank"));

        var original = await CalculateAsync(analyst, fixture, "payout");
        var path = $"{root}/marketplace/calculations/{original.GetProperty("id").GetGuid()}";
        var before = await Get(analyst, path);
        var outcome = before.GetProperty("outcome");
        Assert.Equal("870000", outcome.GetProperty("expectedMinor").GetString());
        Assert.Equal("-60000", outcome.GetProperty("differenceMinor").GetString());
        Assert.Equal("EligibleDeposit", outcome.GetProperty("bankStatus").GetString());

        var boundaryEvidence = Header + Original.Replace("order;;payout;2026-11-14", "boundary-order;;boundary;2026-11-15", StringComparison.Ordinal)
            + Report.Replace(";payout;", ";boundary;", StringComparison.Ordinal);
        await ConfirmAsync(analyst, root, await PreviewAsync(analyst, root, boundaryEvidence, "marketplace-csv-v1"));
        var beforePublication = DateTimeOffset.UtcNow;
        var later = await DraftAsync(admin, root, "Commission", "0.15", start: "2026-11-15", supersedes: commission);
        var racingPublication = Post(admin, $"{root}/financial-rules/drafts/{later}/publish", null, HttpStatusCode.Created);
        var racingReplay = Get(auditor, path + "/reproduce");
        await Task.WhenAll(racingPublication, racingReplay);
        Assert.True((await racingReplay).GetProperty("matchesStored").GetBoolean());
        var duplicateCalculation = await CalculateAsync(analyst, fixture, "payout");
        Assert.Equal(original.GetProperty("resultFingerprint").GetString(), duplicateCalculation.GetProperty("resultFingerprint").GetString());
        var underpaid = Assert.Single((await Get(auditor, root + "/reconciliation/investigations?kind=UnderpaidSettlement")).EnumerateArray());
        var item = underpaid.GetProperty("investigation");
        Assert.Equal(1, item.GetProperty("version").GetInt32());
        var observations = await Get(auditor, $"{root}/reconciliation/investigations/{item.GetProperty("id").GetGuid()}/observations");
        Assert.Equal(2, observations.GetArrayLength());
        var report = await Get(auditor, root + "/reporting/settlements");
        Assert.Equal(2, report.GetProperty("totalCount").GetInt64());
        Assert.Equal(1, report.GetProperty("totals").GetProperty("knownRemaining").GetInt64());
        Assert.Equal("-60000", report.GetProperty("totals").GetProperty("remaining").GetString());
        Assert.Contains(report.GetProperty("rows").EnumerateArray(), row => row.GetProperty("status").GetString() == "NotCalculated"
            && row.GetProperty("applied").ValueKind == JsonValueKind.Null);
        var originalText = before.GetRawText();
        Assert.Equal(originalText, (await Get(auditor, path)).GetRawText());
        Assert.True((await Get(auditor, path + "/reproduce")).GetProperty("matchesStored").GetBoolean());
        var scenario = await Post(auditor, path + "/scenario", new { commissionRate = "0.15" });
        Assert.Equal("840000", scenario.GetProperty("recalculated").GetProperty("expectedMinor").GetString());
        Assert.Equal("-30000", scenario.GetProperty("expectedChangeMinor").GetString());
        await StatusAsync(auditor, path + "/scenario", new { commissionRate = "0.15" }, HttpStatusCode.BadRequest, csrf: false);
        await StatusAsync(auditor, path + "/scenario", new { commissionRate = "0.15", expectedMinor = "1" }, HttpStatusCode.BadRequest);
        var alternateVersion = await Post(auditor, path + "/scenario", new { alternativeRuleId = later });
        Assert.Equal("840000", alternateVersion.GetProperty("recalculated").GetProperty("expectedMinor").GetString());
        var knownBefore = await Post(analyst, root + "/marketplace/calculations", Calculation(fixture, "boundary", beforePublication), HttpStatusCode.Created);
        var historicalReport = await Get(auditor, root + "/reporting/settlements?status=NotCalculated");
        Assert.Equal("boundary", Assert.Single(historicalReport.GetProperty("rows").EnumerateArray()).GetProperty("reference").GetString());
        var knownNow = await CalculateAsync(analyst, fixture, "boundary");
        Assert.Equal("870000", (await Get(analyst, $"{root}/marketplace/calculations/{knownBefore.GetProperty("id").GetGuid()}"))
            .GetProperty("outcome").GetProperty("expectedMinor").GetString());
        Assert.Equal("840000", (await Get(analyst, $"{root}/marketplace/calculations/{knownNow.GetProperty("id").GetGuid()}"))
            .GetProperty("outcome").GetProperty("expectedMinor").GetString());

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(4, await db.MarketplaceCalculations.CountAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.False(await db.MarketplaceBankDecisions.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.False(await db.PaymentBalances.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        using var outsider = app.CreateBrowser();
        await SignInAsync(outsider, await app.CreateUserAsync());
        await AssertGetAsync(outsider, path, HttpStatusCode.NotFound);
        await AssertGetAsync(outsider, root + "/financial-rules", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PostgreSqlRejectsConcurrentOverlapsAndRuntimeCannotRewritePublication()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        using var admin = await Browser(app, fixture, OrganizationRole.Administrator);
        using var auditor = await Browser(app, fixture, OrganizationRole.Auditor);
        using var analyst = await Browser(app, fixture, OrganizationRole.FinanceAnalyst);
        var root = Root(fixture);
        var first = await DraftAsync(admin, root, "Commission", "0.12");
        var second = await DraftAsync(admin, root, "Commission", "0.15");
        await StatusAsync(auditor, $"{root}/financial-rules/drafts/{first}/publish", null, HttpStatusCode.Forbidden);
        await StatusAsync(analyst, $"{root}/financial-rules/drafts/{first}/publish", null, HttpStatusCode.Forbidden);
        Assert.Equal(0, (await Get(auditor, root + "/financial-rules")).GetArrayLength());

        await using var one = await ConnectAsync();
        await using var two = await ConnectAsync();
        await using var transaction = await one.BeginTransactionAsync(Ct);
        var actor = await AdministratorAsync(app, fixture);
        async Task<int> PublishSql(NpgsqlConnection connection, Guid id, NpgsqlTransaction? active = null)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "FinancialRulePublications" ("DraftId", "OrganizationId", "Marketplace", "Kind", "PublishedBy", "PublishedAt")
                VALUES ($1, $2, 'market', 'Commission', $3, clock_timestamp())
                """, connection, active);
            command.Parameters.AddWithValue(id);
            command.Parameters.AddWithValue(fixture.OrganizationId);
            command.Parameters.AddWithValue(actor);
            return await command.ExecuteNonQueryAsync(Ct);
        }

        Assert.Equal(1, await PublishSql(one, first, transaction));
        var blocked = PublishSql(two, second);
        await transaction.CommitAsync(Ct);
        Assert.Equal(PostgresErrorCodes.ExclusionViolation, (await Assert.ThrowsAsync<PostgresException>(() => blocked)).SqlState);
        await StatusAsync(admin, $"{root}/financial-rules/drafts/{second}/publish", null, HttpStatusCode.Conflict);
        var only = Assert.Single((await Get(auditor, root + "/financial-rules")).EnumerateArray());
        Assert.Equal(first, only.GetProperty("id").GetGuid());
        await using var update = new NpgsqlCommand("""UPDATE "FinancialRuleDrafts" SET "Rate" = 0.5""", one);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync(Ct))).SqlState);
    }

    [Fact]
    public async Task SharedDepositCapacityAndConfirmedCashRefundRemainConserved()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 1_000_000);
        var root = Root(fixture);
        using var administrator = await Browser(app, fixture, OrganizationRole.Administrator);
        using var analyst = await Browser(app, fixture, OrganizationRole.FinanceAnalyst);
        using var reviewer = await Browser(app, fixture, OrganizationRole.Reviewer);
        using var secondReviewer = await Browser(app, fixture, OrganizationRole.Reviewer);
        await RulesAsync(administrator, root);
        await ConfirmAsync(analyst, root, await PreviewAsync(analyst, root, Header + Original + Report + Cash, "marketplace-csv-v1"));
        var repeated = await PreviewAsync(analyst, root, Header + Cash, "marketplace-csv-v1");
        Assert.Equal(1, repeated.Duplicates);
        Assert.Equal(0, (await ConfirmAsync(analyst, root, repeated)).GetProperty("inserted").GetInt32());
        await ConfirmAsync(analyst, root, await PreviewAsync(analyst, root, BankHeader + Bank, "bank-csv-v1&source=fixture-bank"));
        var run = await CalculateAsync(analyst, fixture, "payout");
        var path = $"{root}/marketplace/calculations/{run.GetProperty("id").GetGuid()}";
        var input = (await Get(reviewer, path)).GetProperty("input");
        var deposit = Assert.Single(input.GetProperty("deposits").EnumerateArray()).GetProperty("source").GetProperty("id").GetGuid();
        var payout = input.GetProperty("report").GetProperty("source").GetProperty("id").GetGuid();
        var decisionPath = root + "/marketplace/bank-decisions";
        var decision = new BankRequest(Guid.NewGuid(), payout, deposit, run.GetProperty("id").GetGuid(),
            run.GetProperty("financialRevision").GetString()!, "Verify the independently referenced bank credit.");
        await StatusAsync(administrator, decisionPath, decision, HttpStatusCode.Forbidden);
        await StatusAsync(analyst, decisionPath, decision, HttpStatusCode.Forbidden);
        await StatusAsync(reviewer, decisionPath, decision, HttpStatusCode.BadRequest, csrf: false);
        await StatusAsync(reviewer, decisionPath, decision with { BankTransactionId = Guid.NewGuid() }, HttpStatusCode.NotFound);
        await StatusAsync(reviewer, decisionPath, new
        {
            decision.RequestId, decision.RecordId, decision.BankTransactionId, decision.RunId, decision.FinancialRevision,
            decision.Reason, amountMinor = "1"
        }, HttpStatusCode.BadRequest);
        await using (var migrator = await ConnectAsync(migrator: true))
        {
            var guard = "m6_rollback_" + Guid.NewGuid().ToString("N");
            await using var create = new NpgsqlCommand($"""
                CREATE FUNCTION {guard}() RETURNS trigger LANGUAGE plpgsql AS $test$
                BEGIN RAISE EXCEPTION 'Synthetic transaction rollback'; END;
                $test$;
                CREATE CONSTRAINT TRIGGER {guard} AFTER INSERT ON "AuditEvents" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW WHEN (NEW."OrganizationId" = '{fixture.OrganizationId:D}' AND NEW."Action" = 'marketplace.deposit-reconciled')
                EXECUTE FUNCTION {guard}();
                """, migrator);
            await create.ExecuteNonQueryAsync(Ct);
            try
            {
                await StatusAsync(reviewer, decisionPath, decision, HttpStatusCode.InternalServerError);
                await using var inspection = app.Services.CreateAsyncScope();
                var ledger = inspection.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
                Assert.False(await ledger.PaymentBalances.AnyAsync(value => value.BankTransactionId == deposit, Ct));
                Assert.False(await ledger.MarketplaceBankDecisions.AnyAsync(value => value.RecordId == payout, Ct));
                Assert.Equal(decision.FinancialRevision,
                    (await Get(reviewer, root + "/marketplace/financial-revision")).GetProperty("financialRevision").GetString());
            }
            finally
            {
                await using var remove = new NpgsqlCommand($"""DROP TRIGGER {guard} ON "AuditEvents"; DROP FUNCTION {guard}();""", migrator);
                await remove.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }
        var race = await Task.WhenAll(SendAsync(reviewer, HttpMethod.Post, decisionPath, decision),
            SendAsync(secondReviewer, HttpMethod.Post, decisionPath, decision with { RequestId = Guid.NewGuid() }));
        try
        {
            Assert.Contains(race, item => item.StatusCode == HttpStatusCode.Created);
            Assert.Contains(race, item => item.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in race) response.Dispose(); }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var confirmedDeposit = await db.MarketplaceBankDecisions.AsNoTracking().SingleAsync(value => value.RecordId == payout, Ct);
        await using var runtime = await ConnectAsync();
        await using var reuse = new NpgsqlCommand("""
            INSERT INTO "ReconciliationAllocations"
                ("Id", "OrganizationId", "BankTransactionId", "BankAccountId", "RunId", "InvoiceId", "Currency", "AmountMinor", "InvoiceBefore", "InvoiceAfter")
            VALUES (gen_random_uuid(), $1, $2, $3, $4, $5, 'TRY', 810000, 1000000, 190000)
            """, runtime);
        reuse.Parameters.AddWithValue(fixture.OrganizationId);
        reuse.Parameters.AddWithValue(deposit);
        reuse.Parameters.AddWithValue(fixture.FirstAccount);
        reuse.Parameters.AddWithValue(decision.RunId!.Value);
        reuse.Parameters.AddWithValue(fixture.InvoiceId);
        var rejected = await Assert.ThrowsAsync<PostgresException>(() => reuse.ExecuteNonQueryAsync(Ct));
        Assert.Equal(PostgresErrorCodes.CheckViolation, rejected.SqlState);
        Assert.Contains("unused bank funds", rejected.MessageText, StringComparison.Ordinal);
        var retryClient = race[0].StatusCode == HttpStatusCode.Created ? reviewer : secondReviewer;
        await Post(retryClient, decisionPath, decision with { RequestId = confirmedDeposit.RequestId });

        var refund = await db.MarketplaceRecords.SingleAsync(value => value.OrganizationId == fixture.OrganizationId
            && value.RefundMode == RefundMode.Cash, Ct);
        var debit = await db.BankTransactions.SingleAsync(value => value.OrganizationId == fixture.OrganizationId && value.ExternalKey == "debit", Ct);
        var cash = new BankRequest(Guid.NewGuid(), refund.Id, debit.Id, null,
            (await Get(reviewer, root + "/marketplace/financial-revision")).GetProperty("financialRevision").GetString()!, "Verify cash refund from bank debit.");
        await Post(reviewer, decisionPath, cash, HttpStatusCode.Created);
        Assert.Equal(0, (await db.PaymentBalances.SingleAsync(row => row.BankTransactionId == deposit, Ct)).RemainingMinor);
        Assert.False(await db.PaymentBalances.AnyAsync(row => row.BankTransactionId == debit.Id, Ct));
        Assert.Equal(2, await db.MarketplaceBankDecisions.CountAsync(row => row.OrganizationId == fixture.OrganizationId, Ct));
        Assert.Equal(2, await db.AuditEvents.CountAsync(row => row.OrganizationId == fixture.OrganizationId
            && (row.Action == "marketplace.deposit-reconciled" || row.Action == "marketplace.cash-refund-confirmed"), Ct));
        var overview = await Get(reviewer, root + "/reporting/overview");
        Assert.Equal("810000", overview.GetProperty("eligibleBankMinor").GetString());
        Assert.Equal("810000", overview.GetProperty("netReconciledMinor").GetString());
        Assert.Equal("0", overview.GetProperty("unallocatedBankMinor").GetString());
        Assert.Equal("100.00", overview.GetProperty("reconciliationRate").GetString());
        Assert.Equal("60000", overview.GetProperty("marketplaceGapMinor").GetString());
        Assert.Equal(5, overview.GetProperty("insertedImportRows").GetInt64());
        Assert.Equal(1, overview.GetProperty("duplicateImportRows").GetInt64());
        var report = await Get(reviewer, root + "/reporting/settlements?marketplace=market&from=2026-11-16&to=2026-11-16");
        var settlement = Assert.Single(report.GetProperty("rows").EnumerateArray());
        Assert.Equal("810000", settlement.GetProperty("original").GetString());
        Assert.Equal("870000", settlement.GetProperty("applied").GetString());
        Assert.Equal("-60000", settlement.GetProperty("remaining").GetString());
        using var csv = await SendAsync(reviewer, HttpMethod.Post, root + "/reporting/settlements/export?marketplace=market");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.EndsWith(",TRY,810000,870000,-60000\r\n", await csv.Content.ReadAsStringAsync(Ct));
        var balances = await Get(reviewer, $"{root}/marketplace/historical-balances?bankAccountId={fixture.FirstAccount}&businessCutoff=2026-11-30");
        Assert.Equal("0", Assert.Single(balances.GetProperty("payments").EnumerateArray()).GetProperty("remainingMinor").GetString());
        var beforeDeposit = await Get(reviewer, $"{root}/marketplace/historical-balances?bankAccountId={fixture.FirstAccount}&businessCutoff=2026-11-30&recordedCutoff={DateParameter(confirmedDeposit.DecidedAt.AddTicks(-10))}");
        Assert.Equal("810000", Assert.Single(beforeDeposit.GetProperty("payments").EnumerateArray()).GetProperty("remainingMinor").GetString());
    }

    [Fact]
    public async Task RecordedCutoffExcludesLateImportsAndRefundCapacityRejectsConcurrentConfirmation()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var root = Root(fixture);
        using var analyst = await Browser(app, fixture, OrganizationRole.FinanceAnalyst);
        using var other = app.CreateBrowser();
        await SignInAsync(other, fixture.Finance);
        var earlier = DateTimeOffset.UtcNow.AddSeconds(-1);
        await ConfirmAsync(analyst, root, await PreviewAsync(analyst, root, Header + Original, "marketplace-csv-v1"));
        await StatusAsync(analyst, root + "/marketplace/calculations", Calculation(fixture, "payout", earlier), HttpStatusCode.NotFound);

        var missing = await CalculateAsync(analyst, fixture, "payout");
        var detail = await Get(analyst, $"{root}/marketplace/calculations/{missing.GetProperty("id").GetGuid()}");
        Assert.Equal("MissingSettlement", Assert.Single(detail.GetProperty("outcome").GetProperty("attribution").EnumerateArray()).GetProperty("category").GetString());

        const string first = "Refund;market;seller;one;order;payout;2026-11-15;;TRY;6000;;;;;;;Settlement;;;first-refund\n";
        const string second = "Refund;market;seller;two;order;payout;2026-11-15;;TRY;6000;;;;;;;Settlement;;;second-refund\n";
        var previews = await Task.WhenAll(PreviewAsync(analyst, root, Header + first, "marketplace-csv-v1"),
            PreviewAsync(other, root, Header + second, "marketplace-csv-v1"));
        Assert.All(previews, preview => Assert.True(preview.CanConfirm));
        var responses = await Task.WhenAll(SendAsync(analyst, HttpMethod.Post, $"{root}/imports/previews/{previews[0].PreviewId}/confirm"),
            SendAsync(other, HttpMethod.Post, $"{root}/imports/previews/{previews[1].PreviewId}/confirm"));
        try
        {
            Assert.Contains(responses, item => item.StatusCode == HttpStatusCode.OK);
            Assert.Contains(responses, item => item.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in responses) response.Dispose(); }

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(600_000, (await db.MarketplaceRecords.SingleAsync(value => value.OrganizationId == fixture.OrganizationId
            && value.Kind == MarketplaceRecordKind.Refund, Ct)).AmountMinor);
        var contradictory = await PreviewAsync(analyst, root, Header + Original.Replace("10000,00", "9999,00", StringComparison.Ordinal),
            "marketplace-csv-v1");
        Assert.Equal(1, contradictory.Conflicts);
        Assert.Single(await db.AuditEvents.Where(value => value.OrganizationId == fixture.OrganizationId
            && value.Action == "marketplace.import-conflict").ToArrayAsync(Ct));
    }

    [Fact]
    public async Task ReconstructsAnM5AllocationAndLaterReversalAcrossBusinessAndRecordedCutoffs()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        using var analyst = await Browser(app, fixture, OrganizationRole.FinanceAnalyst);
        using var reviewer = await Browser(app, fixture, OrganizationRole.Reviewer);
        var payment = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "historical-payment", 10_000);
        var beforePosting = DateTimeOffset.UtcNow;
        using var started = await StartAsync(analyst, fixture.OrganizationId, fixture.FirstAccount, Guid.NewGuid());
        var run = (await Read(started, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var afterPosting = DateTimeOffset.UtcNow;
        var root = Root(fixture);
        var allocations = $"{root}/reconciliation/runs/{run}/automatic-allocations";
        var allocation = Assert.Single((await Get(reviewer, allocations)).EnumerateArray()).GetProperty("id").GetGuid();
        var opened = await Post(analyst, $"{allocations}/{allocation}/review",
            new { requestId = Guid.NewGuid(), reason = "Review original payment allocation." });
        var path = $"{root}/reconciliation/investigations/{opened.GetProperty("caseId").GetGuid()}";
        var current = await Get(reviewer, path);
        await Post(reviewer, path + "/decisions", new
        {
            requestId = Guid.NewGuid(), runId = run, financialRevision = current.GetProperty("financialRevision").GetString(),
            caseVersion = current.GetProperty("investigation").GetProperty("version").GetInt32(),
            action = "Reverse", allocationId = allocation, amountMinor = "3000", reason = "Correct part of the original allocation."
        });

        var url = $"{root}/marketplace/historical-balances?bankAccountId={fixture.FirstAccount}";
        var before = await Get(reviewer, $"{url}&businessCutoff=2026-11-30&recordedCutoff={DateParameter(beforePosting)}");
        var posted = await Get(reviewer, $"{url}&businessCutoff=2026-11-30&recordedCutoff={DateParameter(afterPosting)}");
        var reversed = await Get(reviewer, $"{url}&businessCutoff=2026-11-30");
        var earlyBusiness = await Get(reviewer, $"{url}&businessCutoff=2026-11-03");
        AssertBalance(before, "10000");
        AssertBalance(posted, "0");
        AssertBalance(reversed, "3000");
        Assert.Equal(0, earlyBusiness.GetProperty("payments").GetArrayLength());
        Assert.Equal("10000", Assert.Single(earlyBusiness.GetProperty("invoices").EnumerateArray()).GetProperty("remainingMinor").GetString());
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(3_000, (await db.PaymentBalances.SingleAsync(value => value.BankTransactionId == payment, Ct)).RemainingMinor);
    }

    [Fact]
    public async Task MissingRulesRemainUnresolvedAndOversizedScopesCannotCreateRuns()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var root = Root(fixture);
        using var analyst = await Browser(app, fixture, OrganizationRole.FinanceAnalyst);
        var receipt = await ConfirmAsync(analyst, root, await PreviewAsync(analyst, root, Header + Original + Report, "marketplace-csv-v1"));
        var run = await CalculateAsync(analyst, fixture, "payout");
        var detail = await Get(analyst, $"{root}/marketplace/calculations/{run.GetProperty("id").GetGuid()}");
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("outcome").GetProperty("expectedMinor").ValueKind);
        Assert.Equal("MissingOrIncorrectRule",
            Assert.Single(detail.GetProperty("outcome").GetProperty("attribution").EnumerateArray()).GetProperty("category").GetString());

        await using var runtime = await ConnectAsync();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO "MarketplaceRecords" ("Id", "OrganizationId", "ImportBatchId", "Source", "Marketplace", "Merchant", "Kind", "Key",
                "SettlementKey", "EventDate", "Currency", "AmountMinor", "GrossMinor", "CommissionMinor", "ProcessingMinor",
                "FixedMinor", "RefundMinor", "OtherMinor", "SourceReference", "OriginalValues", "Row")
            SELECT gen_random_uuid(), $1, $2, 'marketplace-csv-v1', 'market', 'seller', 'Order', 'large-' || number,
                'large', DATE '2026-11-14', 'TRY', 1, 0, 0, 0, 0, 0, 0, 'synthetic', '[]', number + 1
            FROM generate_series(1, 2001) AS number
            """, runtime);
        insert.Parameters.AddWithValue(fixture.OrganizationId);
        insert.Parameters.AddWithValue(receipt.GetProperty("batchId").GetGuid());
        Assert.Equal(2001, await insert.ExecuteNonQueryAsync(Ct));
        await StatusAsync(analyst, root + "/marketplace/calculations", Calculation(fixture, "large"), HttpStatusCode.UnprocessableEntity);
        var runs = await Get(analyst, root + "/marketplace/calculations");
        Assert.Single(runs.EnumerateArray());
    }

    private static void AssertBalance(JsonElement value, string expected)
    {
        Assert.Equal(expected, Assert.Single(value.GetProperty("invoices").EnumerateArray()).GetProperty("remainingMinor").GetString());
        Assert.Equal(expected, Assert.Single(value.GetProperty("payments").EnumerateArray()).GetProperty("remainingMinor").GetString());
    }

    private static string DateParameter(DateTimeOffset value) => Uri.EscapeDataString(value.ToString("O"));
    private static string Root(Fixture fixture) => $"/api/v1/organizations/{fixture.OrganizationId}";
    private static object Calculation(Fixture fixture, string key, DateTimeOffset? known = null) =>
        new { requestId = Guid.NewGuid(), bankAccountId = fixture.FirstAccount, marketplace = "market", merchant = "seller",
            settlementKey = key, businessCutoff = "2026-11-30", recordedCutoff = known };
    private static Task<JsonElement> CalculateAsync(HttpClient client, Fixture fixture, string key) =>
        Post(client, Root(fixture) + "/marketplace/calculations", Calculation(fixture, key), HttpStatusCode.Created);

    private static async Task<Guid> AdministratorAsync(PostgreSqlApplication app, Fixture fixture)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        return await db.Memberships.Where(value => value.OrganizationId == fixture.OrganizationId && value.Role == OrganizationRole.Administrator)
            .Select(value => value.UserId).Order().FirstAsync(Ct);
    }

    private static async Task<HttpClient> Browser(PostgreSqlApplication app, Fixture fixture, OrganizationRole role)
    {
        var identity = role == OrganizationRole.FinanceAnalyst ? fixture.Finance : await app.CreateUserAsync();
        if (role != OrganizationRole.FinanceAnalyst)
            await GrantAsync(app, fixture.OrganizationId, identity.User.Id, role);
        var browser = app.CreateBrowser();
        await SignInAsync(browser, identity);
        return browser;
    }

    private static async Task<Guid> RulesAsync(HttpClient admin, string root)
    {
        var ids = new List<Guid>();
        foreach (var terms in new[] { ("Commission", "0.12", (string?)null), ("Processing", "0.01", null), ("Refund", "1", null),
                     ("TransactionFee", null, "0"), ("OtherDeduction", null, "0") })
        {
            var id = await DraftAsync(admin, root, terms.Item1, terms.Item2, terms.Item3);
            await Post(admin, $"{root}/financial-rules/drafts/{id}/publish", null, HttpStatusCode.Created);
            ids.Add(id);
        }
        return ids[0];
    }

    private static async Task<Guid> DraftAsync(HttpClient admin, string root, string kind, string? rate, string? fixedMinor = null,
        string start = "2026-11-01", Guid? supersedes = null)
    {
        var draft = await Post(admin, root + "/financial-rules/drafts", new
        {
            requestId = Guid.NewGuid(), marketplace = "market", kind, start, rate, fixedMinor,
            rounding = "AwayFromZero", supersedesId = supersedes, reason = "Approved synthetic marketplace terms."
        }, HttpStatusCode.Created);
        return draft.GetProperty("id").GetGuid();
    }

    private static async Task<ImportReport> PreviewAsync(HttpClient client, string root, string csv, string format)
    {
        using var upload = new HttpRequestMessage(HttpMethod.Post, $"{root}/imports/previews?format={format}");
        upload.Content = new StringContent(csv, Encoding.UTF8, new MediaTypeHeaderValue("text/csv"));
        upload.Headers.Add("X-CSRF-TOKEN", await VerificationTokenAsync(client));
        using var response = await client.SendAsync(upload, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ImportReport>(new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }
        }, Ct))!;
    }

    private static Task<JsonElement> ConfirmAsync(HttpClient client, string root, ImportReport report)
    {
        Assert.True(report.CanConfirm, JsonSerializer.Serialize(report));
        return Post(client, $"{root}/imports/previews/{report.PreviewId}/confirm", null);
    }

    private static async Task<JsonElement> Get(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Ct);
        return await Read(response, HttpStatusCode.OK);
    }

    private static async Task<JsonElement> Post(HttpClient client, string path, object? body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await SendAsync(client, HttpMethod.Post, path, body);
        return await Read(response, expected);
    }

    private static async Task StatusAsync(HttpClient client, string path, object? body, HttpStatusCode expected, bool csrf = true)
    {
        using var response = await SendAsync(client, HttpMethod.Post, path, body, csrf);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response, HttpStatusCode expected)
    {
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{response.StatusCode} {raw}");
        using var json = JsonDocument.Parse(raw);
        return json.RootElement.Clone();
    }

    private sealed record BankRequest(Guid RequestId, Guid RecordId, Guid BankTransactionId, Guid? RunId, string FinancialRevision, string Reason);
}
