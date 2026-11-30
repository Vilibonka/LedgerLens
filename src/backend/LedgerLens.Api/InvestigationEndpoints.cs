using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Serialization;
using LedgerLens.Domain;
using LedgerLens.Domain.Reconciliation;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerLens.Api;

internal static class InvestigationEndpoints
{
    private const int PostingLimit = 20;
    private static readonly OrganizationRole[] Readers = [OrganizationRole.FinanceAnalyst, OrganizationRole.Reviewer, OrganizationRole.Auditor];

    public static void MapInvestigations(this RouteGroupBuilder organization)
    {
        var allocations = organization.MapGroup("/reconciliation/runs/{runId:guid}/automatic-allocations");
        allocations.MapGet("/", AutomaticAllocationsAsync).RequireOrganization(Readers);
        allocations.MapPost("/{allocationId:guid}/review", OpenAllocationReviewAsync)
            .RequireOrganization(OrganizationRole.FinanceAnalyst).RequireRateLimiting("reconciliation");

        var cases = organization.MapGroup("/reconciliation/investigations").WithTags("Investigations");
        cases.MapGet("/", ListAsync).RequireOrganization(Readers);
        cases.MapGet("/{caseId:guid}", DetailAsync).RequireOrganization(Readers);
        cases.MapGet("/{caseId:guid}/observations", ObservationsAsync).RequireOrganization(Readers);
        cases.MapGet("/{caseId:guid}/decisions", HistoryAsync).RequireOrganization(Readers);
        cases.MapGet("/{caseId:guid}/sources", SourcesAsync).RequireOrganization(Readers);
        cases.MapGet("/{caseId:guid}/allocations", AllocationsAsync).RequireOrganization(Readers);
        cases.MapPost("/{caseId:guid}/decisions", DecideAsync)
            .RequireOrganization(OrganizationRole.FinanceAnalyst, OrganizationRole.Reviewer).RequireRateLimiting("reconciliation");
    }

    private static async Task<IResult> ListAsync(Guid organizationId, Guid? accountId, DiscrepancyKind? kind,
        InvestigationStatus? status, bool? candidates, int? offset, int? limit, LedgerLensDbContext db, CancellationToken ct)
    {
        if ((kind is { } classification && !Enum.IsDefined(classification))
            || (status is { } state && !Enum.IsDefined(state)))
            return Invalid("Unknown investigation filter.");

        var page = await (from investigation in db.InvestigationCases.AsNoTracking()
                          join observation in db.InvestigationObservations.AsNoTracking()
                            on new { investigation.OrganizationId, investigation.BankAccountId, CaseId = investigation.Id, RunId = investigation.LatestRunId }
                            equals new { observation.OrganizationId, observation.BankAccountId, observation.CaseId, observation.RunId }
                          where investigation.OrganizationId == organizationId
                             && (accountId == null || investigation.BankAccountId == accountId)
                             && (kind == null || investigation.Kind == kind)
                             && (status == null || investigation.Status == status)
                             && (candidates == null || investigation.HasCandidates == candidates)
                          orderby investigation.ObservedAt descending, investigation.Id
                          select new { Investigation = investigation, observation.Evidence }).Page(offset, limit).ToArrayAsync(ct);
        return Results.Ok(page.Select(value => new { value.Investigation, Evidence = Evidence(value.Evidence) }));
    }

    private static async Task<IResult> DetailAsync(Guid organizationId, Guid caseId, Guid? runId, LedgerLensDbContext db, CancellationToken ct)
    {
        await using var read = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var investigation = await FindAsync(db, organizationId, caseId, ct);
        if (investigation is null)
            return Results.NotFound();

        var observation = await InvestigationQueries.ObservationAsync(db, investigation, runId ?? investigation.LatestRunId, ct);
        if (observation is null)
            return Results.NotFound();

        var run = await LoadRunAsync(db, investigation, observation.RunId, ct);
        var evidence = Evidence(observation.Evidence);
        var invoiceIds = evidence.Candidates.Select(value => value.InvoiceId).Append(evidence.InvoiceId ?? Guid.Empty).ToHashSet();
        if (evidence.SubsetSearch is { } search)
            invoiceIds.UnionWith(search.Combinations.SelectMany(value => value.Lines).Select(value => value.InvoiceId));
        var paymentIds = evidence.RelatedTransactionIds.Append(evidence.TransactionId ?? Guid.Empty).ToHashSet();
        var balances = await LiveBalancesAsync(db, run.Snapshot, invoiceIds, paymentIds, ct);
        var revision = await FinancialRevision.ReadAsync(db, organizationId, ct);
        var decisions = Decisions(db, investigation).Where(value => value.RunId == observation.RunId);
        var reviewed = await decisions.Where(value => value.Action == ReviewAction.ConfirmCandidate || value.Action == ReviewAction.RejectCandidate)
            .Select(value => value.Details).ToArrayAsync(ct);
        await read.CommitAsync(ct);
        return Results.Ok(new
        {
            Investigation = investigation, Evidence = evidence, observation.RunId, observation.ObservedAt, run.Cutoff,
            FinancialRevision = Money(revision), ObservationVersion = observation.AlgorithmVersion,
            Invoices = run.Snapshot.Invoices.Where(value => invoiceIds.Contains(value.Id)),
            Payments = run.Snapshot.Transactions.Where(value => paymentIds.Contains(value.Id)),
            Current = balances,
            ReviewedCandidateIds = reviewed.Select(value => ReconciliationEvidence.Deserialize<DecisionDetails>(value).CandidateInvoiceId)
        });
    }

    private static async Task<IResult> ObservationsAsync(Guid organizationId, Guid caseId, int? offset, int? limit,
        LedgerLensDbContext db, CancellationToken ct)
    {
        var investigation = await FindAsync(db, organizationId, caseId, ct);
        if (investigation is null)
            return Results.NotFound();

        var observations = await db.InvestigationObservations.AsNoTracking()
            .Where(value => value.OrganizationId == organizationId && value.BankAccountId == investigation.BankAccountId
                && value.CaseId == caseId)
            .OrderByDescending(value => value.ObservedAt).ThenBy(value => value.RunId).Page(offset, limit).ToArrayAsync(ct);
        return Results.Ok(observations.Select(value => new { value.RunId, value.ObservedAt, value.AlgorithmVersion, Evidence = Evidence(value.Evidence) }));
    }

    private static async Task<IResult> HistoryAsync(Guid organizationId, Guid caseId, int? offset, int? limit,
        LedgerLensDbContext db, CancellationToken ct)
    {
        var investigation = await FindAsync(db, organizationId, caseId, ct);
        if (investigation is null)
            return Results.NotFound();

        var decisions = await Decisions(db, investigation).OrderByDescending(value => value.CaseVersion)
            .Page(offset, limit).ToArrayAsync(ct);
        return Results.Ok(decisions.Select(Describe));
    }

    private static async Task<IResult> SourcesAsync(Guid organizationId, Guid caseId, string? type, string? search, int? offset,
        int? limit, LedgerLensDbContext db, CancellationToken ct)
    {
        if (type is not ("invoice" or "payment") || search?.Length > 128)
            return Invalid("Select a source type and use a search of at most 128 characters.");

        var investigation = await FindAsync(db, organizationId, caseId, ct);
        if (investigation is null)
            return Results.NotFound();

        var run = await LoadRunAsync(db, investigation, investigation.LatestRunId, ct);
        var term = search?.Trim() ?? "";
        var start = Math.Max(offset ?? 0, 0);
        var count = Math.Clamp(limit ?? 50, 1, 100);
        var invoiceIds = run.Snapshot.Invoices.Where(value => type == "invoice"
                && (value.Reference.Contains(term, StringComparison.OrdinalIgnoreCase) || value.IssuerKey.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .Skip(start).Take(count).Select(value => value.Id).ToHashSet();
        var paymentIds = run.Snapshot.Transactions.Where(value => type == "payment" && value.AmountMinor > 0
                && (value.ExternalKey.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || (value.Reference ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)))
            .Skip(start).Take(count).Select(value => value.Id).ToHashSet();
        var balances = await LiveBalancesAsync(db, run.Snapshot, invoiceIds, paymentIds, ct);
        return Results.Ok(new { RunId = investigation.LatestRunId, balances.Invoices, balances.Payments });
    }

    private static async Task<IResult> AllocationsAsync(Guid organizationId, Guid caseId, int? offset, int? limit,
        LedgerLensDbContext db, CancellationToken ct)
    {
        var investigation = await FindAsync(db, organizationId, caseId, ct);
        if (investigation is null)
            return Results.NotFound();

        var observation = await InvestigationQueries.ObservationAsync(db, investigation, investigation.LatestRunId, ct);
        var evidence = Evidence(observation!.Evidence);
        var allocations = await db.ReconciliationAllocations.AsNoTracking()
            .Where(value => value.OrganizationId == organizationId && value.BankAccountId == investigation.BankAccountId
                && (evidence.AllocationId == null || value.Id == evidence.AllocationId)
                && (value.BankTransactionId == evidence.TransactionId || value.InvoiceId == evidence.InvoiceId))
            .OrderBy(value => value.Id).Page(offset, limit)
            .Select(value => new
            {
                Allocation = value,
                Reversed = db.AllocationReversals.Where(reverse => reverse.OrganizationId == organizationId
                    && reverse.BankAccountId == investigation.BankAccountId && reverse.AllocationId == value.Id)
                    .Sum(reverse => reverse.AmountMinor)
            }).ToArrayAsync(ct);
        return Results.Ok(allocations.Select(value => new
        {
            value.Allocation.Id, value.Allocation.RunId, value.Allocation.ReviewDecisionId, value.Allocation.InvoiceId,
            value.Allocation.BankTransactionId, AmountMinor = Money(value.Allocation.AmountMinor), ReversedMinor = Money(value.Reversed),
            ReversibleMinor = Money(checked(value.Allocation.AmountMinor - value.Reversed))
        }));
    }

    private static async Task<IResult> AutomaticAllocationsAsync(Guid organizationId, Guid runId, int? offset, int? limit,
        LedgerLensDbContext db, CancellationToken ct)
    {
        if (!await db.ReconciliationRuns.AnyAsync(value => value.OrganizationId == organizationId && value.Id == runId, ct))
            return Results.NotFound();

        var rows = await (from allocation in db.ReconciliationAllocations.AsNoTracking()
                          join invoice in db.Invoices.AsNoTracking()
                            on new { allocation.OrganizationId, Id = allocation.InvoiceId, allocation.Currency }
                            equals new { invoice.OrganizationId, invoice.Id, invoice.Currency }
                          join payment in db.BankTransactions.AsNoTracking()
                            on new { allocation.OrganizationId, Id = allocation.BankTransactionId, allocation.BankAccountId, allocation.Currency }
                            equals new { payment.OrganizationId, payment.Id, payment.BankAccountId, payment.Currency }
                          where allocation.OrganizationId == organizationId && allocation.RunId == runId && allocation.ReviewDecisionId == null
                          orderby payment.BookingDate, payment.ExternalKey, allocation.Id
                          select new { allocation.Id, allocation.AmountMinor, invoice.InvoiceNumber, invoice.IssuerKey, payment.ExternalKey })
            .Page(offset, limit).ToArrayAsync(ct);
        return Results.Ok(rows.Select(value => new
        {
            value.Id, value.InvoiceNumber, value.IssuerKey, value.ExternalKey, AmountMinor = Money(value.AmountMinor)
        }));
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record AllocationReviewRequest(Guid RequestId, string? Reason);

    private static async Task<IResult> OpenAllocationReviewAsync(Guid organizationId, Guid runId, Guid allocationId,
        AllocationReviewRequest request, HttpContext context, LedgerLensDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || request.Reason is not { Length: <= 1000 } supplied || string.IsNullOrWhiteSpace(supplied))
            return Invalid("Supply a request ID and a reason for reviewing this allocation.");

        var actor = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var reason = supplied.Trim();
        var intent = ReconciliationEvidence.Digest(ReconciliationEvidence.Serialize(new { runId, allocationId, reason }));
        try
        {
            await using var write = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", ct);
            await OrganizationAccess.LockAsync(db, organizationId, ct);
            var role = await db.Memberships.AsNoTracking().Where(value => value.OrganizationId == organizationId && value.UserId == actor)
                .Select(value => (OrganizationRole?)value.Role).SingleOrDefaultAsync(ct);
            if (role is null)
                return Results.NotFound();
            if (role != OrganizationRole.FinanceAnalyst)
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var prior = await db.InvestigationDecisions.AsNoTracking().SingleOrDefaultAsync(value =>
                value.OrganizationId == organizationId && value.RequestId == request.RequestId, ct);
            if (prior is not null)
                return prior.ActorId == actor && prior.IntentFingerprint == intent
                    ? Results.Ok(new { prior.CaseId }) : Conflict("This request ID is already in use.", "request-in-use");

            var allocation = await db.ReconciliationAllocations.AsNoTracking().SingleOrDefaultAsync(value =>
                value.OrganizationId == organizationId && value.RunId == runId && value.Id == allocationId && value.ReviewDecisionId == null, ct);
            if (allocation is null)
                return Results.NotFound();

            var key = $"allocation:{allocationId:N}";
            var existing = await db.InvestigationCases.AsNoTracking().SingleOrDefaultAsync(value => value.OrganizationId == organizationId
                && value.BankAccountId == allocation.BankAccountId && value.Kind == DiscrepancyKind.AllocationReview && value.ConditionKey == key, ct);
            if (existing is not null)
                return Results.Ok(new { CaseId = existing.Id });

            var revision = await FinancialRevision.LockAsync(db, organizationId, ct);
            var now = clock.GetUtcNow();
            var investigation = new InvestigationCase
            {
                OrganizationId = organizationId, BankAccountId = allocation.BankAccountId, Kind = DiscrepancyKind.AllocationReview,
                ConditionKey = key, OpenedAt = now, ObservedAt = now, LatestRunId = runId,
                Status = InvestigationStatus.EvidenceRequested, Version = 1
            };
            var evidence = new Discrepancy(DiscrepancyKind.AllocationReview, key, allocation.BankTransactionId, allocation.InvoiceId,
                [], null, null, null, ["The original run recorded this automatic allocation."], [],
                ["Independent confirmation of the correct remittance and allocation."], null, 0, [])
            {
                AllocationId = allocationId
            };
            var decision = new InvestigationDecision
            {
                OrganizationId = organizationId, BankAccountId = allocation.BankAccountId, CaseId = investigation.Id,
                RunId = runId, ActorId = actor, RequestId = request.RequestId, IntentFingerprint = intent,
                Action = ReviewAction.RequestEvidence, BeforeStatus = InvestigationStatus.Open,
                AfterStatus = InvestigationStatus.EvidenceRequested, CaseVersion = 1, FinancialRevision = revision,
                DecidedAt = now, Reason = reason, Details = ReconciliationEvidence.Serialize(new DecisionDetails(null, [], null))
            };
            db.InvestigationCases.Add(investigation);
            db.InvestigationObservations.Add(new()
            {
                OrganizationId = organizationId, BankAccountId = allocation.BankAccountId, CaseId = investigation.Id,
                RunId = runId, ObservedAt = now, AlgorithmVersion = InvestigationEngine.Version, Evidence = ReconciliationEvidence.Serialize(evidence)
            });
            db.InvestigationDecisions.Add(decision);
            db.AuditEvents.Add(new()
            {
                OrganizationId = organizationId, ActorId = actor, ResourceId = decision.Id, Action = "investigation.RequestEvidence",
                CorrelationId = context.TraceIdentifier, OccurredAt = now
            });
            await db.SaveChangesAsync(ct);
            await write.CommitAsync(ct);
            return Results.Ok(new { CaseId = investigation.Id });
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return Conflict("A financial write is in progress. Retry with the same request ID.", "financial-lock");
        }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record PostingRequest(Guid TransactionId, Guid InvoiceId, string? AmountMinor);

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ReviewRequest(Guid RequestId, Guid RunId, int? CaseVersion, string? FinancialRevision,
        ReviewAction? Action, string? Reason, Guid? CandidateInvoiceId, PostingRequest?[]? Postings, Guid? AllocationId, string? AmountMinor);

    private sealed record Posting(Guid TransactionId, Guid InvoiceId, string AmountMinor, string PaymentBefore, string PaymentAfter,
        string InvoiceBefore, string InvoiceAfter, Guid AllocationId);
    private sealed record DecisionDetails(Guid? CandidateInvoiceId, Posting[] Postings, Posting? Reversal);
    private sealed record LiveBalances(InvoiceInput[] Invoices, PaymentInput[] Payments);
    private sealed record OriginalRun(Guid ActorId, DateOnly Cutoff, ReconciliationSnapshot Snapshot, bool Marketplace);

    private static async Task<IResult> DecideAsync(Guid organizationId, Guid caseId, ReviewRequest request, HttpContext context,
        LedgerLensDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!Validate(request, out var requestedRevision) || request.Reason is null || request.Action is not { } action)
            return Invalid("Supply a request ID, observation, versions, reason and exactly the fields required for the action.");

        var actor = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var reason = request.Reason.Trim();
        var intent = ReconciliationEvidence.Digest(ReconciliationEvidence.Serialize(request with { Reason = reason }));
        try
        {
            await using var write = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", ct);
            await OrganizationAccess.LockAsync(db, organizationId, ct);
            var role = await db.Memberships.AsNoTracking().Where(value => value.OrganizationId == organizationId && value.UserId == actor)
                .Select(value => (OrganizationRole?)value.Role).SingleOrDefaultAsync(ct);
            if (role is null)
                return Results.NotFound();
            if (role != OrganizationRole.Reviewer && !(role == OrganizationRole.FinanceAnalyst && action == ReviewAction.RequestEvidence))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var previous = await db.InvestigationDecisions.AsNoTracking().SingleOrDefaultAsync(value =>
                value.OrganizationId == organizationId && value.RequestId == request.RequestId, ct);
            if (previous is not null)
                return previous.ActorId == actor && previous.CaseId == caseId && previous.IntentFingerprint == intent
                    ? Results.Ok(Describe(previous)) : Conflict("This request ID is already in use.", "request-in-use");

            var investigation = await db.InvestigationCases.SingleOrDefaultAsync(value =>
                value.OrganizationId == organizationId && value.Id == caseId, ct);
            if (investigation is null)
                return Results.NotFound();

            var revision = await FinancialRevision.LockAsync(db, organizationId, ct);
            if (revision != requestedRevision || investigation.Version != request.CaseVersion || investigation.LatestRunId != request.RunId)
                return Conflict("The investigation or financial balances changed. Refresh before deciding.", "stale-review");

            var original = await LoadRunAsync(db, investigation, request.RunId, ct);
            if (action != ReviewAction.RequestEvidence && (original.ActorId == actor || await Decisions(db, investigation)
                .AnyAsync(value => value.ActorId == actor && value.Action == ReviewAction.RequestEvidence, ct)))
                return Results.Problem(title: "A different reviewer must decide work prepared by this user.", statusCode: 403);

            if (!TryTransition(investigation.Status, action, out var next)
                || (investigation.Kind == DiscrepancyKind.AllocationReview && action is ReviewAction.Allocate or ReviewAction.ConfirmCandidate)
                || (original.Marketplace && action is not (ReviewAction.RequestEvidence or ReviewAction.Resolve or ReviewAction.Reopen)))
                return Conflict("This action is unavailable in the current state.", "invalid-transition");

            var observation = await InvestigationQueries.ObservationAsync(db, investigation, request.RunId, ct);
            var evidence = Evidence(observation!.Evidence);
            if (request.CandidateInvoiceId is { } candidateId)
            {
                if (!evidence.Candidates.Any(value => value.InvoiceId == candidateId))
                    return Invalid("The selected candidate is outside this observation.");
                var reviewed = await Decisions(db, investigation).Where(value => value.RunId == request.RunId
                    && (value.Action == ReviewAction.ConfirmCandidate || value.Action == ReviewAction.RejectCandidate))
                    .Select(value => value.Details).ToArrayAsync(ct);
                if (reviewed.Any(value => ReconciliationEvidence.Deserialize<DecisionDetails>(value).CandidateInvoiceId == candidateId))
                    return Conflict("The candidate already has a decision for this observation.", "invalid-transition");
            }

            var decisionId = Guid.NewGuid();
            var postings = new List<ReconciliationAllocation>();
            var entries = new List<Posting>();
            Posting? reversal = null;
            if (action is ReviewAction.Allocate or ReviewAction.ConfirmCandidate)
            {
                var candidate = request.CandidateInvoiceId is { } id ? evidence.Candidates.Single(value => value.InvoiceId == id) : null;
                if (candidate is { ProposedMinor: <= 0 })
                    return Conflict("The candidate has no positive proposed allocation.", "invalid-balance");
                var wanted = request.Postings ?? [new(evidence.TransactionId!.Value, candidate!.InvoiceId, Money(candidate.ProposedMinor))];
                if (!await PreparePostingsAsync(db, investigation, original.Snapshot, evidence, wanted,
                    decisionId, request.RunId, postings, entries, ct))
                    return Conflict("The selected source records or current balances do not cover the requested allocation.", "invalid-balance");
            }
            else if (action == ReviewAction.Reverse)
            {
                reversal = await PrepareReversalAsync(db, investigation, original.Snapshot, evidence, decisionId,
                    request.AllocationId!.Value, ParseMoney(request.AmountMinor), ct);
                if (reversal is null)
                    return Conflict("The scoped allocation has insufficient unreversed funds.", "invalid-balance");
            }

            var now = clock.GetUtcNow();
            var decision = new InvestigationDecision
            {
                Id = decisionId, OrganizationId = organizationId, BankAccountId = investigation.BankAccountId, ActorId = actor,
                CaseId = caseId, RunId = request.RunId, RequestId = request.RequestId, IntentFingerprint = intent, Action = action,
                BeforeStatus = investigation.Status, AfterStatus = next, CaseVersion = checked(investigation.Version + 1),
                FinancialRevision = revision, DecidedAt = now, Reason = reason,
                Details = ReconciliationEvidence.Serialize(new DecisionDetails(request.CandidateInvoiceId, entries.ToArray(), reversal))
            };
            investigation.Status = next;
            investigation.Version = decision.CaseVersion;
            db.InvestigationDecisions.Add(decision);
            db.AuditEvents.Add(new()
            {
                OrganizationId = organizationId, ActorId = actor, ResourceId = decision.Id,
                Action = $"investigation.{action}", CorrelationId = context.TraceIdentifier, OccurredAt = now
            });
            await db.SaveChangesAsync(ct);

            // Each insert records the balance seen after its preceding posting.
            foreach (var posting in postings)
            {
                db.ReconciliationAllocations.Add(posting);
                await db.SaveChangesAsync(ct);
            }

            if (postings.Count > 0 || reversal is not null)
                await FinancialRevision.AdvanceAsync(db, organizationId, ct);
            await write.CommitAsync(ct);
            return Results.Ok(Describe(decision));
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return Conflict("A financial write is in progress. Retry with the same request ID.", "financial-lock");
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.CheckViolation or PostgresErrorCodes.UniqueViolation })
        {
            return Conflict("The financial write conflicted with the stored balances or decision.", "financial-conflict");
        }
    }

    private static async Task<bool> PreparePostingsAsync(LedgerLensDbContext db, InvestigationCase investigation,
        ReconciliationSnapshot snapshot, Discrepancy evidence, PostingRequest?[] wanted, Guid decisionId, Guid runId,
        List<ReconciliationAllocation> postings, List<Posting> entries, CancellationToken ct)
    {
        var invoiceIds = wanted.Select(value => value!.InvoiceId).ToHashSet();
        var transactionIds = wanted.Select(value => value!.TransactionId).ToHashSet();
        if (wanted.Any(value => value!.InvoiceId != evidence.InvoiceId && value.TransactionId != evidence.TransactionId)
            || !invoiceIds.IsSubsetOf(snapshot.Invoices.Select(value => value.Id))
            || !transactionIds.IsSubsetOf(snapshot.Transactions.Select(value => value.Id)))
            return false;

        var current = await LiveBalancesAsync(db, snapshot, invoiceIds, transactionIds, ct);
        var invoices = current.Invoices.ToDictionary(value => value.Id, value => value.OutstandingMinor);
        var funds = current.Payments.ToDictionary(value => value.Id, value => value.AvailableMinor);
        foreach (var requested in wanted)
        {
            var item = requested!;
            var amount = ParseMoney(item.AmountMinor);
            if (!invoices.TryGetValue(item.InvoiceId, out var invoiceBefore) || amount > invoiceBefore
                || !funds.TryGetValue(item.TransactionId, out var paymentBefore) || amount > paymentBefore)
                return false;

            var invoiceAfter = checked(invoiceBefore - amount);
            var paymentAfter = checked(paymentBefore - amount);
            invoices[item.InvoiceId] = invoiceAfter;
            funds[item.TransactionId] = paymentAfter;
            var posting = new ReconciliationAllocation
            {
                OrganizationId = investigation.OrganizationId, BankAccountId = investigation.BankAccountId,
                RunId = runId, ReviewDecisionId = decisionId, BankTransactionId = item.TransactionId, InvoiceId = item.InvoiceId,
                AmountMinor = amount, InvoiceBefore = invoiceBefore, InvoiceAfter = invoiceAfter
            };
            postings.Add(posting);
            entries.Add(new(item.TransactionId, item.InvoiceId, Money(amount), Money(paymentBefore), Money(paymentAfter),
                Money(invoiceBefore), Money(invoiceAfter), posting.Id));
        }
        return true;
    }

    private static async Task<Posting?> PrepareReversalAsync(LedgerLensDbContext db, InvestigationCase investigation,
        ReconciliationSnapshot snapshot, Discrepancy evidence, Guid decisionId, Guid allocationId, long amount, CancellationToken ct)
    {
        var allocation = await db.ReconciliationAllocations.AsNoTracking().SingleOrDefaultAsync(value =>
            value.OrganizationId == investigation.OrganizationId && value.BankAccountId == investigation.BankAccountId
            && value.Id == allocationId, ct);
        if (allocation is null || (evidence.AllocationId is { } target && allocation.Id != target)
            || (allocation.BankTransactionId != evidence.TransactionId && allocation.InvoiceId != evidence.InvoiceId)
            || !snapshot.Invoices.Any(value => value.Id == allocation.InvoiceId)
            || !snapshot.Transactions.Any(value => value.Id == allocation.BankTransactionId))
            return null;

        var reversed = await db.AllocationReversals.Where(value => value.OrganizationId == investigation.OrganizationId
            && value.BankAccountId == investigation.BankAccountId && value.AllocationId == allocationId).SumAsync(value => value.AmountMinor, ct);
        if (amount > checked(allocation.AmountMinor - reversed))
            return null;

        var current = await LiveBalancesAsync(db, snapshot, new[] { allocation.InvoiceId }, new[] { allocation.BankTransactionId }, ct);
        var invoice = current.Invoices.Single();
        var payment = current.Payments.Single();
        var invoiceAfter = checked(invoice.OutstandingMinor + amount);
        var paymentAfter = checked(payment.AvailableMinor + amount);
        if (invoiceAfter > invoice.PayableMinor || paymentAfter > payment.AmountMinor)
            return null;

        db.AllocationReversals.Add(new()
        {
            OrganizationId = investigation.OrganizationId, BankAccountId = investigation.BankAccountId,
            AllocationId = allocation.Id, ReviewDecisionId = decisionId, AmountMinor = amount
        });
        return new(allocation.BankTransactionId, allocation.InvoiceId, Money(amount), Money(payment.AvailableMinor), Money(paymentAfter),
            Money(invoice.OutstandingMinor), Money(invoiceAfter), allocation.Id);
    }

    private static bool Validate(ReviewRequest request, out long revision)
    {
        revision = -1;
        if (request.RequestId == Guid.Empty || request.RunId == Guid.Empty || request.CaseVersion is not >= 0
            || request.Reason?.Trim().Length is not (>= 1 and <= 1000) || request.Reason.Length > 1000
            || !long.TryParse(request.FinancialRevision, NumberStyles.None, CultureInfo.InvariantCulture, out revision))
            return false;
        if (request.Action is ReviewAction.Allocate)
            return request.CandidateInvoiceId is null && request.AllocationId is null && request.AmountMinor is null
                && request.Postings is { Length: >= 1 and <= PostingLimit } postings
                && postings.All(value => value is not null && value.InvoiceId != Guid.Empty && value.TransactionId != Guid.Empty
                    && ParseMoney(value.AmountMinor) > 0)
                && postings.Select(value => (value!.TransactionId, value.InvoiceId)).Distinct().Count() == postings.Length;
        if (request.Action is ReviewAction.Reverse)
            return request.Postings is null && request.CandidateInvoiceId is null && request.AllocationId is { } id
                && id != Guid.Empty && ParseMoney(request.AmountMinor) > 0;
        if (request.Postings is not null || request.AmountMinor is not null || request.AllocationId is not null)
            return false;
        return request.Action switch
        {
            ReviewAction.ConfirmCandidate or ReviewAction.RejectCandidate => request.CandidateInvoiceId is { } candidate && candidate != Guid.Empty,
            ReviewAction.RequestEvidence or ReviewAction.Resolve or ReviewAction.Reopen => request.CandidateInvoiceId is null,
            _ => false
        };
    }

    private static bool TryTransition(InvestigationStatus current, ReviewAction action, out InvestigationStatus next)
    {
        next = current;
        if (current == InvestigationStatus.Resolved)
        {
            next = InvestigationStatus.Open;
            return action == ReviewAction.Reopen;
        }

        if (action == ReviewAction.RequestEvidence)
        {
            next = InvestigationStatus.EvidenceRequested;
            return current == InvestigationStatus.Open;
        }
        if (action == ReviewAction.Resolve)
            next = InvestigationStatus.Resolved;
        return action != ReviewAction.Reopen;
    }

    private static Task<InvestigationCase?> FindAsync(LedgerLensDbContext db, Guid organizationId, Guid id, CancellationToken ct) =>
        db.InvestigationCases.AsNoTracking().SingleOrDefaultAsync(value => value.OrganizationId == organizationId && value.Id == id, ct);

    private static IQueryable<InvestigationDecision> Decisions(LedgerLensDbContext db, InvestigationCase investigation) =>
        db.InvestigationDecisions.AsNoTracking().Where(value => value.OrganizationId == investigation.OrganizationId
            && value.BankAccountId == investigation.BankAccountId && value.CaseId == investigation.Id);

    private static async Task<OriginalRun> LoadRunAsync(LedgerLensDbContext db, InvestigationCase investigation, Guid runId, CancellationToken ct)
    {
        var original = await (from run in db.ReconciliationRuns.AsNoTracking()
                              join evidence in db.ReconciliationRunEvidence.AsNoTracking() on run.Id equals evidence.RunId
                              where run.OrganizationId == investigation.OrganizationId && run.BankAccountId == investigation.BankAccountId
                                && run.Id == runId
                              select new { run.ActorId, run.Cutoff, evidence.Snapshot,
                                  Marketplace = db.MarketplaceCalculations.Any(scope => scope.RunId == run.Id) }).SingleAsync(ct);
        var snapshot = original.Marketplace
            ? new ReconciliationSnapshot(investigation.OrganizationId, investigation.BankAccountId, "", original.Cutoff, [], [])
            : ReconciliationEvidence.Deserialize<ReconciliationSnapshot>(original.Snapshot);
        return new(original.ActorId, original.Cutoff, snapshot, original.Marketplace);
    }

    private static async Task<LiveBalances> LiveBalancesAsync(LedgerLensDbContext db, ReconciliationSnapshot snapshot,
        Guid[] invoiceIds, Guid[] paymentIds, CancellationToken ct)
    {
        var invoices = await ReconciliationQueries.WithBalances(db, db.Invoices.AsNoTracking().Where(value =>
                value.OrganizationId == snapshot.OrganizationId && value.Currency == TryMoney.Currency
                && value.Source == ExactReferenceEngine.InvoiceSource && invoiceIds.Contains(value.Id))
            .OrderBy(value => value.IssueDate).ThenBy(value => value.Id)).ToArrayAsync(ct);
        var payments = await ReconciliationQueries.WithPaymentBalances(db, db.BankTransactions.AsNoTracking().Where(value =>
                value.OrganizationId == snapshot.OrganizationId && value.BankAccountId == snapshot.BankAccountId
                && value.Currency == TryMoney.Currency && value.Source == snapshot.BankSource && paymentIds.Contains(value.Id))
            .OrderBy(value => value.BookingDate).ThenBy(value => value.Id)).ToArrayAsync(ct);
        return new(invoices, payments);
    }

    private static Task<LiveBalances> LiveBalancesAsync(LedgerLensDbContext db, ReconciliationSnapshot snapshot,
        HashSet<Guid> invoiceIds, HashSet<Guid> paymentIds, CancellationToken ct) =>
        LiveBalancesAsync(db, snapshot, invoiceIds.ToArray(), paymentIds.ToArray(), ct);

    private static object Describe(InvestigationDecision value) => new
    {
        value.Id, value.CaseId, value.RunId, value.ActorId, value.RequestId, value.Action, value.BeforeStatus, value.AfterStatus,
        value.CaseVersion, FinancialRevision = Money(value.FinancialRevision), value.DecidedAt, value.Reason,
        Details = ReconciliationEvidence.Deserialize<DecisionDetails>(value.Details)
    };

    private static Discrepancy Evidence(string value) => ReconciliationEvidence.Deserialize<Discrepancy>(value);
    private static long ParseMoney(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) ? amount : 0;
    private static string Money(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static IResult Invalid(string title) => Results.Problem(title: title, statusCode: 400);
    private static IResult Conflict(string title, string type) => Results.Problem(title: title, statusCode: 409, type: $"urn:ledgerlens:{type}");
}
