using LedgerLens.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Api;

internal static class FinancialRecords
{
    private static readonly OrganizationRole[] FinancialReaders =
        [OrganizationRole.FinanceAnalyst, OrganizationRole.Reviewer, OrganizationRole.Auditor];

    public static void MapFinancialRecords(this RouteGroupBuilder organization)
    {
        var accountReaders = FinancialReaders.Append(OrganizationRole.Administrator).ToArray();
        var accounts = organization.MapGroup("/bank-accounts");
        accounts.MapGet("/", async (Guid organizationId, int? offset, int? limit, LedgerLensDbContext db, CancellationToken ct) =>
            Results.Ok(await db.BankAccounts.AsNoTracking().Where(value => value.OrganizationId == organizationId)
                .OrderBy(value => value.DisplayName).ThenBy(value => value.Id).Page(offset, limit).ToListAsync(ct)))
            .RequireOrganization(accountReaders);
        accounts.MapGet("/{id:guid}", async (Guid organizationId, Guid id, LedgerLensDbContext db, CancellationToken ct) =>
        {
            var account = await db.BankAccounts.AsNoTracking()
                .SingleOrDefaultAsync(value => value.OrganizationId == organizationId && value.Id == id, ct);
            return account is null ? Results.NotFound() : Results.Ok(account);
        }).RequireOrganization(accountReaders);

        var invoices = organization.MapGroup("/invoices");
        invoices.MapGet("/", async (Guid organizationId, int? offset, int? limit, LedgerLensDbContext db, CancellationToken ct) =>
            Results.Ok(await Invoices(db, organizationId).Page(offset, limit).ToListAsync(ct)))
            .RequireOrganization(FinancialReaders);
        invoices.MapGet("/{id:guid}", async (Guid organizationId, Guid id, LedgerLensDbContext db, CancellationToken ct) =>
        {
            var invoice = await Invoices(db, organizationId, id).SingleOrDefaultAsync(ct);
            return invoice is null ? Results.NotFound() : Results.Ok(invoice);
        }).RequireOrganization(FinancialReaders);

        var transactions = organization.MapGroup("/bank-transactions");
        transactions.MapGet("/", async (Guid organizationId, int? offset, int? limit, LedgerLensDbContext db, CancellationToken ct) =>
            Results.Ok(await Transactions(db, organizationId).Page(offset, limit).ToListAsync(ct)))
            .RequireOrganization(FinancialReaders);
        transactions.MapGet("/{id:guid}", async (Guid organizationId, Guid id, LedgerLensDbContext db, CancellationToken ct) =>
        {
            var transaction = await Transactions(db, organizationId, id).SingleOrDefaultAsync(ct);
            return transaction is null ? Results.NotFound() : Results.Ok(transaction);
        }).RequireOrganization(FinancialReaders);
    }

    private static IQueryable<InvoiceResponse> Invoices(LedgerLensDbContext db, Guid organizationId, Guid? id = null)
        => db.Invoices.AsNoTracking().Where(value => value.OrganizationId == organizationId && (id == null || value.Id == id))
            .OrderByDescending(value => value.IssueDate).ThenBy(value => value.Id)
            .Select(value => new InvoiceResponse(value.Id, value.ImportBatchId, value.Source, value.IssuerKey,
                value.InvoiceNumber, value.IssueDate, value.Currency, value.PayableMinor.ToString(), value.SourceLocation));

    private static IQueryable<TransactionResponse> Transactions(LedgerLensDbContext db, Guid organizationId, Guid? id = null)
        => db.BankTransactions.AsNoTracking().Where(value => value.OrganizationId == organizationId && (id == null || value.Id == id))
            .OrderByDescending(value => value.BookingDate).ThenBy(value => value.Id)
            .Select(value => new TransactionResponse(value.Id, value.BankAccountId, value.ImportBatchId, value.BookingDate,
                value.ExternalKey, value.Currency, value.AmountMinor.ToString(), value.SourceLocation));

    private sealed record InvoiceResponse(Guid Id, Guid ImportBatchId, string Source, string IssuerKey, string InvoiceNumber,
        DateOnly IssueDate, string Currency, string PayableMinor, string SourceLocation);

    private sealed record TransactionResponse(Guid Id, Guid BankAccountId, Guid ImportBatchId, DateOnly BookingDate,
        string ExternalKey, string Currency, string AmountMinor, string SourceLocation);
}
