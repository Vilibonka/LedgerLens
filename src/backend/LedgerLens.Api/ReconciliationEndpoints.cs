using System.Data;
using System.Security.Claims;
using System.Text.Json.Serialization;
using LedgerLens.Domain;
using LedgerLens.Domain.Reconciliation;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerLens.Api;

internal static class ReconciliationEndpoints
{
    public static void MapReconciliation(this RouteGroupBuilder organization)
    {
        var runs = organization.MapGroup("/reconciliation/runs").WithTags("Reconciliation");
        var readers = new[] { OrganizationRole.FinanceAnalyst, OrganizationRole.Reviewer, OrganizationRole.Auditor };
        runs.MapPost("/", StartAsync).RequireOrganization(OrganizationRole.FinanceAnalyst).RequireRateLimiting("reconciliation");
        runs.MapGet("/", HistoryAsync).RequireOrganization(readers);
        runs.MapGet("/{runId:guid}", DetailAsync).RequireOrganization(readers);
        runs.MapGet("/{runId:guid}/reproduce", ReproduceAsync).RequireOrganization(readers).RequireRateLimiting("reconciliation");
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record StartRequest(Guid RequestId, Guid BankAccountId, DateOnly? Cutoff);

    private static async Task<IResult> StartAsync(Guid organizationId, StartRequest request, HttpContext context,
        LedgerLensDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || request.BankAccountId == Guid.Empty || request.Cutoff is not { } cutoff || cutoff == DateOnly.MinValue)
            return Results.Problem(title: "A request ID, bank account and business cutoff are required.", statusCode: 400);

        var actor = Guid.Parse(context.User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var existing = await FindRequestAsync(db, organizationId, request.RequestId, ct);
        if (existing is not null)
            return Retry(existing, actor, request, cutoff);

        var started = clock.GetUtcNow();
        long revision;
        ReconciliationSnapshot? snapshot;
        await using (var capture = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct))
        {
            var bank = await AccountAsync(db, organizationId, request.BankAccountId, ct);
            if (bank is null)
                return Results.NotFound();

            revision = await FinancialRevision.ReadAsync(db, organizationId, ct);
            snapshot = await ReconciliationQueries.CaptureAsync(db, bank, cutoff, ct);
            await capture.CommitAsync(ct);
        }

        if (snapshot is null)
            return Results.Problem(title: "The selected scope exceeds 2,000 invoices or 2,000 bank transactions.", statusCode: 422);

        ct.ThrowIfCancellationRequested();
        var outcome = ExactReferenceEngine.Run(snapshot);
        Discrepancy[] observations;
        using (var deadline = new CancellationTokenSource(SubsetMatching.OperationalTimeout, clock))
        using (var budget = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token))
        {
            try
            {
                observations = InvestigationEngine.ObserveWithCombinations(snapshot, outcome, out _, budget.Token);
                budget.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
            {
                return Results.Problem(title: "Reconciliation evaluation timed out. Retry using the same request ID.",
                    statusCode: 503, type: "urn:ledgerlens:evaluation-timeout");
            }
        }
        var postings = outcome.Transactions.Where(value => value.AllocatedMinor > 0).ToArray();
        var snapshotJson = ReconciliationEvidence.Serialize(snapshot);
        var outcomeJson = ReconciliationEvidence.Serialize(outcome);

        try
        {
            await using var write = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'", ct);
            await OrganizationAccess.LockAsync(db, organizationId, ct);
            var role = await db.Memberships.AsNoTracking()
                .Where(value => value.OrganizationId == organizationId && value.UserId == actor)
                .Select(value => (OrganizationRole?)value.Role).SingleOrDefaultAsync(ct);
            if (role is null)
                return Results.NotFound();
            if (role != OrganizationRole.FinanceAnalyst)
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            existing = await FindRequestAsync(db, organizationId, request.RequestId, ct);
            if (existing is not null)
                return Retry(existing, actor, request, cutoff);

            var currentRevision = await FinancialRevision.LockAsync(db, organizationId, ct);
            if (currentRevision != revision
                || !await ReconciliationQueries.BalancesStillAvailableAsync(db, outcome, postings, ct))
                return Results.Problem(title: "Financial state changed. Start again to capture current balances.",
                    statusCode: 409, type: "urn:ledgerlens:stale-snapshot");

            var finished = clock.GetUtcNow();
            var run = new ReconciliationRun
            {
                OrganizationId = organizationId, BankAccountId = request.BankAccountId, ActorId = actor, RequestId = request.RequestId,
                Cutoff = cutoff, AlgorithmVersion = ExactReferenceEngine.Version,
                ConfigurationFingerprint = ReconciliationEvidence.ConfigurationFingerprint, FinancialRevision = revision,
                InputFingerprint = ReconciliationEvidence.Digest(snapshotJson), ResultFingerprint = ReconciliationEvidence.Digest(outcomeJson),
                StartedAt = started, CompletedAt = finished < started ? started : finished, CorrelationId = context.TraceIdentifier,
                Allocations = postings.Length, Unresolved = outcome.Transactions.Count(value => value.Status == MatchStatus.Unresolved)
            };
            db.ReconciliationRuns.Add(run);
            db.ReconciliationRunEvidence.Add(new() { RunId = run.Id, Snapshot = snapshotJson, Outcome = outcomeJson });
            db.ReconciliationAllocations.AddRange(postings.Select(value => new ReconciliationAllocation
            {
                OrganizationId = organizationId, BankAccountId = run.BankAccountId, RunId = run.Id,
                BankTransactionId = value.TransactionId, InvoiceId = value.InvoiceId!.Value, AmountMinor = value.AllocatedMinor,
                InvoiceBefore = value.InvoiceBefore!.Value, InvoiceAfter = value.InvoiceAfter!.Value
            }));
            db.AuditEvents.Add(new()
            {
                OrganizationId = organizationId, ActorId = actor, ResourceId = run.Id, Action = "reconciliation.completed",
                CorrelationId = run.CorrelationId, OccurredAt = run.CompletedAt
            });

            await InvestigationQueries.AddObservationsAsync(db, run, observations, ct);
            await db.SaveChangesAsync(ct);
            if (postings.Length > 0)
                await FinancialRevision.AdvanceAsync(db, organizationId, ct);
            await write.CommitAsync(ct);
            return Results.Created($"/api/v1/organizations/{organizationId}/reconciliation/runs/{run.Id}", Describe(run));
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return Results.Problem(title: "A financial write is in progress. Retry using the same request ID.",
                statusCode: 409, type: "urn:ledgerlens:financial-lock");
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Results.Problem(title: "A financial write conflicted. Retry using the same request ID.", statusCode: 409);
        }
    }

    private static Task<BankAccount?> AccountAsync(LedgerLensDbContext db, Guid organizationId, Guid accountId, CancellationToken ct) =>
        db.BankAccounts.AsNoTracking().SingleOrDefaultAsync(value => value.OrganizationId == organizationId
            && value.Id == accountId && value.Currency == TryMoney.Currency, ct);

    private static Task<ReconciliationRun?> FindRequestAsync(LedgerLensDbContext db, Guid organizationId, Guid requestId, CancellationToken ct) =>
        db.ReconciliationRuns.AsNoTracking().SingleOrDefaultAsync(value => value.OrganizationId == organizationId && value.RequestId == requestId, ct);

    private static IResult Retry(ReconciliationRun run, Guid actor, StartRequest request, DateOnly cutoff) =>
        run.ActorId == actor && run.BankAccountId == request.BankAccountId && run.Cutoff == cutoff
            ? Results.Ok(Describe(run))
            : Results.Problem(title: "This request ID is already in use.", statusCode: 409, type: "urn:ledgerlens:request-in-use");

    private static async Task<IResult> HistoryAsync(Guid organizationId, Guid? accountId, int? offset, int? limit,
        LedgerLensDbContext db, CancellationToken ct)
    {
        if (accountId is { } id && await AccountAsync(db, organizationId, id, ct) is null)
            return Results.NotFound();

        var runs = await db.ReconciliationRuns.AsNoTracking()
            .Where(value => value.OrganizationId == organizationId && (accountId == null || value.BankAccountId == accountId)
                && !db.MarketplaceCalculations.Any(scope => scope.RunId == value.Id))
            .OrderByDescending(value => value.CompletedAt).ThenBy(value => value.Id).Page(offset, limit).ToListAsync(ct);
        return Results.Ok(runs.Select(Describe));
    }

    private static async Task<IResult> DetailAsync(Guid organizationId, Guid runId, LedgerLensDbContext db, CancellationToken ct)
    {
        var stored = await EvidenceAsync(db, organizationId, runId, ct);
        if (stored is null)
            return Results.NotFound();

        return Results.Ok(new
        {
            Run = Describe(stored.Run),
            Snapshot = ReconciliationEvidence.Deserialize<ReconciliationSnapshot>(stored.Evidence.Snapshot),
            Outcome = ReconciliationEvidence.Deserialize<ReconciliationOutcome>(stored.Evidence.Outcome)
        });
    }

    private static async Task<IResult> ReproduceAsync(Guid organizationId, Guid runId, LedgerLensDbContext db, CancellationToken ct)
    {
        var stored = await EvidenceAsync(db, organizationId, runId, ct);
        if (stored is null)
            return Results.NotFound();
        var known = stored.Run.AlgorithmVersion switch
        {
            ExactReferenceEngine.Version => stored.Run.ConfigurationFingerprint == ReconciliationEvidence.ConfigurationFingerprint,
            ExactReferenceEngine.LegacyVersion => stored.Run.ConfigurationFingerprint == ReconciliationEvidence.LegacyConfigurationFingerprint,
            _ => false
        };
        if (!known)
            return Results.Problem(title: "This algorithm or configuration is unavailable.", statusCode: 409);
        if (ReconciliationEvidence.Digest(stored.Evidence.Snapshot) != stored.Run.InputFingerprint)
            return Results.Problem(title: "The stored snapshot fingerprint does not match.", statusCode: 409);

        var snapshot = ReconciliationEvidence.Deserialize<ReconciliationSnapshot>(stored.Evidence.Snapshot);
        var resultFingerprint = ReconciliationEvidence.Digest(ReconciliationEvidence.Serialize(ExactReferenceEngine.Run(snapshot)));
        return Results.Ok(new { resultFingerprint, MatchesStored = resultFingerprint == stored.Run.ResultFingerprint
            && ReconciliationEvidence.Digest(stored.Evidence.Outcome) == resultFingerprint });
    }

    private static Task<StoredEvidence?> EvidenceAsync(LedgerLensDbContext db, Guid organizationId, Guid runId, CancellationToken ct) =>
        (from run in db.ReconciliationRuns.AsNoTracking()
         join evidence in db.ReconciliationRunEvidence.AsNoTracking() on run.Id equals evidence.RunId
         where run.OrganizationId == organizationId && run.Id == runId && !db.MarketplaceCalculations.Any(scope => scope.RunId == run.Id)
         select new StoredEvidence(run, evidence)).SingleOrDefaultAsync(ct);

    private static object Describe(ReconciliationRun run) => new
    {
        run.Id, run.OrganizationId, run.BankAccountId, run.ActorId, run.RequestId, run.Cutoff, run.AlgorithmVersion,
        run.ConfigurationFingerprint, FinancialRevision = run.FinancialRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
        run.InputFingerprint, run.ResultFingerprint, run.StartedAt, run.CompletedAt, run.CorrelationId, run.Status, run.Allocations, run.Unresolved
    };

    private sealed record StoredEvidence(ReconciliationRun Run, ReconciliationRunEvidence Evidence);
}
