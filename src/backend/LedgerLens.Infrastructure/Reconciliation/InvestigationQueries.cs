using LedgerLens.Domain.Reconciliation;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Reconciliation;

public static class InvestigationQueries
{
    public static Task<InvestigationObservation?> ObservationAsync(LedgerLensDbContext db, InvestigationCase investigation,
        Guid runId, CancellationToken ct) => db.InvestigationObservations.AsNoTracking().SingleOrDefaultAsync(value =>
        value.OrganizationId == investigation.OrganizationId && value.BankAccountId == investigation.BankAccountId
        && value.CaseId == investigation.Id && value.RunId == runId, ct);

    public static async Task AddObservationsAsync(LedgerLensDbContext db, ReconciliationRun run, Discrepancy[] observations,
        CancellationToken ct)
    {
        var keys = observations.Select(value => value.ConditionKey).Distinct().ToArray();
        var cases = await db.InvestigationCases.Where(value => value.OrganizationId == run.OrganizationId
                && value.BankAccountId == run.BankAccountId && keys.Contains(value.ConditionKey))
            .ToDictionaryAsync(value => (value.Kind, value.ConditionKey), ct);

        foreach (var evidence in observations)
        {
            if (!cases.TryGetValue((evidence.Kind, evidence.ConditionKey), out var investigation))
            {
                investigation = new InvestigationCase
                {
                    OrganizationId = run.OrganizationId, BankAccountId = run.BankAccountId, Kind = evidence.Kind,
                    ConditionKey = evidence.ConditionKey, OpenedAt = run.CompletedAt, ObservedAt = run.CompletedAt,
                    LatestRunId = run.Id
                };
                db.InvestigationCases.Add(investigation);
            }
            else
            {
                investigation.Version = checked(investigation.Version + 1);
                investigation.LatestRunId = run.Id;
                if (investigation.ObservedAt < run.CompletedAt)
                    investigation.ObservedAt = run.CompletedAt;
            }

            investigation.HasCandidates = evidence.Candidates.Length > 0 || evidence.SubsetSearch?.Combinations.Length > 0;
            var version = run.AlgorithmVersion == LedgerLens.Domain.Marketplace.SettlementEngine.Version
                ? run.AlgorithmVersion : evidence.SubsetSearch is null ? InvestigationEngine.Version : SubsetMatching.Version;
            db.InvestigationObservations.Add(new()
            {
                OrganizationId = run.OrganizationId, BankAccountId = run.BankAccountId, CaseId = investigation.Id,
                RunId = run.Id, ObservedAt = run.CompletedAt,
                AlgorithmVersion = version, Evidence = ReconciliationEvidence.Serialize(evidence)
            });
        }
    }
}
