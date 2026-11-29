using LedgerLens.Domain;
using LedgerLens.Domain.Marketplace;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Marketplace;

public static class MarketplaceQueries
{
    public static IQueryable<MarketplaceRecord> Records(LedgerLensDbContext db, Guid organizationId, string marketplace, string merchant) =>
        db.MarketplaceRecords.AsNoTracking().Where(value => value.OrganizationId == organizationId
            && value.Marketplace == marketplace && value.Merchant == merchant);

    public static string Reference(string prefix, string marketplace, string merchant, string key) => $"{prefix}/{marketplace}/{merchant}/{key}";

    public static async Task<SelectedRule[]?> SelectRulesAsync(LedgerLensDbContext db, Guid organizationId, string marketplace,
        DateOnly business, DateTimeOffset known, CancellationToken ct)
    {
        var publications = await (from draft in db.FinancialRuleDrafts.AsNoTracking()
            join publication in db.FinancialRulePublications.AsNoTracking() on draft.Id equals publication.DraftId
            where draft.OrganizationId == organizationId && draft.Marketplace == marketplace
                && publication.PublishedAt <= known
            select new { Draft = draft, Publication = publication }).Take(SettlementEngine.ScopeLimit + 1).ToArrayAsync(ct);
        if (publications.Length > SettlementEngine.ScopeLimit)
            return null;

        var successors = publications.Where(value => value.Draft.SupersedesId.HasValue)
            .ToDictionary(value => value.Draft.SupersedesId!.Value, value => value.Draft.Start);
        return publications
            .Where(value => value.Draft.Start <= business
                && (!successors.TryGetValue(value.Draft.Id, out var until) || until != value.Draft.Start))
            .OrderBy(value => value.Draft.Kind).ThenBy(value => value.Draft.Start)
            .Select(value => new SelectedRule(value.Draft.Id, value.Draft.Terms,
                successors.TryGetValue(value.Draft.Id, out var end) ? end : value.Draft.End,
                value.Publication.PublishedAt, value.Publication.PublishedBy)).ToArray();
    }

    public static async Task<SettlementInput?> CaptureAsync(LedgerLensDbContext db, BankAccount account, string marketplace, string merchant,
        string settlement, DateOnly business, DateTimeOffset known, CancellationToken ct)
    {
        var organization = account.OrganizationId;
        var records = await (from record in Records(db, organization, marketplace, merchant)
            join batch in db.ImportBatches.AsNoTracking() on record.ImportBatchId equals batch.Id
            where (record.SettlementKey == settlement || (record.Kind == MarketplaceRecordKind.Settlement && record.Key == settlement))
                && record.EventDate <= business && batch.RecordedAt <= known
            select new { Record = record, Batch = batch }).Take(SettlementEngine.ScopeLimit + 1).ToArrayAsync(ct);
        if (records.Length > SettlementEngine.ScopeLimit)
            return null;

        var rules = await SelectRulesAsync(db, organization, marketplace, business, known, ct);
        if (rules is null)
            return null;

        var orderKeys = records.Where(value => value.Record.Kind == MarketplaceRecordKind.Order)
            .Select(value => value.Record.Key).ToArray();
        var refundedTotals = await (from refund in Records(db, organization, marketplace, merchant)
            join batch in db.ImportBatches.AsNoTracking() on refund.ImportBatchId equals batch.Id
            where refund.Kind == MarketplaceRecordKind.Refund && orderKeys.Contains(refund.OrderKey!)
                && refund.EventDate <= business && batch.RecordedAt <= known
            group refund by refund.OrderKey into byOrder
            select new { OrderKey = byOrder.Key!, Total = byOrder.Sum(refund => refund.AmountMinor) })
            .ToDictionaryAsync(value => value.OrderKey, value => value.Total, ct);
        var cash = await (from refund in Records(db, organization, marketplace, merchant)
            join batch in db.ImportBatches.AsNoTracking() on refund.ImportBatchId equals batch.Id
            where refund.RefundMode == RefundMode.Cash && orderKeys.Contains(refund.OrderKey!)
                && refund.EventDate <= business && batch.RecordedAt <= known
            select new { Record = refund, Batch = batch }).Take(SettlementEngine.ScopeLimit + 1).ToArrayAsync(ct);
        if (cash.Length + records.Length > SettlementEngine.ScopeLimit)
            return null;

        var depositReference = Reference("MKT", marketplace, merchant, settlement);
        var deposits = await (from bank in db.BankTransactions.AsNoTracking()
            join batch in db.ImportBatches.AsNoTracking() on bank.ImportBatchId equals batch.Id
            where bank.OrganizationId == organization && bank.BankAccountId == account.Id && bank.Source == account.Source
                && bank.Currency == account.Currency && bank.Reference == depositReference
                && bank.BookingDate <= business && batch.RecordedAt <= known
            select new { Bank = bank, Batch = batch }).Take(SettlementEngine.ScopeLimit + 1).ToArrayAsync(ct);
        if (deposits.Length > SettlementEngine.ScopeLimit)
            return null;
        var ids = deposits.Select(value => value.Bank.Id).ToArray();
        var balances = await HistoricalBalances.UsedAsync(db, organization, [], ids, business, known, ct);
        var settled = await db.MarketplaceBankDecisions.AsNoTracking().Where(value => value.OrganizationId == organization
            && value.Action == MarketplaceBankAction.Deposit && ids.Contains(value.BankTransactionId) && value.DecidedAt <= known)
            .Select(value => value.BankTransactionId).ToArrayAsync(ct);
        var cashIds = cash.Select(value => value.Record.Id).ToArray();
        var confirmedCash = await (from decision in db.MarketplaceBankDecisions.AsNoTracking()
            join bank in db.BankTransactions.AsNoTracking() on decision.BankTransactionId equals bank.Id
            join batch in db.ImportBatches.AsNoTracking() on bank.ImportBatchId equals batch.Id
            where decision.OrganizationId == organization && cashIds.Contains(decision.RecordId)
                && decision.DecidedAt <= known && bank.BookingDate <= business && batch.RecordedAt <= known
            select new { decision.RecordId, decision.DecidedAt, Bank = bank, Batch = batch }).ToDictionaryAsync(value => value.RecordId, ct);
        var conflicts = await db.RejectedImportEvidence.AsNoTracking()
            .Where(value => value.OrganizationId == organization && value.BankTransactionId.HasValue
                && ids.Contains(value.BankTransactionId.Value) && value.RecordedAt <= known)
            .Select(value => value.BankTransactionId!.Value).ToArrayAsync(ct);

        var report = records.SingleOrDefault(value => value.Record.Kind == MarketplaceRecordKind.Settlement);
        var data = report?.Record;
        var contradiction = data is not null && data.BankAccountId != account.Id
            ? new[] { "The imported settlement requires a different bank account." } : [];
        var references = records.Concat(cash).Select(value => value.Record.Id).ToArray();
        var sourceConflict = await db.AuditEvents.AsNoTracking().AnyAsync(value => value.OrganizationId == organization
            && value.Action == "marketplace.import-conflict" && value.ResourceId.HasValue && references.Contains(value.ResourceId.Value)
            && value.OccurredAt <= known, ct);
        if (sourceConflict)
            contradiction = [.. contradiction, "A rejected upload conflicts with a retained marketplace source record."];

        var orders = records.Where(value => value.Record.Kind == MarketplaceRecordKind.Order)
            .OrderBy(value => value.Record.EventDate).ThenBy(value => value.Record.Key, StringComparer.Ordinal)
            .Select(value => new SettlementOrder(value.Record.Key, value.Record.EventDate, value.Record.AmountMinor,
                Source(value.Record, value.Batch), refundedTotals.GetValueOrDefault(value.Record.Key)))
            .ToArray();
        var refunds = records.Concat(cash).Where(value => value.Record.Kind == MarketplaceRecordKind.Refund)
            .OrderBy(value => value.Record.EventDate).ThenBy(value => value.Record.Key, StringComparer.Ordinal)
            .Select(value =>
            {
                var decision = confirmedCash.GetValueOrDefault(value.Record.Id);
                return new SettlementRefund(value.Record.Key, value.Record.OrderKey!, value.Record.EventDate, value.Record.AmountMinor,
                    value.Record.RefundMode!.Value, Source(value.Record, value.Batch), decision?.DecidedAt,
                    decision is null ? null : BankSource(decision.Bank, decision.Batch));
            }).ToArray();
        return new(marketplace, merchant, settlement, account.Source, account.ExternalKey, business, known,
            data is null ? null : new(data.EventDate, data.BookingDate, data.GrossMinor, data.CommissionMinor, data.ProcessingMinor,
                data.FixedMinor, data.RefundMinor, data.OtherMinor, data.AmountMinor, Source(data, report!.Batch)), orders, refunds, rules,
            deposits.OrderBy(value => value.Bank.BookingDate).ThenBy(value => value.Bank.ExternalKey, StringComparer.Ordinal).Select(value =>
            {
                var bank = value.Bank;
                var used = balances.GetValueOrDefault((bank.Id, false));
                var available = bank.AmountMinor > 0 ? checked(bank.AmountMinor - (long)(used?.UsedMinor ?? 0)) : 0;
                var eligible = data is not null && bank.AmountMinor > 0 && bank.CounterpartyKey == merchant
                    && bank.BookingDate >= data.EventDate && bank.BookingDate.DayNumber - data.EventDate.DayNumber <= 14
                    && (data.BookingDate is null || bank.BookingDate == data.BookingDate) && !conflicts.Contains(bank.Id);
                return new SettlementBankEvidence(bank.ExternalKey, bank.BookingDate, bank.AmountMinor, available,
                    BankSource(bank, value.Batch), eligible, used?.LedgerEntries > 0, settled.Contains(bank.Id));
            }).ToArray(), contradiction);
    }

    private static MarketplaceSource BankSource(BankTransaction bank, ImportBatch batch) =>
        new(bank.Id, batch.Id, 0, bank.SourceLocation, batch.Sha256, batch.RecordedAt);

    private static MarketplaceSource Source(MarketplaceRecord record, ImportBatch batch) =>
        new(record.Id, batch.Id, record.Row, record.SourceReference, batch.Sha256, batch.RecordedAt);
}
