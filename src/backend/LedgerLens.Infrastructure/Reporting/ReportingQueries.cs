using LedgerLens.Domain;
using LedgerLens.Domain.Reconciliation;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Reporting;

public enum ReportKind { Invoices, OutstandingInvoices, UnallocatedBank, OpenDiscrepancies, Settlements, Runs, Imports }

public sealed class ReportRow
{
    public Guid Id { get; init; }
    public DateOnly Date { get; init; }
    public DateOnly? DueDate { get; init; }
    public Guid? BankAccountId { get; init; }
    public Guid? EvidenceId { get; init; }
    public string Reference { get; init; } = "";
    public string? Scope { get; init; }
    public string Status { get; init; } = "";
    public decimal? Original { get; init; }
    public decimal? Applied { get; init; }
    public decimal? Remaining { get; init; }
    public int? FirstCount { get; init; }
    public int? SecondCount { get; init; }
}

public sealed record ReportTotals(long Count, decimal Original, decimal Applied, decimal Remaining,
    long KnownOriginal, long KnownApplied, long KnownRemaining, long FirstCount = 0, long SecondCount = 0, long UnknownCountRows = 0)
{
    public static readonly ReportTotals Empty = new(0, 0, 0, 0, 0, 0, 0);
}

public static class ReportingQueries
{
    public static IQueryable<ReportRow> Invoices(LedgerLensDbContext db, Guid organization) =>
        from row in db.Invoices.AsNoTracking()
        join balance in db.InvoiceBalances.AsNoTracking()
            on new { row.OrganizationId, InvoiceId = row.Id, row.Currency }
            equals new { balance.OrganizationId, balance.InvoiceId, balance.Currency } into balances
        from balance in balances.DefaultIfEmpty()
        where row.OrganizationId == organization && row.Currency == TryMoney.Currency
        let remaining = balance == null ? row.PayableMinor : balance.RemainingMinor
        select new ReportRow
        {
            Id = row.Id, Date = row.IssueDate, DueDate = row.DueDate, EvidenceId = row.ImportBatchId,
            Reference = row.InvoiceNumber, Scope = row.IssuerKey,
            Status = remaining == 0 ? "Paid" : remaining == row.PayableMinor ? "Open" : "Partial",
            Original = row.PayableMinor, Applied = row.PayableMinor - remaining, Remaining = remaining
        };

    // Both reconciliation workflows update this shared payment projection. The balance already
    // includes compensating reversals. A source credit without a projection is fully available.
    public static IQueryable<ReportRow> Bank(LedgerLensDbContext db, Guid organization) =>
        from row in db.BankTransactions.AsNoTracking()
        join account in db.BankAccounts.AsNoTracking()
            on new { row.OrganizationId, Id = row.BankAccountId, row.Currency, row.Source }
            equals new { account.OrganizationId, account.Id, account.Currency, account.Source }
        join balance in db.PaymentBalances.AsNoTracking()
            on new { row.OrganizationId, BankTransactionId = row.Id, row.BankAccountId, row.Currency }
            equals new { balance.OrganizationId, balance.BankTransactionId, balance.BankAccountId, balance.Currency } into balances
        from balance in balances.DefaultIfEmpty()
        where row.OrganizationId == organization && row.Currency == TryMoney.Currency && row.AmountMinor > 0
        let remaining = balance == null ? row.AmountMinor : balance.RemainingMinor
        select new ReportRow
        {
            Id = row.Id, Date = row.BookingDate, BankAccountId = row.BankAccountId, EvidenceId = row.ImportBatchId,
            Reference = row.ExternalKey, Scope = row.Reference,
            Status = remaining == 0 ? "Allocated" : remaining == row.AmountMinor ? "Unallocated" : "Partial",
            Original = row.AmountMinor, Applied = row.AmountMinor - remaining, Remaining = remaining
        };

    public static IQueryable<ReportRow> Cases(LedgerLensDbContext db, Guid organization) => db.Database.SqlQuery<ReportRow>($"""
        SELECT c."Id", (c."OpenedAt" AT TIME ZONE 'UTC')::date AS "Date", NULL::date AS "DueDate",
            c."BankAccountId", c."LatestRunId" AS "EvidenceId", c."Kind" AS "Reference",
            NULL::text AS "Scope", c."Status",
            (o."Evidence"::jsonb ->> 'expectedMinor')::numeric AS "Original",
            (o."Evidence"::jsonb ->> 'actualMinor')::numeric AS "Applied",
            (o."Evidence"::jsonb ->> 'differenceMinor')::numeric AS "Remaining",
            NULL::integer AS "FirstCount", NULL::integer AS "SecondCount"
        FROM "InvestigationCases" c
        LEFT JOIN "InvestigationObservations" o ON o."OrganizationId" = c."OrganizationId"
            AND o."BankAccountId" = c."BankAccountId" AND o."CaseId" = c."Id" AND o."RunId" = c."LatestRunId"
        WHERE c."OrganizationId" = {organization} AND c."Status" <> {nameof(InvestigationStatus.Resolved)}
        """);

    public static Task<decimal> OpenInvoiceExposureAsync(LedgerLensDbContext db, Guid organization, CancellationToken ct) =>
        db.Database.SqlQuery<decimal>($"""
            WITH affected AS (
                SELECT DISTINCT (o."Evidence"::jsonb ->> 'invoiceId')::uuid AS invoice_id
                FROM "InvestigationCases" c
                JOIN "InvestigationObservations" o ON o."OrganizationId" = c."OrganizationId"
                    AND o."BankAccountId" = c."BankAccountId" AND o."CaseId" = c."Id" AND o."RunId" = c."LatestRunId"
                WHERE c."OrganizationId" = {organization} AND c."Status" <> {nameof(InvestigationStatus.Resolved)}
            )
            SELECT COALESCE(sum(COALESCE(b."RemainingMinor", i."PayableMinor")), 0) AS "Value"
            FROM affected
            JOIN "Invoices" i ON i."Id" = affected.invoice_id AND i."OrganizationId" = {organization}
                AND i."Currency" = {TryMoney.Currency}
            LEFT JOIN "InvoiceBalances" b ON b."OrganizationId" = i."OrganizationId" AND b."InvoiceId" = i."Id"
                AND b."Currency" = i."Currency"
            """).SingleAsync(ct);

    // The settlement source is the reporting identity. A saved live run can provide the comparison.
    // Its numbers are captured evidence and are never substituted for the source amount.
    public static IQueryable<ReportRow> Settlements(LedgerLensDbContext db, Guid organization, string? marketplace = null,
        Guid? bank = null, DateOnly? from = null, DateOnly? to = null) => db.Database.SqlQuery<ReportRow>($"""
        SELECT s."Id", s."EventDate" AS "Date", NULL::date AS "DueDate", s."BankAccountId",
            comparison."Id" AS "EvidenceId", s."Key" AS "Reference", s."Marketplace" || ' / ' || s."Merchant" AS "Scope",
            COALESCE(comparison.outcome ->> 'status', 'NotCalculated') AS "Status",
            s."AmountMinor"::numeric AS "Original",
            (comparison.outcome ->> 'expectedMinor')::numeric AS "Applied",
            (comparison.outcome ->> 'differenceMinor')::numeric AS "Remaining",
            NULL::integer AS "FirstCount", NULL::integer AS "SecondCount"
        FROM "MarketplaceRecords" s
        LEFT JOIN LATERAL (
            SELECT r."Id", e."Outcome"::jsonb AS outcome
            FROM "MarketplaceCalculations" m
            JOIN "ReconciliationRuns" r ON r."Id" = m."RunId" AND r."OrganizationId" = m."OrganizationId"
                AND r."BankAccountId" = m."BankAccountId"
            JOIN "ReconciliationRunEvidence" e ON e."RunId" = r."Id"
            WHERE m."OrganizationId" = s."OrganizationId" AND m."BankAccountId" = s."BankAccountId"
                AND m."Marketplace" = s."Marketplace" AND m."Merchant" = s."Merchant" AND m."SettlementKey" = s."Key"
                AND r."Cutoff" >= s."EventDate"
                AND e."Snapshot"::jsonb ->> 'historicalRecordedCutoff' = 'false'
                AND (e."Snapshot"::jsonb -> 'report' -> 'source' ->> 'id')::uuid = s."Id"
            ORDER BY r."CompletedAt" DESC, r."Id" DESC LIMIT 1
        ) comparison ON true
        WHERE s."OrganizationId" = {organization} AND s."Kind" = {nameof(Marketplace.MarketplaceRecordKind.Settlement)}
            AND s."Currency" = {TryMoney.Currency}
            AND ({marketplace}::text IS NULL OR s."Marketplace" = {marketplace})
            AND ({bank}::uuid IS NULL OR s."BankAccountId" = {bank})
            AND ({from}::date IS NULL OR s."EventDate" >= {from})
            AND ({to}::date IS NULL OR s."EventDate" <= {to})
        """);

    public static IQueryable<ReportRow> Runs(LedgerLensDbContext db, Guid organization) =>
        db.ReconciliationRuns.AsNoTracking().Where(row => row.OrganizationId == organization)
        .Select(row => new ReportRow
        {
            Id = row.Id, Date = DateOnly.FromDateTime(row.CompletedAt.UtcDateTime), DueDate = row.Cutoff, BankAccountId = row.BankAccountId,
            Reference = row.AlgorithmVersion, Status = row.Status, FirstCount = row.Allocations, SecondCount = row.Unresolved
        });

    public static IQueryable<ReportRow> Imports(LedgerLensDbContext db, Guid organization) =>
        from batch in db.ImportBatches.AsNoTracking()
        join imported in db.ImportedFiles.AsNoTracking() on batch.Id equals imported.ImportBatchId into files
        from file in files.DefaultIfEmpty()
        where batch.OrganizationId == organization
        select new ReportRow
        {
            Id = batch.Id, Date = DateOnly.FromDateTime(batch.RecordedAt.UtcDateTime), Reference = batch.Source,
            Scope = batch.ParserVersion, Status = file == null ? "StatisticsUnavailable" : "Confirmed",
            FirstCount = file == null ? null : file.Inserted, SecondCount = file == null ? null : file.Duplicates
        };

    public static async Task<ReportTotals> TotalsAsync(IQueryable<ReportRow> rows, CancellationToken ct) =>
        await rows.GroupBy(_ => 1).Select(group => new ReportTotals(group.LongCount(),
            group.Sum(row => row.Original ?? 0), group.Sum(row => row.Applied ?? 0), group.Sum(row => row.Remaining ?? 0),
            group.LongCount(row => row.Original != null), group.LongCount(row => row.Applied != null),
            group.LongCount(row => row.Remaining != null), 0, 0, 0)
        ).SingleOrDefaultAsync(ct) ?? ReportTotals.Empty;

    public static async Task<ReportTotals> CountTotalsAsync(IQueryable<ReportRow> rows, CancellationToken ct) =>
        await rows.GroupBy(_ => 1).Select(group => new ReportTotals(group.LongCount(), 0, 0, 0, 0, 0, 0,
            group.Sum(row => (long)(row.FirstCount ?? 0)), group.Sum(row => (long)(row.SecondCount ?? 0)),
            group.LongCount(row => row.FirstCount == null))
        ).SingleOrDefaultAsync(ct) ?? ReportTotals.Empty;
}
