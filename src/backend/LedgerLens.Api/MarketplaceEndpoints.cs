using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Serialization;
using LedgerLens.Domain;
using LedgerLens.Domain.Marketplace;
using LedgerLens.Domain.Reconciliation;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Ingestion;
using LedgerLens.Infrastructure.Marketplace;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerLens.Api;

internal static class MarketplaceEndpoints
{
    private static readonly OrganizationRole[] Readers = [OrganizationRole.FinanceAnalyst, OrganizationRole.Reviewer, OrganizationRole.Auditor];

    public static void MapMarketplace(this RouteGroupBuilder organization)
    {
        var marketplace = organization.MapGroup("/marketplace").WithTags("Marketplace");
        marketplace.MapGet("/records", RecordsAsync).RequireOrganization(Readers);
        marketplace.MapGet("/financial-revision", async (Guid organizationId, LedgerLensDbContext db, CancellationToken ct) =>
            Results.Ok(new { FinancialRevision = Money(await FinancialRevision.ReadAsync(db, organizationId, ct)) })).RequireOrganization(Readers);
        marketplace.MapGet("/calculations", HistoryAsync).RequireOrganization(Readers);
        marketplace.MapPost("/calculations", CalculateAsync).RequireOrganization(OrganizationRole.FinanceAnalyst)
            .RequireRateLimiting("reconciliation");
        marketplace.MapGet("/calculations/{runId:guid}", DetailAsync).RequireOrganization(Readers);
        marketplace.MapGet("/calculations/{runId:guid}/reproduce", ReplayAsync).RequireOrganization(Readers)
            .RequireRateLimiting("reconciliation");
        marketplace.MapPost("/calculations/{runId:guid}/scenario", ScenarioAsync)
            .RequireOrganization(Readers).RequireRateLimiting("reconciliation");
        marketplace.MapGet("/historical-balances", BalancesAsync).RequireOrganization(Readers).RequireRateLimiting("reconciliation");
        marketplace.MapPost("/bank-decisions", DecideAsync).RequireOrganization(OrganizationRole.Reviewer)
            .RequireRateLimiting("reconciliation");
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record CalculationRequest(Guid RequestId, Guid BankAccountId, string? Marketplace, string? Merchant,
        string? SettlementKey, DateOnly? BusinessCutoff, DateTimeOffset? RecordedCutoff);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ScenarioRequest(string? CommissionRate, string? ProcessingRate, Guid? AlternativeRuleId,
        string? RefundOrder, string? RefundMinor, DateOnly? RefundDate, bool ExcludeOther);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record BankDecisionRequest(Guid RequestId, Guid RecordId, Guid BankTransactionId, Guid? RunId,
        string? FinancialRevision, string? Reason);

    private sealed record Stored(ReconciliationRun Run, ReconciliationRunEvidence Evidence, MarketplaceCalculation Scope);

    private static async Task<IResult> CalculateAsync(Guid organizationId, CalculationRequest request, LedgerLensDbContext db,
        TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (request.RequestId == Guid.Empty || request.BankAccountId == Guid.Empty || !MarketplaceCsvParser.IsKey(request.Marketplace)
            || !MarketplaceCsvParser.IsKey(request.Merchant) || !MarketplaceCsvParser.IsKey(request.SettlementKey)
            || request.BusinessCutoff is not { } business || business == DateOnly.MinValue
            || request.RecordedCutoff is { } recorded && (recorded == DateTimeOffset.MinValue || recorded > now))
            return Invalid("Provide a valid marketplace group, account, business cutoff and optional past recorded cutoff.");

        var actor = Actor(context);
        var intent = ReconciliationEvidence.Digest(ReconciliationEvidence.Serialize(request));
        var existing = await ExistingAsync(db, organizationId, request.RequestId, ct);
        if (existing is not null)
            return Retry(existing, actor, intent);

        var known = (request.RecordedCutoff ?? now).ToUniversalTime();
        long revision;
        SettlementInput? input;
        await using (var capture = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
        {
            var account = await AccountAsync(db, organizationId, request.BankAccountId, ct);
            if (account is null)
                return Results.NotFound();
            revision = await FinancialRevision.ReadAsync(db, organizationId, ct);
            input = await MarketplaceQueries.CaptureAsync(db, account, request.Marketplace!, request.Merchant!, request.SettlementKey!,
                business, known, ct);
            await capture.CommitAsync(ct);
        }
        if (input is null)
            return Bounded();
        if (input.Report is null && input.Orders.Length == 0 && input.Refunds.Length == 0)
            return Results.Problem(title: "No marketplace source records are visible at those cutoffs.", statusCode: 404);
        if (input.ContradictoryEvidence.Contains("The imported settlement requires a different bank account."))
            return Conflict("The imported settlement requires a different bank account.");

        input = input with { HistoricalRecordedCutoff = request.RecordedCutoff.HasValue };
        var outcome = SettlementEngine.Calculate(input);
        var observations = input.HistoricalRecordedCutoff ? Array.Empty<Discrepancy>() : Observations(input, outcome);
        var snapshot = ReconciliationEvidence.Serialize(input);
        var result = ReconciliationEvidence.Serialize(outcome);

        try
        {
            await using var write = await db.Database.BeginTransactionAsync(ct);
            if (await LockForRoleAsync(db, organizationId, actor, OrganizationRole.FinanceAnalyst, ct) is { } denied)
                return denied;
            existing = await ExistingAsync(db, organizationId, request.RequestId, ct);
            if (existing is not null)
                return Retry(existing, actor, intent);
            if (await FinancialRevision.LockAsync(db, organizationId, ct) != revision)
                return Conflict("Financial evidence changed. Capture the calculation again.");

            var finished = clock.GetUtcNow();
            var run = new ReconciliationRun
            {
                OrganizationId = organizationId, BankAccountId = request.BankAccountId, ActorId = actor, RequestId = request.RequestId,
                Cutoff = business, AlgorithmVersion = SettlementEngine.Version, ConfigurationFingerprint = SettlementEngine.ConfigurationFingerprint,
                FinancialRevision = revision, InputFingerprint = ReconciliationEvidence.Digest(snapshot),
                ResultFingerprint = SettlementEngine.ResultFingerprint(outcome), StartedAt = now, CompletedAt = finished < now ? now : finished,
                CorrelationId = context.TraceIdentifier, Allocations = 0, Unresolved = observations.Length
            };
            var scope = new MarketplaceCalculation
            {
                RunId = run.Id, OrganizationId = organizationId, BankAccountId = run.BankAccountId, Marketplace = input.Marketplace,
                Merchant = input.Merchant, SettlementKey = input.SettlementKey, IntentFingerprint = intent
            };
            db.ReconciliationRuns.Add(run);
            db.MarketplaceCalculations.Add(scope);
            db.ReconciliationRunEvidence.Add(new() { RunId = run.Id, Snapshot = snapshot, Outcome = result });
            await InvestigationQueries.AddObservationsAsync(db, run, observations, ct);
            Audit(db, organizationId, actor, run.Id, "marketplace.calculated", run.CompletedAt, context);
            await db.SaveChangesAsync(ct);
            await write.CommitAsync(ct);
            return Results.Created($"/api/v1/organizations/{organizationId}/marketplace/calculations/{run.Id}", Describe(run, scope));
        }
        catch (Exception error) when (FinancialConflict(error))
        {
            return Conflict("Financial evidence changed. Retry the calculation.");
        }
    }

    private static async Task<IResult> DetailAsync(Guid organizationId, Guid runId, LedgerLensDbContext db, CancellationToken ct)
    {
        var stored = await StoredAsync(db, organizationId, runId, ct);
        if (stored is null)
            return Results.NotFound();
        if (!Supported(stored))
            return Unsupported();

        var decisions = await db.MarketplaceBankDecisions.AsNoTracking().Where(value => value.OrganizationId == organizationId && value.RunId == runId)
            .Select(value => new { value.Id, value.BankTransactionId, value.Action, AmountMinor = value.AmountMinor.ToString(),
                value.ActorId, value.Reason, value.DecidedAt }).ToArrayAsync(ct);
        return Results.Ok(new
        {
            Run = Describe(stored.Run, stored.Scope), Policy = SettlementEngine.Policy,
            Input = ReconciliationEvidence.Deserialize<SettlementInput>(stored.Evidence.Snapshot),
            Outcome = ReconciliationEvidence.Deserialize<SettlementOutcome>(stored.Evidence.Outcome), Decisions = decisions
        });
    }

    private static async Task<IResult> ReplayAsync(Guid organizationId, Guid runId, LedgerLensDbContext db, CancellationToken ct)
    {
        var stored = await StoredAsync(db, organizationId, runId, ct);
        if (stored is null)
            return Results.NotFound();
        if (!Supported(stored))
            return Unsupported();
        if (ReconciliationEvidence.Digest(stored.Evidence.Snapshot) != stored.Run.InputFingerprint)
            return Conflict("The saved input fingerprint does not match.");
        var outcome = SettlementEngine.Calculate(ReconciliationEvidence.Deserialize<SettlementInput>(stored.Evidence.Snapshot));
        var hash = SettlementEngine.ResultFingerprint(outcome);
        return Results.Ok(new { ResultFingerprint = hash, MatchesStored = hash == stored.Run.ResultFingerprint
            && ReconciliationEvidence.Serialize(outcome) == stored.Evidence.Outcome });
    }

    private static async Task<IResult> ScenarioAsync(Guid organizationId, Guid runId, ScenarioRequest request,
        LedgerLensDbContext db, CancellationToken ct)
    {
        var stored = await StoredAsync(db, organizationId, runId, ct);
        if (stored is null)
            return Results.NotFound();
        if (!Supported(stored))
            return Unsupported();
        if (ReconciliationEvidence.Digest(stored.Evidence.Snapshot) != stored.Run.InputFingerprint)
            return Conflict("The saved input fingerprint does not match.");

        var input = ReconciliationEvidence.Deserialize<SettlementInput>(stored.Evidence.Snapshot);
        var original = ReconciliationEvidence.Deserialize<SettlementOutcome>(stored.Evidence.Outcome);
        var commission = FinancialRuleEndpoints.ParseRate(request.CommissionRate);
        var processing = FinancialRuleEndpoints.ParseRate(request.ProcessingRate);
        var refund = FinancialRuleEndpoints.ParseMinor(request.RefundMinor);
        var changesRefund = request.RefundOrder is not null || request.RefundMinor is not null || request.RefundDate is not null;
        if ((request.CommissionRate is not null && commission is null) || (request.ProcessingRate is not null && processing is null)
            || (changesRefund && (refund is null or <= 0 || request.RefundDate is null || !MarketplaceCsvParser.IsKey(request.RefundOrder)))
            || (commission is null && processing is null && !changesRefund && !request.ExcludeOther && request.AlternativeRuleId is null))
            return Invalid("Enter at least one valid hypothetical change.");

        if (changesRefund && (input.Orders.SingleOrDefault(value => value.Key == request.RefundOrder) is not { } order
            || input.Report is not { } report || request.RefundDate < order.SaleDate || request.RefundDate > report.Date
            || refund > order.GrossMinor - order.RefundedGrossMinor))
            return Invalid("The hypothetical refund must fit an order, its refundable gross and the original settlement dates.");

        SelectedRule? alternative = null;
        if (request.AlternativeRuleId is { } ruleId)
        {
            var choice = await (from draft in db.FinancialRuleDrafts.AsNoTracking()
                join publication in db.FinancialRulePublications.AsNoTracking() on draft.Id equals publication.DraftId
                where draft.OrganizationId == organizationId && draft.Id == ruleId && draft.Marketplace == input.Marketplace
                select new { Draft = draft, Publication = publication }).SingleOrDefaultAsync(ct);
            if (choice is null)
                return Results.NotFound();
            alternative = new(choice.Draft.Id, choice.Draft.Terms, choice.Draft.End, choice.Publication.PublishedAt, choice.Publication.PublishedBy);
        }

        var scenario = new SettlementScenario(commission, processing, request.RefundOrder, refund, request.RefundDate, request.ExcludeOther, alternative);
        var hypothetical = SettlementEngine.Calculate(input, scenario);
        if (alternative is not null && !hypothetical.Components.Any(value => value.RuleId == alternative.Id && value.Hypothetical))
            return Invalid("The selected rule version would not change a component in this scenario.");

        return Results.Ok(new
        {
            Hypothetical = true, Original = original, ConfirmedSource = input.Report, Changes = scenario, Recalculated = hypothetical,
            ExpectedChangeMinor = original.ExpectedMinor.HasValue && hypothetical.ExpectedMinor.HasValue
                ? ((decimal)hypothetical.ExpectedMinor.Value - original.ExpectedMinor.Value).ToString(CultureInfo.InvariantCulture) : null,
            Assumptions = new[] { "Scenarios reuse the saved source snapshot and the synthetic settlement policy.",
                "A selected alternative version is applied by component even if its original effective dates differ.",
                "A matching hypothetical amount is a possible explanation. Verify the contract, fee itemization or refund evidence." },
            hypothetical.MissingEvidence
        });
    }

    private static async Task<IResult> HistoryAsync(Guid organizationId, int? offset, int? limit, string? marketplace, string? merchant,
        string? settlementKey, LedgerLensDbContext db, CancellationToken ct)
    {
        var rows = await (from scope in db.MarketplaceCalculations.AsNoTracking()
                          join run in db.ReconciliationRuns.AsNoTracking() on scope.RunId equals run.Id
                          where scope.OrganizationId == organizationId && (marketplace == null || scope.Marketplace == marketplace)
                             && (merchant == null || scope.Merchant == merchant) && (settlementKey == null || scope.SettlementKey == settlementKey)
                          orderby run.CompletedAt descending, run.Id
                          select new { Run = run, Scope = scope }).Page(offset, limit).ToArrayAsync(ct);
        return Results.Ok(rows.Select(value => Describe(value.Run, value.Scope)));
    }

    private static async Task<IResult> RecordsAsync(Guid organizationId, MarketplaceRecordKind? kind, int? offset, int? limit,
        LedgerLensDbContext db, CancellationToken ct)
    {
        if (kind is { } selected && !Enum.IsDefined(selected))
            return Invalid("Unknown marketplace record kind.");
        var records = await (from record in db.MarketplaceRecords.AsNoTracking()
            join batch in db.ImportBatches.AsNoTracking() on record.ImportBatchId equals batch.Id
            join decision in db.MarketplaceBankDecisions.AsNoTracking() on record.Id equals decision.RecordId into decisions
            from decision in decisions.DefaultIfEmpty()
            where record.OrganizationId == organizationId && (kind == null || record.Kind == kind)
            orderby record.EventDate descending, record.Id
            select new
            {
                record.Id, record.ImportBatchId, record.Marketplace, record.Merchant, record.Kind, record.Key, record.OrderKey,
                record.SettlementKey, record.EventDate, record.BookingDate, record.Currency,
                AmountMinor = record.AmountMinor.ToString(), GrossMinor = record.GrossMinor.ToString(),
                CommissionMinor = record.CommissionMinor.ToString(), ProcessingMinor = record.ProcessingMinor.ToString(),
                FixedMinor = record.FixedMinor.ToString(), RefundMinor = record.RefundMinor.ToString(), OtherMinor = record.OtherMinor.ToString(),
                record.RefundMode, record.BankAccountId, record.BankSource, record.SourceReference, record.Row, batch.RecordedAt,
                DecisionId = (Guid?)decision!.Id, DecisionAction = (MarketplaceBankAction?)decision.Action
            }).Page(offset, limit).ToArrayAsync(ct);
        return Results.Ok(records);
    }

    private static async Task<IResult> BalancesAsync(Guid organizationId, Guid bankAccountId, DateOnly businessCutoff,
        DateTimeOffset? recordedCutoff, LedgerLensDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (businessCutoff == DateOnly.MinValue || recordedCutoff is { } date && (date == DateTimeOffset.MinValue || date > now))
            return Invalid("Choose a business cutoff and an optional past recorded cutoff.");
        var known = (recordedCutoff ?? now).ToUniversalTime();

        await using var capture = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var account = await AccountAsync(db, organizationId, bankAccountId, ct);
        if (account is null)
            return Results.NotFound();

        var invoices = await (from invoice in db.Invoices.AsNoTracking()
            join batch in db.ImportBatches.AsNoTracking() on invoice.ImportBatchId equals batch.Id
            where invoice.OrganizationId == organizationId && invoice.IssueDate <= businessCutoff && batch.RecordedAt <= known
            orderby invoice.IssueDate, invoice.InvoiceNumber, invoice.Id
            select new { invoice.Id, Key = invoice.InvoiceNumber, Date = invoice.IssueDate, Amount = invoice.PayableMinor })
            .Take(SettlementEngine.ScopeLimit + 1).ToArrayAsync(ct);
        var payments = await (from bank in db.BankTransactions.AsNoTracking()
            join batch in db.ImportBatches.AsNoTracking() on bank.ImportBatchId equals batch.Id
            where bank.OrganizationId == organizationId && bank.BankAccountId == account.Id && bank.Source == account.Source
                && bank.AmountMinor > 0 && bank.BookingDate <= businessCutoff && batch.RecordedAt <= known
            orderby bank.BookingDate, bank.ExternalKey
            select new { bank.Id, Key = bank.ExternalKey, Date = bank.BookingDate, Amount = bank.AmountMinor })
            .Take(SettlementEngine.ScopeLimit + 1).ToArrayAsync(ct);
        if (invoices.Length > SettlementEngine.ScopeLimit || payments.Length > SettlementEngine.ScopeLimit)
            return Bounded();

        var usage = await HistoricalBalances.UsedAsync(db, organizationId, invoices.Select(value => value.Id).ToArray(),
            payments.Select(value => value.Id).ToArray(), businessCutoff, known, ct);
        if (invoices.Any(value => UnsupportedUsage(value.Id, true, value.Amount))
            || payments.Any(value => UnsupportedUsage(value.Id, false, value.Amount)))
            return Results.Problem(title: "The historical evidence cannot reconstruct supported balances.", statusCode: 422,
                type: "urn:ledgerlens:unsupported-history");

        var marketplace = await (from record in db.MarketplaceRecords.AsNoTracking()
            join batch in db.ImportBatches.AsNoTracking() on record.ImportBatchId equals batch.Id
            where record.OrganizationId == organizationId && record.BankAccountId == bankAccountId && record.EventDate <= businessCutoff
                && batch.RecordedAt <= known
            orderby record.EventDate, record.Marketplace, record.Merchant, record.Key
            select new { record.Id, record.Marketplace, record.Merchant, record.Key, record.Kind, record.EventDate, record.AmountMinor })
            .Take(SettlementEngine.ScopeLimit + 1).ToArrayAsync(ct);
        if (marketplace.Length > SettlementEngine.ScopeLimit)
            return Bounded();
        var identifiers = marketplace.Select(value => value.Id).ToArray();
        var confirmed = await (from decision in db.MarketplaceBankDecisions.AsNoTracking()
            join bank in db.BankTransactions.AsNoTracking() on decision.BankTransactionId equals bank.Id
            join batch in db.ImportBatches.AsNoTracking() on bank.ImportBatchId equals batch.Id
            where decision.OrganizationId == organizationId && identifiers.Contains(decision.RecordId) && decision.DecidedAt <= known
                && bank.BookingDate <= businessCutoff && batch.RecordedAt <= known
            select new { decision.RecordId, decision.AmountMinor, decision.DecidedAt }).ToDictionaryAsync(value => value.RecordId, ct);
        await capture.CommitAsync(ct);

        bool UnsupportedUsage(Guid id, bool invoice, long amount) => usage.GetValueOrDefault((id, invoice)) is { } used
            && (used.UsedMinor < 0 || used.UsedMinor > amount);
        HistoricalBalanceRow Format(Guid id, string key, DateOnly date, long amount, bool invoice) => new(id, key, date, Money(amount),
            Money(checked(amount - (long)(usage.GetValueOrDefault((id, invoice))?.UsedMinor ?? 0))));
        return Results.Ok(new
        {
            Semantics = "business-and-recorded-v1", BusinessCutoff = businessCutoff, RecordedCutoff = known, BankAccountId = bankAccountId,
            Invoices = invoices.Select(value => Format(value.Id, value.Key, value.Date, value.Amount, true)),
            Payments = payments.Select(value => Format(value.Id, value.Key, value.Date, value.Amount, false)),
            Marketplace = marketplace.Select(value =>
            {
                var decision = confirmed.GetValueOrDefault(value.Id);
                return new
                {
                    value.Id, value.Marketplace, value.Merchant, value.Key, value.Kind, value.EventDate,
                    ReportedMinor = Money(value.AmountMinor), ConfirmedMinor = Money(decision?.AmountMinor ?? 0),
                    ReceivableMinor = value.Kind == MarketplaceRecordKind.Settlement && value.AmountMinor > 0
                        ? Money(value.AmountMinor - (decision?.AmountMinor ?? 0)) : null,
                    ConfirmedAt = decision?.DecidedAt
                };
            })
        });
    }

    private static async Task<IResult> DecideAsync(Guid organizationId, BankDecisionRequest request, LedgerLensDbContext db,
        TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || request.RecordId == Guid.Empty || request.BankTransactionId == Guid.Empty
            || FinancialRuleEndpoints.ParseMinor(request.FinancialRevision) is not { } expectedRevision || !ValidReason(request.Reason))
            return Invalid("A record, bank transaction, financial revision and decision reason are required.");

        var actor = Actor(context);
        var action = request.RunId.HasValue ? MarketplaceBankAction.Deposit : MarketplaceBankAction.CashRefund;
        var reason = request.Reason!.Trim();
        try
        {
            await using var write = await db.Database.BeginTransactionAsync(ct);
            if (await LockForRoleAsync(db, organizationId, actor, OrganizationRole.Reviewer, ct) is { } denied)
                return denied;
            var previous = await db.MarketplaceBankDecisions.AsNoTracking().SingleOrDefaultAsync(value =>
                value.OrganizationId == organizationId && value.RequestId == request.RequestId, ct);
            if (previous is not null)
                return previous.ActorId == actor && previous.RecordId == request.RecordId && previous.BankTransactionId == request.BankTransactionId
                    && previous.RunId == request.RunId && previous.Reason == reason
                    ? Results.Ok(DescribeDecision(previous)) : Conflict("This request identifier already has a different intent.");

            var revision = await FinancialRevision.LockAsync(db, organizationId, ct);
            if (revision != expectedRevision)
                return Conflict("Financial evidence changed. Refresh before recording a decision.");
            var record = await db.MarketplaceRecords.AsNoTracking().SingleOrDefaultAsync(value =>
                value.OrganizationId == organizationId && value.Id == request.RecordId, ct);
            var bank = await db.BankTransactions.AsNoTracking().SingleOrDefaultAsync(value =>
                value.OrganizationId == organizationId && value.Id == request.BankTransactionId, ct);
            if (record is null || bank is null)
                return Results.NotFound();

            if (record.BankAccountId != bank.BankAccountId || bank.CounterpartyKey != record.Merchant || bank.Source != record.BankSource
                || bank.Currency != record.Currency || bank.BookingDate < record.EventDate
                || bank.BookingDate.DayNumber - record.EventDate.DayNumber > 14
                || await db.AuditEvents.AnyAsync(value => value.OrganizationId == organizationId
                    && value.Action == "marketplace.import-conflict" && value.ResourceId == record.Id, ct)
                || await db.RejectedImportEvidence.AnyAsync(value => value.OrganizationId == organizationId && value.BankTransactionId == bank.Id, ct))
                return Conflict("The account, counterparty, dates or source evidence conflict.");

            var now = clock.GetUtcNow();
            if (request.RunId is { } runId)
            {
                var stored = await StoredAsync(db, organizationId, runId, ct);
                if (stored is null)
                    return Results.NotFound();
                if (!Supported(stored))
                    return Unsupported();
                if (stored.Run.ActorId == actor)
                    return Results.Problem(title: "A different reviewer must decide work prepared by this user.", statusCode: 403);
                if (stored.Run.FinancialRevision != revision)
                    return Conflict("The saved calculation is stale. Capture current evidence.");
                var input = ReconciliationEvidence.Deserialize<SettlementInput>(stored.Evidence.Snapshot);
                var saved = ReconciliationEvidence.Deserialize<SettlementOutcome>(stored.Evidence.Outcome);
                if (input.HistoricalRecordedCutoff || input.Report?.Source.Id != record.Id || saved.ExpectedMinor is null || saved.BankStatus != "EligibleDeposit"
                    || input.Deposits.SingleOrDefault()?.Source.Id != bank.Id)
                    return Conflict("The saved calculation does not contain one eligible deposit.");

                var account = await AccountAsync(db, organizationId, bank.BankAccountId, ct);
                var current = await MarketplaceQueries.CaptureAsync(db, account!, record.Marketplace, record.Merchant, record.Key,
                    DateOnly.MaxValue.AddDays(-1), now, ct);
                if (current is null)
                    return Bounded();
                var fresh = SettlementEngine.Calculate(current);
                if (fresh.ExpectedMinor is null || fresh.BankStatus != "EligibleDeposit" || current.Deposits[0].Source.Id != bank.Id)
                    return Conflict("Current source evidence does not identify a unique eligible bank deposit.");
            }
            else
            {
                var reference = MarketplaceQueries.Reference("REF", record.Marketplace, record.Merchant, record.Key);
                if (record.Kind != MarketplaceRecordKind.Refund || record.RefundMode != RefundMode.Cash
                    || bank.AmountMinor != -record.AmountMinor || bank.Reference != reference)
                    return Conflict("A cash refund requires a matching debit for the scoped refund record.");
                var candidates = await db.BankTransactions.AsNoTracking().Where(value => value.OrganizationId == organizationId
                    && value.BankAccountId == bank.BankAccountId && value.Reference == reference).Take(2).CountAsync(ct);
                if (candidates != 1)
                    return Conflict("Multiple bank records claim this refund reference.");
            }

            var decision = new MarketplaceBankDecision
            {
                OrganizationId = organizationId, RecordId = record.Id, BankAccountId = bank.BankAccountId,
                BankTransactionId = bank.Id, ActorId = actor, RequestId = request.RequestId, Action = action,
                AmountMinor = record.AmountMinor, RunId = request.RunId, DecidedAt = now, Reason = reason
            };
            db.MarketplaceBankDecisions.Add(decision);
            Audit(db, organizationId, actor, decision.Id, action == MarketplaceBankAction.Deposit
                ? "marketplace.deposit-reconciled" : "marketplace.cash-refund-confirmed", now, context);
            await db.SaveChangesAsync(ct);
            await FinancialRevision.AdvanceAsync(db, organizationId, ct);
            await write.CommitAsync(ct);
            return Results.Created($"/api/v1/organizations/{organizationId}/marketplace/records", DescribeDecision(decision));
        }
        catch (Exception error) when (FinancialConflict(error))
        {
            return Conflict("The bank decision conflicts with retained evidence or previously consumed funds.");
        }
    }

    private static object DescribeDecision(MarketplaceBankDecision value) => new
    {
        value.Id, value.Action, value.RecordId, value.BankTransactionId, value.RunId, value.DecidedAt, value.ActorId,
        value.Reason, AmountMinor = Money(value.AmountMinor)
    };

    private static Discrepancy[] Observations(SettlementInput input, SettlementOutcome outcome)
    {
        var key = ReconciliationEvidence.Digest(ReconciliationEvidence.Serialize(new { input.Marketplace, input.Merchant, input.SettlementKey }));
        var result = new List<Discrepancy>();
        var transaction = input.Deposits.Length == 1 ? input.Deposits[0].Source.Id : (Guid?)null;
        var confirmed = input.Report is null ? Array.Empty<string>() : new[] { $"Marketplace source {input.Report.Source.Reference}." };

        void Add(DiscrepancyKind kind, long? expected, long? actual, long? difference, string cause, string[] missing) =>
            result.Add(new(kind, key, transaction, null, [], expected, actual, difference, confirmed,
                [cause], missing, null, 0, []));

        foreach (var item in outcome.Attribution)
        {
            if (!Enum.TryParse<DiscrepancyKind>(item.Category, out var kind))
                kind = DiscrepancyKind.SettlementUnresolved;
            Add(kind, item.ExpectedMinor, item.SourceMinor, item.ImpactMinor, item.Evidence, outcome.MissingEvidence);
        }
        if (outcome.Status is "Underpaid" or "Overpaid")
            Add(outcome.Status == "Underpaid" ? DiscrepancyKind.UnderpaidSettlement : DiscrepancyKind.OverpaidSettlement,
                outcome.ExpectedMinor, outcome.ActualMinor, outcome.DifferenceMinor,
                "Reported net differs from the versioned settlement calculation.", []);
        if (outcome.Status == "Unresolved" && result.Count == 0)
            Add(DiscrepancyKind.SettlementUnresolved, null, outcome.ActualMinor, null,
                "Applicable source evidence is incomplete.", outcome.MissingEvidence);
        if (outcome.BankStatus is "MissingDeposit" or "UnderpaidDeposit" or "OverpaidDeposit" or "ConflictingEvidence" or "PreviouslyAllocated")
        {
            var amount = input.Deposits.Length == 1 ? input.Deposits[0].AmountMinor : (long?)null;
            var delta = amount.HasValue && outcome.ActualMinor.HasValue ? (decimal)amount.Value - outcome.ActualMinor.Value : (decimal?)null;
            Add(DiscrepancyKind.SettlementBankEvidence, outcome.ActualMinor, amount,
                delta is >= long.MinValue and <= long.MaxValue ? (long)delta : null,
                outcome.BankStatus, [.. input.ContradictoryEvidence, "A unique, eligible bank credit and a matching settlement reference."]);
        }
        return [.. result];
    }

    internal static async Task<IResult?> LockForRoleAsync(LedgerLensDbContext db, Guid organizationId, Guid actor,
        OrganizationRole allowed, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", ct);
        await OrganizationAccess.LockAsync(db, organizationId, ct);
        var role = await db.Memberships.AsNoTracking().Where(value => value.OrganizationId == organizationId && value.UserId == actor)
            .Select(value => (OrganizationRole?)value.Role).SingleOrDefaultAsync(ct);
        return role is null ? Results.NotFound() : role == allowed ? null : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    internal static void Audit(LedgerLensDbContext db, Guid organization, Guid actor, Guid resource, string action, DateTimeOffset time,
        HttpContext context) => db.AuditEvents.Add(new()
        {
            OrganizationId = organization, ActorId = actor, ResourceId = resource, Action = action, OccurredAt = time,
            CorrelationId = context.TraceIdentifier
        });

    internal static bool ValidReason(string? reason) => reason is { Length: <= 1000 } && !string.IsNullOrWhiteSpace(reason)
        && !reason.Any(char.IsControl);

    private static Task<BankAccount?> AccountAsync(LedgerLensDbContext db, Guid organizationId, Guid id, CancellationToken ct) =>
        db.BankAccounts.AsNoTracking().SingleOrDefaultAsync(value => value.OrganizationId == organizationId && value.Id == id
            && value.Currency == TryMoney.Currency, ct);

    private static Task<Stored?> ExistingAsync(LedgerLensDbContext db, Guid organizationId, Guid requestId, CancellationToken ct) =>
        Query(db, organizationId, requestId: requestId).SingleOrDefaultAsync(ct);

    private static Task<Stored?> StoredAsync(LedgerLensDbContext db, Guid organizationId, Guid runId, CancellationToken ct) =>
        Query(db, organizationId, runId: runId).SingleOrDefaultAsync(ct);

    private static IQueryable<Stored> Query(LedgerLensDbContext db, Guid organizationId, Guid? runId = null, Guid? requestId = null) =>
        from scope in db.MarketplaceCalculations.AsNoTracking()
        join run in db.ReconciliationRuns.AsNoTracking() on scope.RunId equals run.Id
        join evidence in db.ReconciliationRunEvidence.AsNoTracking() on run.Id equals evidence.RunId
        where scope.OrganizationId == organizationId && (runId == null || run.Id == runId)
            && (requestId == null || run.RequestId == requestId)
        select new Stored(run, evidence, scope);

    private static object Describe(ReconciliationRun run, MarketplaceCalculation scope) => new
    {
        run.Id, run.BankAccountId, scope.Marketplace, scope.Merchant, scope.SettlementKey, run.Cutoff, run.AlgorithmVersion,
        run.ResultFingerprint, run.InputFingerprint, run.ConfigurationFingerprint, run.CompletedAt,
        FinancialRevision = Money(run.FinancialRevision), run.Unresolved
    };

    private static IResult Retry(Stored stored, Guid actor, string intent) => stored.Run.ActorId == actor && stored.Scope.IntentFingerprint == intent
        ? Results.Ok(Describe(stored.Run, stored.Scope)) : Conflict("This request identifier already has a different intent.");
    private static bool Supported(Stored stored) => stored.Run.AlgorithmVersion == SettlementEngine.Version
        && stored.Run.ConfigurationFingerprint == SettlementEngine.ConfigurationFingerprint;
    private static bool FinancialConflict(Exception error) => (error as PostgresException ?? error.InnerException as PostgresException)?.SqlState
        is PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.CheckViolation or PostgresErrorCodes.UniqueViolation
        or PostgresErrorCodes.ForeignKeyViolation;
    private static Guid Actor(HttpContext context) => Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static string Money(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static IResult Unsupported() => Results.Problem(title: "This historical algorithm or configuration is unavailable.",
        statusCode: 409, type: "urn:ledgerlens:unsupported-replay");
    private static IResult Invalid(string title) => Results.Problem(title: title, statusCode: 400);
    private static IResult Conflict(string title) => Results.Problem(title: title, statusCode: 409);
    private static IResult Bounded() => Results.Problem(title: "This scope exceeds the supported 2,000-record calculation limit.", statusCode: 422);
}
