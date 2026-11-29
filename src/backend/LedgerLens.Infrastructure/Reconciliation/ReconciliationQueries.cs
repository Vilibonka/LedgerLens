using LedgerLens.Domain;
using LedgerLens.Domain.Reconciliation;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Reconciliation;

public static class ReconciliationQueries
{
    public static IQueryable<InvoiceInput> WithBalances(LedgerLensDbContext database, IQueryable<Invoice> invoices) =>
        from invoice in invoices
        join balance in database.InvoiceBalances.AsNoTracking()
            on new { invoice.OrganizationId, InvoiceId = invoice.Id, invoice.Currency }
            equals new { balance.OrganizationId, balance.InvoiceId, balance.Currency } into balances
        from balance in balances.DefaultIfEmpty()
        select new InvoiceInput(invoice.Id, invoice.OrganizationId, invoice.ImportBatchId, invoice.Source,
            invoice.InvoiceNumber, invoice.SourceUuid, invoice.IssuerKey, invoice.BuyerKey, invoice.IssueDate,
            invoice.Currency, invoice.SourceLocation, invoice.PayableMinor,
            balance == null ? invoice.PayableMinor : balance.RemainingMinor);

    public static async Task<ReconciliationSnapshot?> CaptureAsync(LedgerLensDbContext db, BankAccount bank,
        DateOnly cutoff, CancellationToken ct)
    {
        var invoices = await WithBalances(db, db.Invoices.AsNoTracking()
                .Where(value => value.OrganizationId == bank.OrganizationId && value.IssueDate <= cutoff)
                .OrderBy(value => value.IssueDate).ThenBy(value => value.Id).Take(ExactReferenceEngine.RecordLimit + 1))
            .ToArrayAsync(ct);
        if (invoices.Length > ExactReferenceEngine.RecordLimit)
            return null;

        var transactions = await db.BankTransactions.AsNoTracking()
            .Where(value => value.OrganizationId == bank.OrganizationId && value.BankAccountId == bank.Id && value.BookingDate <= cutoff)
            .OrderBy(value => value.BookingDate).ThenBy(value => value.Id)
            .Take(ExactReferenceEngine.RecordLimit + 1)
            .Select(value => new PaymentInput(value.Id, value.OrganizationId, value.BankAccountId, value.ImportBatchId,
                value.Source, value.ExternalKey, value.Reference, value.CounterpartyKey, value.BookingDate, value.Currency,
                value.SourceLocation, value.AmountMinor,
                value.AmountMinor > 0 && !db.ReconciliationAllocations.Any(allocation =>
                    allocation.OrganizationId == value.OrganizationId && allocation.BankTransactionId == value.Id)
                    ? value.AmountMinor : 0)).ToArrayAsync(ct);

        return transactions.Length <= ExactReferenceEngine.RecordLimit
            ? ExactReferenceEngine.OrdinalSnapshot(new(bank.OrganizationId, bank.Id, bank.Source, cutoff, invoices, transactions))
            : null;
    }

    public static async Task<bool> BalancesStillAvailableAsync(LedgerLensDbContext db, ReconciliationOutcome outcome,
        PaymentDecision[] postings, CancellationToken ct)
    {
        if (postings.Length == 0)
            return true;

        var invoiceIds = outcome.Invoices.Where(value => value.AllocatedMinor > 0).Select(value => value.InvoiceId).ToArray();
        var balances = await WithBalances(db, db.Invoices.AsNoTracking()
                .Where(value => value.OrganizationId == outcome.OrganizationId && invoiceIds.Contains(value.Id)))
            .ToDictionaryAsync(value => value.Id, value => value.OutstandingMinor, ct);
        if (outcome.Invoices.Any(value => value.AllocatedMinor > 0
            && (!balances.TryGetValue(value.InvoiceId, out var available) || available != value.OutstandingBefore)))
            return false;

        var wanted = postings.ToDictionary(value => value.TransactionId, value => value.AvailableBefore);
        var ids = wanted.Keys.ToArray();
        var current = await db.BankTransactions.AsNoTracking()
            .Where(value => value.OrganizationId == outcome.OrganizationId && value.BankAccountId == outcome.BankAccountId
                && value.Currency == TryMoney.Currency && value.AmountMinor > 0 && ids.Contains(value.Id)
                && !db.ReconciliationAllocations.Any(allocation =>
                    allocation.OrganizationId == value.OrganizationId && allocation.BankTransactionId == value.Id))
            .Select(value => new { value.Id, value.AmountMinor }).ToArrayAsync(ct);
        return current.Length == wanted.Count && current.All(value => wanted[value.Id] == value.AmountMinor);
    }
}
