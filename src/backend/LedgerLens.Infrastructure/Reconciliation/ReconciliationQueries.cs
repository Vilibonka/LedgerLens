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
            balance == null ? invoice.PayableMinor : balance.RemainingMinor) { DueDate = invoice.DueDate };

    public static async Task<ReconciliationSnapshot?> CaptureAsync(LedgerLensDbContext db, BankAccount bank,
        DateOnly cutoff, CancellationToken ct)
    {
        var invoices = await WithBalances(db, db.Invoices.AsNoTracking()
                .Where(value => value.OrganizationId == bank.OrganizationId && value.IssueDate <= cutoff)
                .OrderBy(value => value.IssueDate).ThenBy(value => value.Id).Take(ExactReferenceEngine.RecordLimit + 1))
            .ToArrayAsync(ct);
        if (invoices.Length > ExactReferenceEngine.RecordLimit)
            return null;

        var transactions = await WithPaymentBalances(db, db.BankTransactions.AsNoTracking()
                .Where(value => value.OrganizationId == bank.OrganizationId && value.BankAccountId == bank.Id
                    && value.BookingDate <= cutoff)
                .OrderBy(value => value.BookingDate).ThenBy(value => value.Id).Take(ExactReferenceEngine.RecordLimit + 1))
            .ToArrayAsync(ct);

        if (transactions.Length > ExactReferenceEngine.RecordLimit)
            return null;

        var invoiceIds = invoices.Select(value => (Guid?)value.Id).ToArray();
        var transactionIds = transactions.Select(value => (Guid?)value.Id).ToArray();
        var conflicts = await db.RejectedImportEvidence.AsNoTracking().Where(value => value.OrganizationId == bank.OrganizationId
                && ((value.InvoiceId != null && invoiceIds.Contains(value.InvoiceId))
                    || (value.BankAccountId == bank.Id && transactionIds.Contains(value.BankTransactionId))))
            .OrderBy(value => value.Id)
            .Select(value => new ImportConflictInput(value.Id, value.InvoiceId, value.BankTransactionId,
                value.UploadSha256, value.Row, value.ClaimedMinor, value.RecordedAt)).ToArrayAsync(ct);
        return ExactReferenceEngine.OrdinalSnapshot(new(bank.OrganizationId, bank.Id, bank.Source, cutoff, invoices, transactions)
        {
            ImportConflicts = conflicts.Length == 0 ? null : conflicts
        });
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
        var current = await WithPaymentBalances(db, db.BankTransactions.AsNoTracking()
                .Where(value => value.OrganizationId == outcome.OrganizationId && value.BankAccountId == outcome.BankAccountId
                    && value.Currency == TryMoney.Currency && value.AmountMinor > 0 && ids.Contains(value.Id)))
            .ToArrayAsync(ct);
        return current.Length == wanted.Count && current.All(value => !value.HasAllocationHistory
            && wanted[value.Id] == value.AvailableMinor);
    }

    public static IQueryable<PaymentInput> WithPaymentBalances(LedgerLensDbContext db, IQueryable<BankTransaction> transactions) =>
        from payment in transactions
        join balance in db.PaymentBalances.AsNoTracking()
            on new { payment.OrganizationId, BankTransactionId = payment.Id, payment.BankAccountId, payment.Currency }
            equals new { balance.OrganizationId, balance.BankTransactionId, balance.BankAccountId, balance.Currency } into balances
        from balance in balances.DefaultIfEmpty()
        select new PaymentInput(payment.Id, payment.OrganizationId, payment.BankAccountId, payment.ImportBatchId,
            payment.Source, payment.ExternalKey, payment.Reference, payment.CounterpartyKey, payment.BookingDate,
            payment.Currency, payment.SourceLocation, payment.AmountMinor,
            balance == null ? (payment.AmountMinor > 0 ? payment.AmountMinor : 0) : balance.RemainingMinor)
            { HasAllocationHistory = balance != null };
}
