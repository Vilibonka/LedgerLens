using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Marketplace;

public sealed record HistoricalLedgerBalance(Guid Id, bool IsInvoice, decimal UsedMinor, int LedgerEntries);
public sealed record HistoricalBalanceRow(Guid Id, string Key, DateOnly EventDate, string OriginalMinor, string RemainingMinor);

public static class HistoricalBalances
{
    // Allocation effectiveness requires both original business events. Reversals inherit that
    // business date and have their own recorded timestamp. IDs are selected by the scoped caller.
    public static Task<Dictionary<(Guid Id, bool IsInvoice), HistoricalLedgerBalance>> UsedAsync(LedgerLensDbContext db, Guid organization,
        Guid[] invoices, Guid[] payments, DateOnly business, DateTimeOffset recorded, CancellationToken ct) =>
        db.Database.SqlQuery<HistoricalLedgerBalance>($"""
            WITH posted AS (
                SELECT allocation."Id", allocation."InvoiceId", allocation."BankTransactionId", allocation."AmountMinor"
                FROM "ReconciliationAllocations" AS allocation
                JOIN "Invoices" AS invoice ON invoice."Id" = allocation."InvoiceId" AND invoice."OrganizationId" = allocation."OrganizationId"
                JOIN "BankTransactions" AS bank ON bank."Id" = allocation."BankTransactionId" AND bank."OrganizationId" = allocation."OrganizationId"
                JOIN "ImportBatches" AS ib ON ib."Id" = invoice."ImportBatchId"
                JOIN "ImportBatches" AS bb ON bb."Id" = bank."ImportBatchId"
                JOIN "ReconciliationRuns" AS run ON run."Id" = allocation."RunId"
                LEFT JOIN "InvestigationDecisions" AS decision ON decision."Id" = allocation."ReviewDecisionId"
                WHERE allocation."OrganizationId" = {organization}
                  AND (allocation."InvoiceId" = ANY({invoices}) OR allocation."BankTransactionId" = ANY({payments}))
                  AND invoice."IssueDate" <= {business} AND bank."BookingDate" <= {business}
                  AND ib."RecordedAt" <= {recorded} AND bb."RecordedAt" <= {recorded}
                  AND COALESCE(decision."DecidedAt", run."CompletedAt") <= {recorded}
            ), adjusted AS (
                SELECT posted.*, posted."AmountMinor" - COALESCE((
                    SELECT sum(reversal."AmountMinor")
                    FROM "AllocationReversals" AS reversal
                    JOIN "InvestigationDecisions" AS decision ON decision."Id" = reversal."ReviewDecisionId"
                    WHERE reversal."OrganizationId" = {organization} AND reversal."AllocationId" = posted."Id"
                      AND decision."DecidedAt" <= {recorded}
                ), 0) AS net
                FROM posted
            ), entries AS (
                SELECT "InvoiceId" AS id, true AS is_invoice, net FROM adjusted WHERE "InvoiceId" = ANY({invoices})
                UNION ALL SELECT "BankTransactionId", false, net FROM adjusted WHERE "BankTransactionId" = ANY({payments})
                UNION ALL
                SELECT decision."BankTransactionId", false, decision."AmountMinor"::numeric
                FROM "MarketplaceBankDecisions" AS decision
                JOIN "BankTransactions" AS bank ON bank."Id" = decision."BankTransactionId" AND bank."OrganizationId" = decision."OrganizationId"
                JOIN "MarketplaceRecords" AS source ON source."Id" = decision."RecordId" AND source."OrganizationId" = decision."OrganizationId"
                JOIN "ImportBatches" AS market ON market."Id" = source."ImportBatchId"
                JOIN "ImportBatches" AS statement ON statement."Id" = bank."ImportBatchId"
                WHERE decision."OrganizationId" = {organization} AND decision."BankTransactionId" = ANY({payments})
                  AND decision."Action" = 'Deposit' AND decision."DecidedAt" <= {recorded} AND bank."BookingDate" <= {business}
                  AND source."EventDate" <= {business} AND market."RecordedAt" <= {recorded} AND statement."RecordedAt" <= {recorded}
            )
            SELECT id AS "Id", is_invoice AS "IsInvoice", sum(net) AS "UsedMinor", count(*)::int AS "LedgerEntries"
            FROM entries GROUP BY id, is_invoice
            """).ToDictionaryAsync(value => (value.Id, value.IsInvoice), ct);
}
