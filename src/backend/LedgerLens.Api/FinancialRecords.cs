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
        invoices.MapGet("/", async (Guid organizationId, int? offset, int? limit, string? q, LedgerLensDbContext db, CancellationToken ct) =>
            Results.Ok(await Invoices(db, organizationId, search: q).Page(offset, limit).ToListAsync(ct)))
            .RequireOrganization(FinancialReaders);
        invoices.MapGet("/{id:guid}", async (Guid organizationId, Guid id, LedgerLensDbContext db, CancellationToken ct) =>
        {
            var invoice = await Invoices(db, organizationId, id: id).SingleOrDefaultAsync(ct);
            if (invoice is null)
                return Results.NotFound();

            var lines = await db.InvoiceLines.AsNoTracking().Where(value => value.OrganizationId == organizationId && value.InvoiceId == id)
                .OrderBy(value => value.ExternalKey).Select(value => new
                {
                    value.ExternalKey, AmountMinor = value.AmountMinor.ToString(), value.OriginalAmount, value.SourceLocation
                }).ToListAsync(ct);

            return Results.Ok(new { invoice.Id, invoice.ImportBatchId, invoice.Source, invoice.IssuerKey, invoice.BuyerKey,
                invoice.InvoiceNumber, invoice.SourceUuid, invoice.IssueDate, invoice.DueDate, invoice.Currency,
                invoice.PayableMinor, invoice.OriginalAmount, invoice.SourceLocation, Lines = lines });
        }).RequireOrganization(FinancialReaders);

        var transactions = organization.MapGroup("/bank-transactions");
        transactions.MapGet("/", async (Guid organizationId, int? offset, int? limit, string? q, string? direction,
            LedgerLensDbContext db, CancellationToken ct) =>
        {
            if (direction is not (null or "" or "incoming" or "outgoing"))
                return Results.Problem(title: "Choose incoming or outgoing.", statusCode: 400);
            return Results.Ok(await Transactions(db, organizationId, search: q, direction: direction).Page(offset, limit).ToListAsync(ct));
        }).RequireOrganization(FinancialReaders);
        transactions.MapGet("/{id:guid}", async (Guid organizationId, Guid id, LedgerLensDbContext db, CancellationToken ct) =>
        {
            var transaction = await Transactions(db, organizationId, id: id).SingleOrDefaultAsync(ct);
            return transaction is null ? Results.NotFound() : Results.Ok(transaction);
        }).RequireOrganization(FinancialReaders);
    }

    private static IQueryable<InvoiceResponse> Invoices(LedgerLensDbContext db, Guid organizationId, Guid? id = null, string? search = null)
    {
        var pattern = Pattern(search);
        return db.Invoices.AsNoTracking().Where(value => value.OrganizationId == organizationId && (id == null || value.Id == id)
                && (pattern == null || EF.Functions.ILike(value.InvoiceNumber, pattern) || EF.Functions.ILike(value.IssuerKey, pattern)))
            .OrderByDescending(value => value.IssueDate).ThenBy(value => value.Id)
            .Select(value => new InvoiceResponse(value.Id, value.ImportBatchId, value.Source, value.IssuerKey, value.BuyerKey,
                value.InvoiceNumber, value.SourceUuid, value.IssueDate, value.DueDate, value.Currency, value.PayableMinor.ToString(),
                value.OriginalAmount, value.SourceLocation));
    }

    private static IQueryable<TransactionResponse> Transactions(LedgerLensDbContext db, Guid organizationId, Guid? id = null,
        string? search = null, string? direction = null)
    {
        var pattern = Pattern(search);
        return db.BankTransactions.AsNoTracking().Where(value => value.OrganizationId == organizationId && (id == null || value.Id == id)
                && (pattern == null || EF.Functions.ILike(value.ExternalKey, pattern) || EF.Functions.ILike(value.Reference ?? "", pattern))
                && (direction != "incoming" || value.AmountMinor > 0)
                && (direction != "outgoing" || value.AmountMinor < 0))
            .OrderByDescending(value => value.BookingDate).ThenBy(value => value.Id)
            .Select(value => new TransactionResponse(value.Id, value.BankAccountId, value.ImportBatchId, value.Source, value.BookingDate,
                value.ExternalKey, value.Currency, value.AmountMinor.ToString(), value.AmountMinor > 0 ? "Incoming" : "Outgoing",
                value.Reference, value.CounterpartyKey, value.Description, value.OriginalAmount, value.SourceLocation));
    }

    private static string? Pattern(string? input)
    {
        var value = input?.Trim();
        return string.IsNullOrEmpty(value) ? null
            : "%" + value[..Math.Min(value.Length, 128)].Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
    }

    private sealed record InvoiceResponse(Guid Id, Guid ImportBatchId, string Source, string IssuerKey, string? BuyerKey, string InvoiceNumber,
        Guid SourceUuid, DateOnly IssueDate, DateOnly? DueDate, string Currency, string PayableMinor, string OriginalAmount, string SourceLocation);

    private sealed record TransactionResponse(Guid Id, Guid BankAccountId, Guid ImportBatchId, string Source, DateOnly BookingDate,
        string ExternalKey, string Currency, string AmountMinor, string Direction, string? Reference, string? CounterpartyKey,
        string? Description, string OriginalAmount, string SourceLocation);
}
