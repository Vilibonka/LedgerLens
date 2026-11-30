using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static LedgerLens.Api.Tests.ReconciliationIntegrationTests;

namespace LedgerLens.Api.Tests;

[Trait("Category", "PostgreSQL")]
public sealed class InvestigationIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CombinedProposalRemainsEvidenceUntilAnIndependentReviewerPostsWithinLiveCapacity()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 4_000);
        var foreign = await SetUpAsync(app, 6_000);
        var second = await AddInvoiceAsync(app, fixture.OrganizationId, "SYN2026000000042", 6_000);
        var payment = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "combined", 10_000, reference: null);
        using var finance = await AnalystAsync(app, fixture);
        using var outsider = await AnalystAsync(app, foreign);
        using var reviewer = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        using var competitor = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        using var auditor = await ReaderAsync(app, fixture, OrganizationRole.Auditor);
        using var forbidden = await StartAsync(auditor, fixture.OrganizationId, fixture.FirstAccount, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var run = await RunAsync(finance, fixture);
        var path = await CaseAsync(auditor, fixture, "UnmatchedBankTransaction", transaction: payment);
        var detail = await auditor.GetFromJsonAsync<JsonElement>(path, Ct);
        var search = detail.GetProperty("evidence").GetProperty("subsetSearch");
        Assert.Equal("Complete", search.GetProperty("status").GetString());
        Assert.Equal("bounded-subset-sum-v1", detail.GetProperty("observationVersion").GetString());
        var combination = Assert.Single(search.GetProperty("combinations").EnumerateArray());
        Assert.Equal("10000", combination.GetProperty("totalMinor").GetString());
        Assert.Equal("0", combination.GetProperty("paymentRemainingMinor").GetString());
        Assert.Equal(2, detail.GetProperty("invoices").GetArrayLength());
        var lines = combination.GetProperty("lines").EnumerateArray()
            .ToDictionary(value => value.GetProperty("invoiceId").GetGuid(), value => value.GetProperty("proposedMinor").GetString());
        Assert.Equal("4000", lines[fixture.InvoiceId]);
        Assert.Equal("6000", lines[second]);
        var matchingReview = await auditor.GetFromJsonAsync<JsonElement>(
            CaseRoute(fixture.OrganizationId) + "?candidates=true", Ct);
        Assert.Single(matchingReview.EnumerateArray());
        await PostgreSqlApplication.AssertGetAsync(outsider, path, HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(outsider,
            path.Replace(fixture.OrganizationId.ToString(), foreign.OrganizationId.ToString(), StringComparison.Ordinal),
            HttpStatusCode.NotFound);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(["4000", "6000"], detail.GetProperty("current").GetProperty("invoices").EnumerateArray()
            .Select(value => value.GetProperty("outstandingMinor").GetString()).Order().ToArray());
        Assert.Equal("10000", detail.GetProperty("current").GetProperty("payments")[0].GetProperty("availableMinor").GetString());
        Assert.Equal(0, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
        Assert.Empty(await db.ReconciliationAllocations.Where(value => value.OrganizationId == fixture.OrganizationId).ToArrayAsync(Ct));

        var intent = await RequestAsync(reviewer, path, new()
        {
            Action = "Allocate", Postings = [new(payment, fixture.InvoiceId, "4000"), new(payment, second, "6000")]
        });
        using var denied = await SendAsync(finance, path, intent);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var csrf = await SendAsync(reviewer, path, intent, csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        using var foreignInvoice = await SendAsync(reviewer, path,
            intent with { Postings = [new(payment, foreign.InvoiceId, "6000")] });
        Assert.Equal(HttpStatusCode.Conflict, foreignInvoice.StatusCode);
        using var excess = await SendAsync(reviewer, path,
            intent with { Postings = [new(payment, fixture.InvoiceId, "4000"), new(payment, second, "6001")] });
        Assert.Equal(HttpStatusCode.Conflict, excess.StatusCode);
        using var forgedApproval = await SendAsync(reviewer, path,
            intent with { Action = "ConfirmCandidate", Postings = null, CandidateInvoiceId = second });
        Assert.Equal(HttpStatusCode.BadRequest, forgedApproval.StatusCode);
        await db.Memberships.Where(value => value.OrganizationId == fixture.OrganizationId
            && value.UserId == fixture.Finance.User.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(value => value.Role, OrganizationRole.Reviewer), Ct);
        using var selfReview = await SendAsync(finance, path, intent);
        Assert.Equal(HttpStatusCode.Forbidden, selfReview.StatusCode);

        await using var gate = await ConnectAsync();
        await using var probe = await ConnectAsync();
        await using var hold = await gate.BeginTransactionAsync(Ct);
        await LockOrganizationAsync(gate, hold, fixture.OrganizationId);
        var accepted = SendAsync(reviewer, path, intent);
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 1);
        var rival = SendAsync(competitor, path, intent with { RequestId = Guid.NewGuid() });
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 2);
        await hold.CommitAsync(Ct);
        using var firstResponse = await accepted;
        using var secondResponse = await rival;
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        await AssertProblemAsync(secondResponse, "stale-review");
        await AssertInvoiceAsync(db, fixture.InvoiceId, 0);
        await AssertInvoiceAsync(db, second, 0);
        await AssertPaymentAsync(db, payment, 0);
        Assert.Equal(1, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
        Assert.Equal(2, await db.ReconciliationAllocations.CountAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.Equal(1, await db.AuditEvents.CountAsync(value => value.OrganizationId == fixture.OrganizationId
            && value.Action == "investigation.Allocate", Ct));
        var replay = $"/api/v1/organizations/{fixture.OrganizationId}/reconciliation/runs/{run}/reproduce";
        Assert.True((await auditor.GetFromJsonAsync<JsonElement>(replay, Ct)).GetProperty("matchesStored").GetBoolean());
        Assert.Equal(search.GetRawText(), (await auditor.GetFromJsonAsync<JsonElement>(path, Ct)).GetProperty("evidence")
            .GetProperty("subsetSearch").GetRawText());
    }

    [Fact]
    public async Task OperationalTimeoutWritesNothingAndTheSameRequestCanBeRetried()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 4_000);
        var payment = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "automatic", 4_000);
        using var finance = await AnalystAsync(app, fixture);
        var request = Guid.NewGuid();
        app.ImportClock.ExpireReconciliationEvaluation = true;
        using var timeout = await StartAsync(finance, fixture.OrganizationId, fixture.FirstAccount, request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, timeout.StatusCode);
        Assert.Equal("urn:ledgerlens:evaluation-timeout", (await timeout.Content.ReadFromJsonAsync<JsonElement>(Ct))
            .GetProperty("type").GetString());
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.False(await db.ReconciliationRuns.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.False(await db.InvestigationObservations.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.False(await db.AuditEvents.AnyAsync(value => value.OrganizationId == fixture.OrganizationId
            && value.Action == "reconciliation.completed", Ct));
        Assert.False(await db.PaymentBalances.AnyAsync(value => value.BankTransactionId == payment, Ct));
        app.ImportClock.ExpireReconciliationEvaluation = false;
        using var retry = await StartAsync(finance, fixture.OrganizationId, fixture.FirstAccount, request);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        await AssertPaymentAsync(db, payment, 0);
    }

    [Fact]
    public async Task CostlyCandidatePoolIsRetainedAsAReviewableLimitAndOversizedScopeIsRejected()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 100);
        var payment = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "limited", 200, reference: null);
        await using var runtime = await ConnectAsync();
        await using (var invoices = new NpgsqlCommand("""
            INSERT INTO "Invoices" ("Id", "OrganizationId", "ImportBatchId", "Source", "IssuerKey", "BuyerKey",
                "InvoiceNumber", "SourceUuid", "IssueDate", "Currency", "PayableMinor", "OriginalAmount", "SourceLocation")
            SELECT gen_random_uuid(), "OrganizationId", "ImportBatchId", "Source", "IssuerKey", "BuyerKey",
                'LIMIT-' || number, gen_random_uuid(), "IssueDate", "Currency", "PayableMinor", "OriginalAmount", "SourceLocation"
            FROM "Invoices" CROSS JOIN generate_series(1, 24) AS number WHERE "Id" = $1
            """, runtime))
        {
            invoices.Parameters.AddWithValue(fixture.InvoiceId);
            Assert.Equal(24, await invoices.ExecuteNonQueryAsync(Ct));
        }
        await using (var payments = new NpgsqlCommand("""
            INSERT INTO "BankTransactions" ("Id", "OrganizationId", "BankAccountId", "ImportBatchId", "Source",
                "ExternalKey", "BookingDate", "Currency", "AmountMinor", "OriginalAmount", "SourceLocation")
            SELECT gen_random_uuid(), $1, $2, $3, 'fixture-bank', 'large-' || number, DATE '2026-11-04',
                'TRY', 1, 'synthetic', 'fixture' FROM generate_series(1, 2001) AS number
            """, runtime))
        {
            payments.Parameters.AddWithValue(fixture.OrganizationId);
            payments.Parameters.AddWithValue(fixture.SecondAccount);
            payments.Parameters.AddWithValue(fixture.BankBatchId);
            Assert.Equal(2_001, await payments.ExecuteNonQueryAsync(Ct));
        }
        using var finance = await AnalystAsync(app, fixture);
        using var auditor = await ReaderAsync(app, fixture, OrganizationRole.Auditor);
        await RunAsync(finance, fixture);
        var path = await CaseAsync(auditor, fixture, "UnmatchedBankTransaction", transaction: payment);
        var detail = await auditor.GetFromJsonAsync<JsonElement>(path, Ct);
        Assert.Equal("CandidateLimit", detail.GetProperty("evidence").GetProperty("subsetSearch").GetProperty("status").GetString());
        Assert.Equal(0, detail.GetProperty("evidence").GetProperty("subsetSearch").GetProperty("combinations").GetArrayLength());
        Assert.Equal("200", detail.GetProperty("current").GetProperty("payments")[0].GetProperty("availableMinor").GetString());
        using var tooLarge = await StartAsync(finance, fixture.OrganizationId, fixture.SecondAccount, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLarge.StatusCode);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(1, await db.ReconciliationRuns.CountAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.False(await db.ReconciliationAllocations.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.Equal(0, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
    }

    [Fact]
    public async Task GoldenSplitInstallmentsAndPartialReversalPersistConservedBalancesAndImmutableRun()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 9_000);
        var second = await AddInvoiceAsync(app, fixture.OrganizationId, "SPLIT-B", 7_000);
        var split = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "split", 10_000, reference: null);
        var installmentA = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "small-a", 3_000, reference: null);
        var installmentB = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "small-b", 4_000, reference: null);
        using var finance = await AnalystAsync(app, fixture);
        using var reviewer = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        using var auditor = await ReaderAsync(app, fixture, OrganizationRole.Auditor);
        var run = await RunAsync(finance, fixture);
        var runPath = $"/api/v1/organizations/{fixture.OrganizationId}/reconciliation/runs/{run}";
        var original = await auditor.GetStringAsync(runPath, Ct);

        var splitPath = await CaseAsync(reviewer, fixture, "UnmatchedBankTransaction", transaction: split);
        var splitRequest = await RequestAsync(reviewer, splitPath, new()
        {
            Action = "Allocate", Postings = [new(split, fixture.InvoiceId, "6000"), new(split, second, "4000")]
        });
        var splitDecision = await PostAsync(reviewer, splitPath, splitRequest);
        Assert.Equal(splitDecision.GetProperty("id").GetGuid(), (await PostAsync(reviewer, splitPath, splitRequest)).GetProperty("id").GetGuid());
        using var differentIntent = await SendAsync(reviewer, splitPath, splitRequest with { Reason = "Changed reason" });
        Assert.Equal(HttpStatusCode.Conflict, differentIntent.StatusCode);
        var secondPath = await CaseAsync(reviewer, fixture, "MissingPayment", invoice: second);
        await PostAsync(reviewer, secondPath, await RequestAsync(reviewer, secondPath, new()
        {
            Action = "Allocate", Postings = [new(installmentA, second, "1500"), new(installmentB, second, "1500")]
        }));
        var firstAllocation = splitDecision.GetProperty("details").GetProperty("postings")[0].GetProperty("allocationId").GetGuid();
        await PostAsync(reviewer, splitPath, await RequestAsync(reviewer, splitPath, new()
        {
            Action = "Reverse", AllocationId = firstAllocation, AmountMinor = "500"
        }));
        using var overReverse = await SendAsync(reviewer, splitPath, await RequestAsync(reviewer, splitPath, new()
        {
            Action = "Reverse", AllocationId = firstAllocation, AmountMinor = "5501"
        }));
        Assert.Equal(HttpStatusCode.Conflict, overReverse.StatusCode);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(4, await db.ReconciliationAllocations.CountAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.Equal(500, (await db.AllocationReversals.SingleAsync(value => value.AllocationId == firstAllocation, Ct)).AmountMinor);
        Assert.Equal(3, await db.InvestigationDecisions.CountAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.Equal(3, await db.AuditEvents.CountAsync(value => value.OrganizationId == fixture.OrganizationId
            && value.Action.StartsWith("investigation."), Ct));
        await AssertInvoiceAsync(db, fixture.InvoiceId, 3_500);
        await AssertInvoiceAsync(db, second, 0);
        await AssertPaymentAsync(db, split, 500);
        await AssertPaymentAsync(db, installmentA, 1_500);
        await AssertPaymentAsync(db, installmentB, 2_500);
        var reporting = $"/api/v1/organizations/{fixture.OrganizationId}/reporting";
        var overview = await auditor.GetFromJsonAsync<JsonElement>(reporting + "/overview", Ct);
        Assert.Equal("17000", overview.GetProperty("eligibleBankMinor").GetString());
        Assert.Equal("12500", overview.GetProperty("netReconciledMinor").GetString());
        Assert.Equal("4500", overview.GetProperty("unallocatedBankMinor").GetString());
        Assert.Equal("3500", overview.GetProperty("outstandingMinor").GetString());
        Assert.Equal("73.53", overview.GetProperty("reconciliationRate").GetString());
        var report = await auditor.GetFromJsonAsync<JsonElement>(reporting + "/unallocatedBank", Ct);
        Assert.Equal("4500", report.GetProperty("totals").GetProperty("remaining").GetString());
        Assert.Equal(original, await auditor.GetStringAsync(runPath, Ct));
        Assert.True((await auditor.GetFromJsonAsync<JsonElement>(runPath + "/reproduce", Ct)).GetProperty("matchesStored").GetBoolean());
        Assert.Equal(2, (await auditor.GetFromJsonAsync<JsonElement>(splitPath + "/decisions", Ct)).GetArrayLength());
    }

    [Fact]
    public async Task RequestsEvidenceRejectsCandidateResolvesAndReopensSameCaseAcrossRuns()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var payment = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "normalized", 10_000, reference: Reference.ToLowerInvariant());
        using var finance = await AnalystAsync(app, fixture);
        using var reviewer = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        var originalRun = await RunAsync(finance, fixture);
        var path = await CaseAsync(reviewer, fixture, "UnmatchedBankTransaction", transaction: payment);
        var firstDetail = await reviewer.GetFromJsonAsync<JsonElement>(path, Ct);
        Assert.Equal(80, firstDetail.GetProperty("evidence").GetProperty("candidates")[0].GetProperty("score").GetInt32());
        var analystRequest = await RequestAsync(finance, path, new() { Action = "RequestEvidence" });
        await PostAsync(finance, path, analystRequest);
        using var stale = await SendAsync(reviewer, path, analystRequest with { Action = "Resolve", RequestId = Guid.NewGuid() });
        await AssertProblemAsync(stale, "stale-review");
        await PostAsync(reviewer, path, await RequestAsync(reviewer, path, new() { Action = "RejectCandidate", CandidateInvoiceId = fixture.InvoiceId }));
        using var rejectThenConfirm = await SendAsync(reviewer, path, await RequestAsync(reviewer, path,
            new() { Action = "ConfirmCandidate", CandidateInvoiceId = fixture.InvoiceId }));
        await AssertProblemAsync(rejectThenConfirm, "invalid-transition");
        await PostAsync(reviewer, path, await RequestAsync(reviewer, path, new() { Action = "Resolve" }));
        using var invalid = await SendAsync(reviewer, path, await RequestAsync(reviewer, path, new() { Action = "RequestEvidence" }));
        await AssertProblemAsync(invalid, "invalid-transition");
        var next = await RunAsync(finance, fixture);
        Assert.NotEqual(originalRun, next);
        Assert.Equal(path, await CaseAsync(reviewer, fixture, "UnmatchedBankTransaction", transaction: payment));
        var current = await reviewer.GetFromJsonAsync<JsonElement>(path, Ct);
        Assert.Equal("Resolved", current.GetProperty("investigation").GetProperty("status").GetString());
        var previous = await reviewer.GetFromJsonAsync<JsonElement>(path + $"?runId={originalRun}", Ct);
        Assert.Equal(firstDetail.GetProperty("evidence").GetRawText(), previous.GetProperty("evidence").GetRawText());
        Assert.Equal(2, (await reviewer.GetFromJsonAsync<JsonElement>(path + "/observations", Ct)).GetArrayLength());
        await PostAsync(reviewer, path, await RequestAsync(reviewer, path, new() { Action = "Reopen" }));
        using var reopenAgain = await SendAsync(reviewer, path, await RequestAsync(reviewer, path, new() { Action = "Reopen" }));
        await AssertProblemAsync(reopenAgain, "invalid-transition");

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.False(await db.ReconciliationAllocations.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        var decisions = await db.InvestigationDecisions.Where(value => value.OrganizationId == fixture.OrganizationId)
            .OrderBy(value => value.CaseVersion).Select(value => value.Action).ToArrayAsync(Ct);
        Assert.Equal(["RequestEvidence", "RejectCandidate", "Resolve", "Reopen"], decisions.Select(value => value.ToString()));
        Assert.Equal(0, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
    }

    [Fact]
    public async Task IndependentReviewersCannotConcurrentlyReusePaymentOrApproveSameObservationTwice()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var other = await AddInvoiceAsync(app, fixture.OrganizationId, "SECOND", 10_000);
        var payment = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "review", 10_000, reference: Reference.ToLowerInvariant());
        using var finance = await AnalystAsync(app, fixture);
        using var first = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        using var second = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        await RunAsync(finance, fixture);
        var candidatePath = await CaseAsync(first, fixture, "UnmatchedBankTransaction", transaction: payment);
        var invoicePath = await CaseAsync(first, fixture, "MissingPayment", invoice: other);
        var confirm = await RequestAsync(first, candidatePath, new() { Action = "ConfirmCandidate", CandidateInvoiceId = fixture.InvoiceId });
        var competingApproval = confirm with { RequestId = Guid.NewGuid() };
        var competingManual = await RequestAsync(second, invoicePath, new()
        {
            Action = "Allocate", Postings = [new(payment, other, "10000")]
        });
        await using var gate = await ConnectAsync();
        await using var probe = await ConnectAsync();
        await using var hold = await gate.BeginTransactionAsync(Ct);
        await LockOrganizationAsync(gate, hold, fixture.OrganizationId);
        var approved = SendAsync(first, candidatePath, confirm);
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 1);
        var competitorOne = SendAsync(second, candidatePath, competingApproval);
        var competitorTwo = SendAsync(second, invoicePath, competingManual);
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 3);
        await hold.CommitAsync(Ct);
        using var approval = await approved;
        using var rejection = await competitorOne;
        using var manualRejection = await competitorTwo;
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        await AssertProblemAsync(rejection, "stale-review");
        await AssertProblemAsync(manualRejection, "stale-review");

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var posted = await db.ReconciliationAllocations.SingleAsync(value => value.OrganizationId == fixture.OrganizationId, Ct);
        Assert.Equal(fixture.InvoiceId, posted.InvoiceId);
        Assert.Equal(10_000, posted.AmountMinor);
        await AssertInvoiceAsync(db, fixture.InvoiceId, 0);
        await AssertPaymentAsync(db, payment, 0);
        var once = await PostAsync(first, candidatePath, confirm);
        Assert.Equal(posted.ReviewDecisionId, once.GetProperty("id").GetGuid());
        Assert.Single(await db.InvestigationDecisions.Where(value => value.OrganizationId == fixture.OrganizationId).ToArrayAsync(Ct));
        Assert.Equal(1, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
    }

    [Fact]
    public async Task AutomaticRunCapturedBeforeManualCommitIsRejectedAndCannotOverAllocate()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var manualPayment = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "manual", 8_000, reference: null);
        using var finance = await AnalystAsync(app, fixture);
        using var reviewer = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        await RunAsync(finance, fixture);
        var eligible = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "automatic", 10_000);
        var path = await CaseAsync(reviewer, fixture, "MissingPayment", invoice: fixture.InvoiceId);
        var manual = await RequestAsync(reviewer, path, new() { Action = "Allocate", Postings = [new(manualPayment, fixture.InvoiceId, "8000")] });
        await using var gate = await ConnectAsync();
        await using var probe = await ConnectAsync();
        await using var hold = await gate.BeginTransactionAsync(Ct);
        await LockOrganizationAsync(gate, hold, fixture.OrganizationId);
        var review = SendAsync(reviewer, path, manual);
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 1);
        var automatic = StartAsync(finance, fixture.OrganizationId, fixture.FirstAccount, Guid.NewGuid());
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 2);
        await hold.CommitAsync(Ct);
        using var completed = await review;
        using var stale = await automatic;
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        await AssertProblemAsync(stale, "stale-snapshot");

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(manualPayment, (await db.ReconciliationAllocations.SingleAsync(value => value.OrganizationId == fixture.OrganizationId, Ct)).BankTransactionId);
        Assert.False(await db.PaymentBalances.AnyAsync(value => value.BankTransactionId == eligible, Ct));
        await AssertInvoiceAsync(db, fixture.InvoiceId, 2_000);
        await AssertPaymentAsync(db, manualPayment, 0);
        Assert.Single(await db.ReconciliationRuns.Where(value => value.OrganizationId == fixture.OrganizationId).ToArrayAsync(Ct));
    }

    [Fact]
    public async Task ReversalAndIndependentConcurrentAllocationHaveOneVersionWinner()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var invoiceB = await AddInvoiceAsync(app, fixture.OrganizationId, "OTHER", 10_000);
        var tx = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "mixed", 9_000, reference: null);
        using var finance = await AnalystAsync(app, fixture);
        using var reviewer = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        using var competitor = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        await RunAsync(finance, fixture);
        var path = await CaseAsync(reviewer, fixture, "UnmatchedBankTransaction", transaction: tx);
        var initial = await PostAsync(reviewer, path, await RequestAsync(reviewer, path, new()
        {
            Action = "Allocate", Postings = [new(tx, fixture.InvoiceId, "5000")]
        }));
        var allocation = initial.GetProperty("details").GetProperty("postings")[0].GetProperty("allocationId").GetGuid();
        var reverse = await RequestAsync(reviewer, path, new() { Action = "Reverse", AllocationId = allocation, AmountMinor = "2000" });
        var otherPath = await CaseAsync(competitor, fixture, "MissingPayment", invoice: invoiceB);
        var post = await RequestAsync(competitor, otherPath, new() { Action = "Allocate", Postings = [new(tx, invoiceB, "4000")] });
        await using var gate = await ConnectAsync();
        await using var probe = await ConnectAsync();
        await using var hold = await gate.BeginTransactionAsync(Ct);
        await LockOrganizationAsync(gate, hold, fixture.OrganizationId);
        var reverseTask = SendAsync(reviewer, path, reverse);
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 1);
        var allocateTask = SendAsync(competitor, otherPath, post);
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 2);
        await hold.CommitAsync(Ct);
        using var reversed = await reverseTask;
        using var stale = await allocateTask;
        Assert.Equal(HttpStatusCode.OK, reversed.StatusCode);
        await AssertProblemAsync(stale, "stale-review");

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(2_000, (await db.AllocationReversals.SingleAsync(value => value.AllocationId == allocation, Ct)).AmountMinor);
        Assert.Single(await db.ReconciliationAllocations.Where(value => value.OrganizationId == fixture.OrganizationId).ToArrayAsync(Ct));
        await AssertInvoiceAsync(db, fixture.InvoiceId, 7_000);
        await AssertPaymentAsync(db, tx, 6_000);
    }

    [Fact]
    public async Task AuthorizesServerSideRechecksMembershipAndEnforcesSeparationOfDuties()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var outsider = await SetUpAsync(app, 10_000);
        var tx = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "normalized", 10_000, reference: Reference.ToLowerInvariant());
        var foreignPayment = await AddPaymentAsync(app, outsider, outsider.FirstAccount, "foreign", 10_000, reference: null);
        using var finance = await AnalystAsync(app, fixture);
        using var outside = await AnalystAsync(app, outsider);
        using var auditor = await ReaderAsync(app, fixture, OrganizationRole.Auditor);
        var roleChange = await app.CreateUserAsync();
        await GrantAsync(app, fixture.OrganizationId, roleChange.User.Id, OrganizationRole.Reviewer);
        using var reviewer = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(reviewer, roleChange);
        await RunAsync(finance, fixture);
        var path = await CaseAsync(reviewer, fixture, "UnmatchedBankTransaction", transaction: tx);
        var request = await RequestAsync(reviewer, path, new() { Action = "ConfirmCandidate", CandidateInvoiceId = fixture.InvoiceId });
        using var csrf = await SendAsync(reviewer, path, request, csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        using var deniedAnalyst = await SendAsync(finance, path, request);
        Assert.Equal(HttpStatusCode.Forbidden, deniedAnalyst.StatusCode);
        using var deniedAuditor = await SendAsync(auditor, path, request with
        {
            Action = "Reverse", AmountMinor = "1", AllocationId = Guid.NewGuid(), CandidateInvoiceId = null
        });
        Assert.Equal(HttpStatusCode.Forbidden, deniedAuditor.StatusCode);
        using var roleEscalation = await PostgreSqlApplication.SendAsync(auditor, HttpMethod.Put,
            $"/api/v1/organizations/{fixture.OrganizationId}/members/{roleChange.User.Id}", new { role = "Administrator" });
        Assert.Equal(HttpStatusCode.Forbidden, roleEscalation.StatusCode);
        foreach (var suffix in new[] { "", "/observations", "/sources?type=payment", "/decisions", "/allocations" })
            await PostgreSqlApplication.AssertGetAsync(outside, path + suffix, HttpStatusCode.NotFound);
        await PostgreSqlApplication.AssertGetAsync(finance, path.Replace(fixture.OrganizationId.ToString(), outsider.OrganizationId.ToString()),
            HttpStatusCode.NotFound);
        using var deniedScope = await SendAsync(reviewer, path, request with
        {
            Action = "Allocate", CandidateInvoiceId = null, Postings = [new(foreignPayment, fixture.InvoiceId, "1")]
        });
        await AssertProblemAsync(deniedScope, "invalid-balance");
        using var massAssigned = await PostgreSqlApplication.SendAsync(reviewer, HttpMethod.Post, path + "/decisions", new
        {
            request.RequestId, request.RunId, request.CaseVersion, request.FinancialRevision, request.Action, request.Reason,
            request.CandidateInvoiceId, actorId = Guid.NewGuid(), amountMinor = "5000"
        });
        Assert.Equal(HttpStatusCode.BadRequest, massAssigned.StatusCode);
        using var tampered = await SendAsync(reviewer, path, request with { AmountMinor = "1" });
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);
        using var wrongCandidate = await SendAsync(reviewer, path, request with { CandidateInvoiceId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, wrongCandidate.StatusCode);
        using var over = await SendAsync(reviewer, path, request with
        {
            Action = "Allocate", CandidateInvoiceId = null, Postings = [new(tx, fixture.InvoiceId, "9223372036854775807")]
        });
        await AssertProblemAsync(over, "invalid-balance");

        await using var gate = await ConnectAsync();
        await using var probe = await ConnectAsync();
        await using var hold = await gate.BeginTransactionAsync(Ct);
        await LockOrganizationAsync(gate, hold, fixture.OrganizationId);
        var waiting = SendAsync(reviewer, path, request);
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 1);
        await using (var change = new NpgsqlCommand("""
            UPDATE "Memberships" SET "Role" = @auditor WHERE "OrganizationId" = @organization AND "UserId" = @actor
            """, gate, hold))
        {
            change.Parameters.AddWithValue("organization", fixture.OrganizationId);
            change.Parameters.AddWithValue("actor", roleChange.User.Id);
            change.Parameters.AddWithValue("auditor", (int)OrganizationRole.Auditor);
            Assert.Equal(1, await change.ExecuteNonQueryAsync(Ct));
        }
        await hold.CommitAsync(Ct);
        using var downgraded = await waiting;
        Assert.Equal(HttpStatusCode.Forbidden, downgraded.StatusCode);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        await db.Memberships.Where(value => value.OrganizationId == fixture.OrganizationId && value.UserId == fixture.Finance.User.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Role, OrganizationRole.Reviewer), Ct);
        using var selfReview = await SendAsync(finance, path, request);
        Assert.Equal(HttpStatusCode.Forbidden, selfReview.StatusCode);
        Assert.False(await db.InvestigationDecisions.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.False(await db.ReconciliationAllocations.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        Assert.False(await db.PaymentBalances.AnyAsync(value => value.BankTransactionId == tx, Ct));
    }

    [Fact]
    public async Task DeferredAuditFailureRollsBackReviewAllocationsBalancesAndVersion()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var tx = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "rollback", 10_000, reference: null);
        using var finance = await AnalystAsync(app, fixture);
        using var reviewer = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        await RunAsync(finance, fixture);
        var path = await CaseAsync(reviewer, fixture, "MissingPayment", invoice: fixture.InvoiceId);
        var request = await RequestAsync(reviewer, path, new() { Action = "Allocate", Postings = [new(tx, fixture.InvoiceId, "6000")] });
        await using var owner = await ConnectAsync(migrator: true);
        var name = "m5_rollback_" + Guid.NewGuid().ToString("N");
        await using var inject = new NpgsqlCommand($"""
            CREATE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql AS $test$
            BEGIN RAISE EXCEPTION 'Synthetic review verification failure' USING ERRCODE = '23514'; END;
            $test$;
            CREATE CONSTRAINT TRIGGER {name} AFTER INSERT ON "AuditEvents" DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW WHEN (NEW."OrganizationId" = '{fixture.OrganizationId:D}' AND NEW."Action" = 'investigation.Allocate')
            EXECUTE FUNCTION {name}();
            """, owner);
        await inject.ExecuteNonQueryAsync(Ct);
        try
        {
            using var failed = await SendAsync(reviewer, path, request);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.DoesNotContain("Synthetic review", await failed.Content.ReadAsStringAsync(Ct));
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
            Assert.False(await db.InvestigationDecisions.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
            Assert.False(await db.ReconciliationAllocations.AnyAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
            Assert.False(await db.InvoiceBalances.AnyAsync(value => value.InvoiceId == fixture.InvoiceId, Ct));
            Assert.False(await db.PaymentBalances.AnyAsync(value => value.BankTransactionId == tx, Ct));
            Assert.False(await db.AuditEvents.AnyAsync(value => value.OrganizationId == fixture.OrganizationId && value.Action.StartsWith("investigation."), Ct));
            Assert.Equal(0, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
            Assert.Equal(request.CaseVersion, (await RequestAsync(reviewer, path, new() { Action = "Resolve" })).CaseVersion);
        }
        finally
        {
            await using var remove = new NpgsqlCommand($"""DROP TRIGGER {name} ON "AuditEvents"; DROP FUNCTION {name}();""", owner);
            await remove.ExecuteNonQueryAsync(CancellationToken.None);
        }
        var saved = await PostAsync(reviewer, path, request);
        Assert.Single(saved.GetProperty("details").GetProperty("postings").EnumerateArray());
    }

    [Fact]
    public async Task RejectedImportConflictIsEvidenceAndNeverBecomesAnAcceptedPayment()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var tx = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "conflict", 10_000);
        using var finance = await AnalystAsync(app, fixture);
        using var reviewer = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        var body = ImportParserTests.Header + $"\nfirst;conflict;2026-11-04;101,00;TRY;{Reference};VKN:0000000001;\n";
        var route = $"/api/v1/organizations/{fixture.OrganizationId}/imports/previews?format=bank-csv-v1&source=fixture-bank";
        for (var repeat = 0; repeat < 2; repeat++)
        {
            using var upload = new HttpRequestMessage(HttpMethod.Post, route) { Content = new StringContent(body, Encoding.UTF8, "text/csv") };
            upload.Headers.Add("X-CSRF-TOKEN", await PostgreSqlApplication.VerificationTokenAsync(finance));
            using var response = await finance.SendAsync(upload, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var report = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal(1, report.GetProperty("conflicts").GetInt32());
            Assert.Equal(JsonValueKind.Null, report.GetProperty("previewId").ValueKind);
        }
        await RunAsync(finance, fixture, expectedAllocations: 0);
        var records = await reviewer.GetFromJsonAsync<JsonElement>(CaseRoute(fixture.OrganizationId) + "?kind=ConflictingEvidence", Ct);
        var rejected = Assert.Single(records.EnumerateArray(), value =>
            value.GetProperty("evidence").GetProperty("rejectedImport").ValueKind != JsonValueKind.Null);
        Assert.Equal("10100", rejected.GetProperty("evidence").GetProperty("rejectedImport").GetProperty("claimedMinor").GetString());
        Assert.Equal(JsonValueKind.Null, rejected.GetProperty("evidence").GetProperty("actualMinor").ValueKind);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        Assert.Equal(10_000, (await db.BankTransactions.SingleAsync(value => value.OrganizationId == fixture.OrganizationId, Ct)).AmountMinor);
        Assert.False(await db.ReconciliationAllocations.AnyAsync(value => value.BankTransactionId == tx, Ct));
        Assert.Single(await db.RejectedImportEvidence.Where(value => value.OrganizationId == fixture.OrganizationId).ToArrayAsync(Ct));
        Assert.Single(await db.AuditEvents.Where(value => value.OrganizationId == fixture.OrganizationId
            && value.Action == "import.conflict-observed").ToArrayAsync(Ct));
        Assert.Equal(1, await FinancialRevision.ReadAsync(db, fixture.OrganizationId, Ct));
    }

    [Fact]
    public async Task AnalystOpensReviewForFullyMatchedCreditAndReviewerRestoresItWithoutAutomaticReposting()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var payment = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "fully-matched", 10_000);
        using var finance = await AnalystAsync(app, fixture);
        using var reviewer = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        var run = await RunAsync(finance, fixture, expectedAllocations: 1);
        var allocations = $"/api/v1/organizations/{fixture.OrganizationId}/reconciliation/runs/{run}/automatic-allocations";
        var posting = Assert.Single((await reviewer.GetFromJsonAsync<JsonElement>(allocations, Ct)).EnumerateArray());
        Assert.Equal("fully-matched", posting.GetProperty("externalKey").GetString());
        var allocation = posting.GetProperty("id").GetGuid();
        var endpoint = allocations + $"/{allocation}/review";
        var opening = new { requestId = Guid.NewGuid(), reason = "Payer asked for independent verification of the allocation." };
        using var forbidden = await PostgreSqlApplication.SendAsync(reviewer, HttpMethod.Post, endpoint, opening);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var created = await PostgreSqlApplication.SendAsync(finance, HttpMethod.Post, endpoint, opening);
        created.EnsureSuccessStatusCode();
        var caseId = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("caseId").GetGuid();
        using var retry = await PostgreSqlApplication.SendAsync(finance, HttpMethod.Post, endpoint, opening);
        retry.EnsureSuccessStatusCode();
        Assert.Equal(caseId, (await retry.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("caseId").GetGuid());
        var path = CaseRoute(fixture.OrganizationId) + "/" + caseId;
        var request = await RequestAsync(reviewer, path, new()
        {
            Action = "Reverse", AllocationId = allocation, AmountMinor = "10000"
        });
        await PostAsync(reviewer, path, request);
        var next = await RunAsync(finance, fixture);

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        await AssertInvoiceAsync(db, fixture.InvoiceId, 10_000);
        await AssertPaymentAsync(db, payment, 10_000);
        Assert.Single(await db.AllocationReversals.Where(value => value.AllocationId == allocation).ToArrayAsync(Ct));
        Assert.Single(await db.ReconciliationAllocations.Where(value => value.OrganizationId == fixture.OrganizationId).ToArrayAsync(Ct));
        Assert.Equal(2, await db.InvestigationDecisions.CountAsync(value => value.CaseId == caseId, Ct));
        var newer = await db.ReconciliationRunEvidence.SingleAsync(value => value.RunId == next, Ct);
        Assert.Contains("PreviousAllocation", newer.Outcome, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConcurrentManualBatchesCannotOverAllocateSamePaymentAndDatabaseIgnoresUninsertedRetries()
    {
        await using var app = new PostgreSqlApplication();
        var fixture = await SetUpAsync(app, 10_000);
        var secondInvoice = await AddInvoiceAsync(app, fixture.OrganizationId, "OTHER", 10_000);
        var tx = await AddPaymentAsync(app, fixture, fixture.FirstAccount, "racing", 10_000, reference: null);
        using var finance = await AnalystAsync(app, fixture);
        using var first = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        using var second = await ReaderAsync(app, fixture, OrganizationRole.Reviewer);
        var run = await RunAsync(finance, fixture);
        var firstPath = await CaseAsync(first, fixture, "MissingPayment", invoice: fixture.InvoiceId);
        var secondPath = await CaseAsync(second, fixture, "MissingPayment", invoice: secondInvoice);
        var firstRequest = await RequestAsync(first, firstPath, new() { Action = "Allocate", Postings = [new(tx, fixture.InvoiceId, "7000")] });
        var secondRequest = await RequestAsync(second, secondPath, new() { Action = "Allocate", Postings = [new(tx, secondInvoice, "7000")] });
        await using var connection = await ConnectAsync();
        await using var probe = await ConnectAsync();
        await using var hold = await connection.BeginTransactionAsync(Ct);
        await LockOrganizationAsync(connection, hold, fixture.OrganizationId);
        var firstTask = SendAsync(first, firstPath, firstRequest);
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 1);
        var secondTask = SendAsync(second, secondPath, secondRequest);
        await WaitForAdvisoryAsync(probe, fixture.OrganizationId, false, 2);
        await hold.CommitAsync(Ct);
        using var completed = await firstTask;
        using var rejected = await secondTask;
        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        await AssertProblemAsync(rejected, "stale-review");

        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        var allocation = await db.ReconciliationAllocations.SingleAsync(value => value.OrganizationId == fixture.OrganizationId, Ct);
        Assert.Equal(fixture.InvoiceId, allocation.InvoiceId);
        var duplicate = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ReconciliationAllocations"
            SELECT * FROM "ReconciliationAllocations" WHERE "Id" = {allocation.Id}
            ON CONFLICT ("Id") DO NOTHING
            """, Ct);
        Assert.Equal(0, duplicate);
        var invalid = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ReconciliationAllocations" ("Id", "OrganizationId", "BankAccountId", "BankTransactionId",
                "RunId", "InvoiceId", "Currency", "AmountMinor", "InvoiceBefore", "InvoiceAfter", "ReviewDecisionId")
            VALUES ({Guid.NewGuid()}, {fixture.OrganizationId}, {fixture.FirstAccount}, {tx}, {run}, {secondInvoice},
                'TRY', 3001, 10000, 6999, {allocation.ReviewDecisionId})
            """, Ct));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalid.SqlState);
        Assert.Equal(1, await db.ReconciliationAllocations.CountAsync(value => value.OrganizationId == fixture.OrganizationId, Ct));
        await AssertPaymentAsync(db, tx, 3_000);
        await AssertInvoiceAsync(db, fixture.InvoiceId, 3_000);
        Assert.False(await db.InvoiceBalances.AnyAsync(value => value.InvoiceId == secondInvoice, Ct));
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, string type)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal($"urn:ledgerlens:{type}", (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString());
    }

    private static async Task AssertInvoiceAsync(LedgerLensDbContext db, Guid invoice, long expected) =>
        Assert.Equal(expected, (await db.InvoiceBalances.SingleAsync(value => value.InvoiceId == invoice, Ct)).RemainingMinor);
    private static async Task AssertPaymentAsync(LedgerLensDbContext db, Guid payment, long expected) =>
        Assert.Equal(expected, (await db.PaymentBalances.SingleAsync(value => value.BankTransactionId == payment, Ct)).RemainingMinor);

    private static async Task<HttpClient> AnalystAsync(PostgreSqlApplication app, Fixture fixture)
    {
        var client = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(client, fixture.Finance);
        return client;
    }

    private static async Task<HttpClient> ReaderAsync(PostgreSqlApplication app, Fixture fixture, OrganizationRole role)
    {
        var identity = await app.CreateUserAsync();
        await GrantAsync(app, fixture.OrganizationId, identity.User.Id, role);
        var client = app.CreateBrowser();
        await PostgreSqlApplication.SignInAsync(client, identity);
        return client;
    }

    private static async Task<Guid> RunAsync(HttpClient finance, Fixture fixture, int expectedAllocations = 0)
    {
        using var response = await StartAsync(finance, fixture.OrganizationId, fixture.FirstAccount, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var run = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(expectedAllocations, run.GetProperty("allocations").GetInt32());
        return run.GetProperty("id").GetGuid();
    }

    private static string CaseRoute(Guid organizationId) => $"/api/v1/organizations/{organizationId}/reconciliation/investigations";

    private static async Task<string> CaseAsync(HttpClient client, Fixture fixture, string kind, Guid? invoice = null, Guid? transaction = null)
    {
        var path = CaseRoute(fixture.OrganizationId);
        var cases = await client.GetFromJsonAsync<JsonElement>($"{path}?kind={kind}&accountId={fixture.FirstAccount}", Ct);
        var item = Assert.Single(cases.EnumerateArray(), value =>
        {
            var evidence = value.GetProperty("evidence");
            return (invoice is null || (evidence.GetProperty("invoiceId").ValueKind != JsonValueKind.Null
                && evidence.GetProperty("invoiceId").GetGuid() == invoice))
                && (transaction is null || (evidence.GetProperty("transactionId").ValueKind != JsonValueKind.Null
                && evidence.GetProperty("transactionId").GetGuid() == transaction));
        });
        return path + "/" + item.GetProperty("investigation").GetProperty("id").GetGuid();
    }

    private static async Task<Request> RequestAsync(HttpClient client, string path, Request intent)
    {
        var current = await client.GetFromJsonAsync<JsonElement>(path, Ct);
        return intent with
        {
            RequestId = Guid.NewGuid(), RunId = current.GetProperty("runId").GetGuid(),
            FinancialRevision = current.GetProperty("financialRevision").GetString(),
            CaseVersion = current.GetProperty("investigation").GetProperty("version").GetInt32()
        };
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string path, Request request, bool csrf = true) =>
        PostgreSqlApplication.SendAsync(client, HttpMethod.Post, path + "/decisions", request, csrf);

    private static async Task<JsonElement> PostAsync(HttpClient client, string path, Request request)
    {
        using var response = await SendAsync(client, path, request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private sealed record Input(Guid TransactionId, Guid InvoiceId, string AmountMinor);

    private sealed record Request
    {
        public Guid RequestId { get; init; }
        public Guid RunId { get; init; }
        public int CaseVersion { get; init; }
        public string? FinancialRevision { get; init; }
        public required string Action { get; init; }
        public string Reason { get; init; } = "Verified against synthetic independent remittance evidence.";
        public Guid? CandidateInvoiceId { get; init; }
        public Guid? AllocationId { get; init; }
        public string? AmountMinor { get; init; }
        public Input[]? Postings { get; init; }
    }
}
