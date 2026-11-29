using System.Globalization;
using LedgerLens.Domain.Marketplace;
using LedgerLens.Infrastructure.Marketplace;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Ingestion;

internal static class MarketplaceImportAnalysis
{
    public static async Task AnalyzeAsync(LedgerLensDbContext db, ImportAnalysis analysis, IReadOnlyList<MarketplaceRow> rows,
        Guid organizationId, CancellationToken ct)
    {
        if (analysis.ExistingBatchId.HasValue)
        {
            analysis.Rows.AddRange(rows.Select(row => Result(row, ImportRowStatus.DuplicateFile)));
            return;
        }

        var identities = rows.Select(row => row.Identity).Concat(rows.Where(row => row.OrderKey is not null)
            .Select(row => row.Identity with { Kind = MarketplaceRecordKind.Order, Key = row.OrderKey! }))
            .Concat(rows.Where(row => row.SettlementKey is not null)
                .Select(row => row.Identity with { Kind = MarketplaceRecordKind.Settlement, Key = row.SettlementKey! }))
            .Distinct().ToArray();
        var marketplaces = identities.Select(value => value.Marketplace).ToArray();
        var merchants = identities.Select(value => value.Merchant).ToArray();
        var kinds = identities.Select(value => value.Kind.ToString()).ToArray();
        var keys = identities.Select(value => value.Key).ToArray();

        var stored = await db.MarketplaceRecords.FromSqlInterpolated($"""
            SELECT record.* FROM "MarketplaceRecords" AS record
            JOIN unnest({marketplaces}::text[], {merchants}::text[], {kinds}::text[], {keys}::text[]) AS wanted(market, merchant, kind, key)
              ON (record."Marketplace", record."Merchant", record."Kind", record."Key") = (wanted.market, wanted.merchant, wanted.kind, wanted.key)
            WHERE record."OrganizationId" = {organizationId}
            """).AsNoTracking().ToDictionaryAsync(value => value.Identity, ct);
        var accounts = rows.Where(row => row.BankAccount is not null).Select(row => (row.BankSource!, row.BankAccount!)).Distinct().ToArray();
        var bankSources = accounts.Select(value => value.Item1).ToArray();
        var bankKeys = accounts.Select(value => value.Item2).ToArray();
        var registered = await db.BankAccounts.FromSqlInterpolated($"""
            SELECT account.* FROM "BankAccounts" AS account
            JOIN unnest({bankSources}::text[], {bankKeys}::text[]) AS wanted(source, key)
              ON (account."Source", account."ExternalKey") = (wanted.source, wanted.key)
            WHERE account."OrganizationId" = {organizationId} AND account."Currency" = 'TRY'
            """).AsNoTracking().ToDictionaryAsync(value => (value.Source, value.ExternalKey), value => value.Id, ct);

        var settlementIds = identities.Where(value => value.Kind == MarketplaceRecordKind.Settlement).ToArray();
        var settlementMarkets = settlementIds.Select(value => value.Marketplace).ToArray();
        var settlementMerchants = settlementIds.Select(value => value.Merchant).ToArray();
        var settlementKeys = settlementIds.Select(value => value.Key).ToArray();
        var lastRecordedEvents = await db.Database.SqlQuery<SettlementEvent>($"""
            SELECT record."Marketplace", record."Merchant", record."SettlementKey", max(record."EventDate") AS "LastDate"
            FROM "MarketplaceRecords" AS record
            JOIN unnest({settlementMarkets}::text[], {settlementMerchants}::text[], {settlementKeys}::text[]) AS wanted(market, merchant, key)
              ON (record."Marketplace", record."Merchant", record."SettlementKey") = (wanted.market, wanted.merchant, wanted.key)
            WHERE record."OrganizationId" = {organizationId}
            GROUP BY record."Marketplace", record."Merchant", record."SettlementKey"
            """).ToDictionaryAsync(value => new MarketplaceIdentity(value.Marketplace, value.Merchant, MarketplaceRecordKind.Settlement,
                value.SettlementKey), value => value.LastDate, ct);

        var source = rows.ToLookup(row => row.Identity);
        var linkedOrders = rows.Where(row => row.OrderKey is not null).Select(row =>
            row.Identity with { Kind = MarketplaceRecordKind.Order, Key = row.OrderKey! }).Distinct().ToArray();
        var refundMarkets = linkedOrders.Select(value => value.Marketplace).ToArray();
        var refundMerchants = linkedOrders.Select(value => value.Merchant).ToArray();
        var refundOrders = linkedOrders.Select(value => value.Key).ToArray();
        var refunded = await db.Database.SqlQuery<RefundTotal>($"""
            SELECT record."Marketplace", record."Merchant", record."OrderKey", sum(record."AmountMinor") AS "Total"
            FROM "MarketplaceRecords" AS record
            JOIN unnest({refundMarkets}::text[], {refundMerchants}::text[], {refundOrders}::text[]) AS wanted(market, merchant, key)
              ON (record."Marketplace", record."Merchant", record."OrderKey") = (wanted.market, wanted.merchant, wanted.key)
            WHERE record."OrganizationId" = {organizationId} AND record."Kind" = 'Refund'
            GROUP BY record."Marketplace", record."Merchant", record."OrderKey"
            """).ToDictionaryAsync(value => new MarketplaceIdentity(value.Marketplace, value.Merchant, MarketplaceRecordKind.Order, value.OrderKey),
                value => value.Total, ct);

        var seen = new Dictionary<MarketplaceIdentity, MarketplaceRow>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            Guid? accountId = null;
            if (row.BankAccount is not null)
            {
                if (!registered.TryGetValue((row.BankSource!, row.BankAccount), out var account))
                {
                    analysis.Rows.Add(Result(row, ImportRowStatus.Rejected, "account", "The registered bank account is unavailable."));
                    continue;
                }
                accountId = account;
            }

            if (seen.TryGetValue(row.Identity, out var previous))
            {
                analysis.Rows.Add(Same(previous, row) ? Result(row, ImportRowStatus.DuplicateRecord) : Conflict(row));
                continue;
            }
            seen.Add(row.Identity, row);
            if (stored.TryGetValue(row.Identity, out var existing))
            {
                if (Same(existing, row, accountId))
                    analysis.Rows.Add(Result(row, ImportRowStatus.DuplicateRecord));
                else
                {
                    analysis.Rows.Add(Conflict(row));
                    analysis.MarketplaceConflicts.Add(existing.Id);
                }
                continue;
            }
            if (row.Identity.Kind == MarketplaceRecordKind.Settlement
                && lastRecordedEvents.GetValueOrDefault(row.Identity) > row.EventDate)
            {
                analysis.Rows.Add(Result(row, ImportRowStatus.Rejected, "settlement_date", "A settlement cannot precede a retained order or refund."));
                continue;
            }
            if (row.OrderKey is { } orderKey)
            {
                var orderIdentity = row.Identity with { Kind = MarketplaceRecordKind.Order, Key = orderKey };
                var sale = Values(orderIdentity);
                if (sale is null || sale.Value.Date > row.EventDate)
                {
                    analysis.Rows.Add(Result(row, ImportRowStatus.Rejected, "refund_order", "A refund requires an original order in its scope on or before the refund date."));
                    continue;
                }
                var total = refunded.GetValueOrDefault(orderIdentity) + row.AmountMinor;
                if (total > sale.Value.Minor)
                {
                    analysis.Rows.Add(Result(row, ImportRowStatus.Rejected, "refund_capacity", "Total refunds exceed the original order gross."));
                    continue;
                }
                refunded[orderIdentity] = total;
            }
            if (row.SettlementKey is { } settlementKey)
            {
                var settlement = Values(row.Identity with { Kind = MarketplaceRecordKind.Settlement, Key = settlementKey });
                if (settlement is { } target && target.Date < row.EventDate)
                {
                    analysis.Rows.Add(Result(row, ImportRowStatus.Rejected, "settlement_date", "A settlement cannot precede an assigned order or refund."));
                    continue;
                }
            }

            analysis.Rows.Add(Result(row, ImportRowStatus.Accepted));
            analysis.MarketplaceToInsert.Add((row, accountId));
        }

        (DateOnly Date, long Minor)? Values(MarketplaceIdentity identity) => stored.TryGetValue(identity, out var record)
            ? (record.EventDate, record.AmountMinor)
            : source[identity].FirstOrDefault() is { } candidate ? (candidate.EventDate, candidate.AmountMinor) : null;
    }

    private sealed record SettlementEvent(string Marketplace, string Merchant, string SettlementKey, DateOnly LastDate);
    private sealed record RefundTotal(string Marketplace, string Merchant, string OrderKey, decimal Total);

    private static bool Same(MarketplaceRow left, MarketplaceRow right) =>
        left with { Row = right.Row, Originals = right.Originals } == right;

    private static bool Same(MarketplaceRecord stored, MarketplaceRow row, Guid? account) =>
        stored.OrderKey == row.OrderKey && stored.SettlementKey == row.SettlementKey && stored.EventDate == row.EventDate
        && stored.BookingDate == row.BookingDate && stored.AmountMinor == row.AmountMinor && stored.RefundMode == row.Mode
        && stored.BankAccountId == account && stored.SourceReference == row.Reference
        && (row.Reported is not { } report || (stored.GrossMinor, stored.CommissionMinor, stored.ProcessingMinor,
            stored.FixedMinor, stored.RefundMinor, stored.OtherMinor)
            == (report.Gross, report.Commission, report.Processing, report.Fixed, report.Refund, report.Other));

    private static ImportRowResult Conflict(MarketplaceRow row) =>
        Result(row, ImportRowStatus.Conflict, "identity_conflict", "This scoped identity already exists with different data.");

    private static ImportRowResult Result(MarketplaceRow row, ImportRowStatus status, string? code = null, string? message = null) =>
        new(row.Row, status, row.Identity.Key, row.AmountMinor.ToString(CultureInfo.InvariantCulture), code, message);
}
