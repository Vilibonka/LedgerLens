using System.Data;
using System.Globalization;
using System.Numerics;
using System.Security.Claims;
using LedgerLens.Domain.Reconciliation;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Ingestion;
using LedgerLens.Infrastructure.Reporting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Api;

internal static class ReportingEndpoints
{
    private const int ExportLimit = 5_000;
    private static readonly string[] BookingParameters = ["from", "to", "bankAccountId"];
    private static readonly string[] ExportParameters = [.. BookingParameters, "marketplace", "status", "discrepancyType", "sort"];
    private static readonly string[] ReportParameters = [.. ExportParameters, "page", "pageSize"];
    private static readonly OrganizationRole[] Readers = [OrganizationRole.FinanceAnalyst, OrganizationRole.Reviewer, OrganizationRole.Auditor];
    private static readonly OrganizationRole[] Exporters = [OrganizationRole.Reviewer, OrganizationRole.Auditor];

    public static void MapReporting(this RouteGroupBuilder organization)
    {
        var reports = organization.MapGroup("/reporting").WithTags("Reporting").RequireRateLimiting("reporting");
        reports.AddEndpointFilter(async (invocation, next) =>
        {
            try { return await next(invocation); }
            catch (OverflowException)
            {
                return Results.Problem(title: "The reporting scope exceeds the supported numeric range.", statusCode: 422);
            }
        });
        reports.MapGet("/overview", OverviewAsync).RequireOrganization(Readers);
        reports.MapGet("/{kind}", ReportAsync).RequireOrganization(Readers);
        reports.MapPost("/{kind}/export", ExportAsync).RequireOrganization(Exporters);
    }

    private sealed class Filters
    {
        public DateOnly? From { get; init; }
        public DateOnly? To { get; init; }
        public Guid? BankAccountId { get; init; }
        public string? Marketplace { get; init; }
        public string? Status { get; init; }
        public string? DiscrepancyType { get; init; }
    }

    private static async Task<IResult> OverviewAsync(Guid organizationId, [AsParameters] Filters filter,
        LedgerLensDbContext db, TimeProvider clock, HttpContext context, CancellationToken ct)
    {
        if (!ValidDates(filter) || !ValidParameters(context, BookingParameters))
            return Invalid("Choose an inclusive booking date range and an optional bank account.");

        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await AccountExistsAsync(db, organizationId, filter.BankAccountId, ct))
            return Results.NotFound();
        var asOf = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(asOf.UtcDateTime);
        var invoices = await ReportingQueries.TotalsAsync(ReportingQueries.Invoices(db, organizationId), ct);
        var bank = ApplyDates(ReportingQueries.Bank(db, organizationId), filter)
            .Where(row => filter.BankAccountId == null || row.BankAccountId == filter.BankAccountId);
        var receipts = await ReportingQueries.TotalsAsync(bank, ct);
        var chartEnd = filter.To ?? today;
        var startMonth = chartEnd.AddDays(1 - chartEnd.Day);
        var monthLookback = Math.Min(11, (startMonth.Year - 1) * 12 + startMonth.Month - 1);
        var chartStart = startMonth.AddMonths(-monthLookback);
        var activity = await bank.Where(row => row.Date >= chartStart && row.Date <= chartEnd)
            .GroupBy(row => new { row.Date.Year, row.Date.Month })
            .OrderBy(group => group.Key.Year).ThenBy(group => group.Key.Month)
            .Select(group => new
            {
                group.Key.Year, group.Key.Month,
                ReceivedMinor = group.Sum(row => row.Original ?? 0),
                ReconciledMinor = group.Sum(row => row.Applied ?? 0)
            }).ToArrayAsync(ct);

        var oneWeekAgo = today.AddDays(-Math.Min(today.DayNumber, 7));
        var thirtyDaysAgo = today.AddDays(-Math.Min(today.DayNumber, 30));
        var sixtyDaysAgo = today.AddDays(-Math.Min(today.DayNumber, 60));
        var dueAging = await ReportingQueries.Invoices(db, organizationId).Where(row => row.Remaining > 0)
            .GroupBy(row => row.DueDate == null ? 4 : row.DueDate >= today ? 0 :
                row.DueDate >= thirtyDaysAgo ? 1 :
                row.DueDate >= sixtyDaysAgo ? 2 : 3)
            .Select(group => new { Bucket = group.Key, Count = group.LongCount(), Amount = group.Sum(row => row.Remaining ?? 0) })
            .ToDictionaryAsync(row => row.Bucket, ct);
        var cases = await ReportingQueries.Cases(db, organizationId)
            .GroupBy(row => row.Date >= oneWeekAgo ? 0 :
                row.Date >= thirtyDaysAgo ? 1 : 2)
            .Select(group => new { Bucket = group.Key, Count = group.LongCount() }).ToDictionaryAsync(row => row.Bucket, ct);

        var invoiceExposure = await ReportingQueries.OpenInvoiceExposureAsync(db, organizationId, ct);
        var settlementGaps = await ReportingQueries.Settlements(db, organizationId).GroupBy(_ => 1)
            .Select(group => new { Count = group.LongCount(), Compared = group.LongCount(row => row.Remaining != null),
                Gap = group.Sum(row => Math.Abs(row.Remaining ?? 0)) }).SingleOrDefaultAsync(ct);
        var imports = await ReportingQueries.CountTotalsAsync(ReportingQueries.Imports(db, organizationId), ct);
        await snapshot.CommitAsync(ct);

        return Results.Ok(new
        {
            AsOf = asOf, Currency = "TRY", ChartStart = chartStart, ChartEnd = chartEnd,
            InvoiceMinor = Minor(invoices.Original), OutstandingMinor = Minor(invoices.Remaining),
            EligibleBankMinor = Minor(receipts.Original), NetReconciledMinor = Minor(receipts.Applied),
            UnallocatedBankMinor = Minor(receipts.Remaining),
            ReconciliationRate = Rate(receipts.Applied, receipts.Original),
            Activity = activity.Select(row => new { Month = new DateOnly(row.Year, row.Month, 1),
                ReceivedMinor = Minor(row.ReceivedMinor), ReconciledMinor = Minor(row.ReconciledMinor) }),
            InvoiceAging = Enumerable.Range(0, 5).Select(bucket => new { Bucket = bucket,
                Count = dueAging.GetValueOrDefault(bucket)?.Count ?? 0, AmountMinor = Minor(dueAging.GetValueOrDefault(bucket)?.Amount ?? 0) }),
            DiscrepancyAging = Enumerable.Range(0, 3).Select(bucket => new { Bucket = bucket, Count = cases.GetValueOrDefault(bucket)?.Count ?? 0 }),
            OpenDiscrepancyCount = cases.Values.Sum(row => row.Count), OpenInvoiceExposureMinor = Minor(invoiceExposure),
            MarketplaceSettlementCount = settlementGaps?.Count ?? 0,
            ComparableSettlementCount = settlementGaps?.Compared ?? 0,
            MarketplaceGapMinor = settlementGaps?.Compared > 0 ? Minor(settlementGaps.Gap) : null,
            ImportBatches = imports.Count, UnavailableImportBatches = imports.UnknownCountRows,
            InsertedImportRows = imports.FirstCount, DuplicateImportRows = imports.SecondCount
        });
    }

    private static async Task<IResult> ReportAsync(Guid organizationId, string kind, [AsParameters] Filters filter,
        [FromQuery] int? page, [FromQuery] int? pageSize, [FromQuery] string? sort, LedgerLensDbContext db, HttpContext context, CancellationToken ct)
    {
        var number = page ?? 1;
        var size = pageSize ?? 25;
        if (!TryReport(kind, filter, out var report) || number < 1 || size is < 1 or > 100
            || (long)(number - 1) * size > int.MaxValue || sort is not (null or "newest" or "oldest")
            || !ValidParameters(context, ReportParameters))
            return Invalid("Choose supported report filters, sort order and page size.");

        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (!await AccountExistsAsync(db, organizationId, filter.BankAccountId, ct))
            return Results.NotFound();

        var rows = Rows(db, organizationId, report, filter);
        var totals = report switch
        {
            ReportKind.Runs or ReportKind.Imports => await ReportingQueries.CountTotalsAsync(rows, ct),
            ReportKind.OpenDiscrepancies => ReportTotals.Empty with { Count = await rows.LongCountAsync(ct) },
            _ => await ReportingQueries.TotalsAsync(rows, ct)
        };
        var pageRows = await Sorted(rows, sort).Skip((number - 1) * size).Take(size).ToArrayAsync(ct);
        await snapshot.CommitAsync(ct);

        return Results.Ok(new
        {
            Page = number, PageSize = size, TotalCount = totals.Count, totals.UnknownCountRows,
            Totals = new
            {
                Original = TotalAmount(totals.Original, totals.KnownOriginal, report),
                Applied = TotalAmount(totals.Applied, totals.KnownApplied, report),
                Remaining = TotalAmount(totals.Remaining, totals.KnownRemaining, report),
                totals.KnownOriginal, totals.KnownApplied, totals.KnownRemaining, totals.FirstCount, totals.SecondCount
            },
            Rows = pageRows.Select(row => new { row.Id, row.Date, row.DueDate, row.BankAccountId, row.EvidenceId, row.Reference,
                row.Scope, row.Status, Original = Minor(row.Original), Applied = Minor(row.Applied), Remaining = Minor(row.Remaining),
                row.FirstCount, row.SecondCount })
        });
    }

    private static async Task<IResult> ExportAsync(Guid organizationId, string kind, [AsParameters] Filters filter,
        [FromQuery] string? sort, LedgerLensDbContext db, HttpContext context, TimeProvider clock, CancellationToken ct)
    {
        if (!TryReport(kind, filter, out var report) || sort is not (null or "newest" or "oldest")
            || !ValidParameters(context, ExportParameters))
            return Invalid("Choose supported export filters and sort order.");

        var actor = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Membership changes must wait until the audited snapshot has been captured.
        var roles = await db.Database.SqlQuery<string>($"""
            SELECT "Role"::text AS "Value" FROM "Memberships"
            WHERE "OrganizationId" = {organizationId} AND "UserId" = {actor}
            FOR SHARE
            """).ToListAsync(ct);
        if (roles.Count == 0)
            return Results.NotFound();
        if (!Exporters.Contains(Enum.Parse<OrganizationRole>(roles[0])))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!await AccountExistsAsync(db, organizationId, filter.BankAccountId, ct))
            return Results.NotFound();

        var rows = await Sorted(Rows(db, organizationId, report, filter), sort).Take(ExportLimit + 1).ToArrayAsync(ct);
        if (rows.Length > ExportLimit)
            return Results.Problem(title: "Export exceeds 5,000 rows. Narrow the filters and try again.", statusCode: 422);

        var csv = ReportingCsv.Write(report, rows);
        var now = clock.GetUtcNow();
        db.AuditEvents.Add(new()
        {
            OrganizationId = organizationId, ActorId = actor, ResourceId = filter.BankAccountId,
            Action = $"report.exported.{report}", CorrelationId = context.TraceIdentifier, OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.File(csv, "text/csv; charset=utf-8", $"ledgerlens-{report.ToString().ToLowerInvariant()}-{now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.csv");
    }

    private static bool TryReport(string kind, Filters filter, out ReportKind report)
    {
        if (!Enum.TryParse(kind, true, out report) || !Enum.IsDefined(report) || !report.ToString().Equals(kind, StringComparison.OrdinalIgnoreCase)
            || !ValidDates(filter) || filter.BankAccountId != null && report is (ReportKind.Invoices or ReportKind.OutstandingInvoices or ReportKind.Imports)
            || filter.Marketplace != null && (report != ReportKind.Settlements || !MarketplaceCsvParser.IsKey(filter.Marketplace))
            || filter.DiscrepancyType != null && (report != ReportKind.OpenDiscrepancies ||
                !Enum.GetNames<DiscrepancyKind>().Contains(filter.DiscrepancyType)))
            return false;

        return filter.Status == null || report switch
        {
            ReportKind.Invoices => filter.Status is "Paid" or "Open" or "Partial",
            ReportKind.OutstandingInvoices => filter.Status is "Open" or "Partial",
            ReportKind.UnallocatedBank => filter.Status is "Unallocated" or "Partial",
            ReportKind.OpenDiscrepancies => filter.Status is "Open" or "EvidenceRequested",
            ReportKind.Settlements => filter.Status is "NotCalculated" or "Unresolved" or "Balanced" or "Underpaid" or "Overpaid",
            ReportKind.Imports => filter.Status is "Confirmed" or "StatisticsUnavailable",
            _ => false
        };
    }

    private static IQueryable<ReportRow> Rows(LedgerLensDbContext db, Guid organizationId, ReportKind report, Filters filter)
    {
        var rows = report switch
        {
            ReportKind.Invoices => ReportingQueries.Invoices(db, organizationId),
            ReportKind.OutstandingInvoices => ReportingQueries.Invoices(db, organizationId).Where(row => row.Remaining > 0),
            ReportKind.UnallocatedBank => ReportingQueries.Bank(db, organizationId).Where(row => row.Remaining > 0),
            ReportKind.OpenDiscrepancies => ReportingQueries.Cases(db, organizationId),
            ReportKind.Settlements => ReportingQueries.Settlements(db, organizationId, filter.Marketplace, filter.BankAccountId, filter.From, filter.To),
            ReportKind.Runs => ReportingQueries.Runs(db, organizationId),
            _ => ReportingQueries.Imports(db, organizationId)
        };
        if (report != ReportKind.Settlements)
        {
            rows = ApplyDates(rows, filter);
            if (filter.BankAccountId is { } account)
                rows = rows.Where(row => row.BankAccountId == account);
        }
        if (filter.Status is { } status)
            rows = rows.Where(row => row.Status == status);
        if (filter.DiscrepancyType is { } type)
            rows = rows.Where(row => row.Reference == type);
        return rows;
    }

    private static IQueryable<ReportRow> ApplyDates(IQueryable<ReportRow> rows, Filters filter) =>
        rows.Where(row => (filter.From == null || row.Date >= filter.From) && (filter.To == null || row.Date <= filter.To));

    private static IOrderedQueryable<ReportRow> Sorted(IQueryable<ReportRow> rows, string? sort) =>
        (sort == "oldest" ? rows.OrderBy(row => row.Date) : rows.OrderByDescending(row => row.Date)).ThenBy(row => row.Id);

    private static Task<bool> AccountExistsAsync(LedgerLensDbContext db, Guid organization, Guid? account, CancellationToken ct) =>
        account == null ? Task.FromResult(true) :
            db.BankAccounts.AnyAsync(row => row.OrganizationId == organization && row.Id == account, ct);

    private static string? Rate(decimal applied, decimal received)
    {
        if (received == 0)
            return null;
        var denominator = (BigInteger)received;
        var hundredths = BigInteger.DivRem((BigInteger)applied * 10_000, denominator, out var remainder);
        var midpoint = (remainder * 2).CompareTo(denominator);
        if (midpoint > 0 || midpoint == 0 && !hundredths.IsEven)
            hundredths++;
        return ((decimal)hundredths / 100).ToString("0.00", CultureInfo.InvariantCulture);
    }

    private static string? Minor(decimal? amount) => amount?.ToString("0", CultureInfo.InvariantCulture);

    private static string? TotalAmount(decimal amount, long known, ReportKind report) =>
        known == 0 || report == ReportKind.OpenDiscrepancies ? null : Minor(amount);

    private static bool ValidParameters(HttpContext context, string[] names) =>
        context.Request.Query.All(pair => pair.Value.Count == 1 && names.Contains(pair.Key, StringComparer.OrdinalIgnoreCase));

    private static bool ValidDates(Filters filters) =>
        !(filters.From > filters.To) && filters.From != DateOnly.MinValue && filters.From != DateOnly.MaxValue
        && filters.To != DateOnly.MinValue && filters.To != DateOnly.MaxValue;

    private static IResult Invalid(string title) => Results.Problem(title: title, statusCode: 400);
}
