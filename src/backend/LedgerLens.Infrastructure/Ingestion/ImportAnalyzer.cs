using System.Globalization;
using LedgerLens.Domain;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Ingestion;

public enum ImportRowStatus { Accepted, Rejected, DuplicateRecord, DuplicateFile, Conflict }

public sealed record ImportRowResult(int Row, ImportRowStatus Status, string? Reference, string? AmountMinor, string? Code = null, string? Message = null);
public sealed record ImportReport(Guid? PreviewId, DateTimeOffset? ExpiresAt, string Sha256, bool CanConfirm, bool IdenticalFile,
    int Accepted, int Rejected, int Duplicates, int Conflicts, IReadOnlyList<ImportRowResult> Rows);
public sealed record ImportReceipt(Guid BatchId, int Inserted, int Duplicates, bool IdenticalFile);

public sealed class ImportAnalysis
{
    public Guid? ExistingBatchId { get; init; }
    public List<ImportIdentityConflict> IdentityConflicts { get; } = [];
    public List<ImportRowResult> Rows { get; } = [];
    public InvoiceData? InvoiceToInsert { get; set; }
    public List<(BankRow Row, Guid AccountId)> TransactionsToInsert { get; } = [];

    public HashSet<Guid> MarketplaceConflicts { get; } = [];
    public List<(MarketplaceRow Row, Guid? AccountId)> MarketplaceToInsert { get; } = [];

    public ImportReport Report(string sha256, Guid? previewId = null, DateTimeOffset? expiresAt = null)
    {
        var accepted = Rows.Count(value => value.Status == ImportRowStatus.Accepted);
        var rejected = Rows.Count(value => value.Status == ImportRowStatus.Rejected);
        var duplicates = Rows.Count(value => value.Status is ImportRowStatus.DuplicateFile or ImportRowStatus.DuplicateRecord);
        var conflicts = Rows.Count(value => value.Status == ImportRowStatus.Conflict);
        return new(previewId, expiresAt, sha256, rejected == 0 && conflicts == 0 && accepted + duplicates > 0,
            ExistingBatchId.HasValue, accepted, rejected, duplicates, conflicts, Rows.OrderBy(value => value.Row).ToArray());
    }
}

public sealed class ImportAnalyzer(LedgerLensDbContext database)
{
    public async Task<ImportAnalysis> AnalyzeAsync(ParsedImport parsed, Guid organizationId, string source, string sha256, CancellationToken ct)
    {
        var existingBatch = await database.ImportBatches.AsNoTracking()
            .Where(value => value.OrganizationId == organizationId && value.Source == source && value.Sha256 == sha256)
            .Select(value => (Guid?)value.Id).SingleOrDefaultAsync(ct);
        var result = new ImportAnalysis { ExistingBatchId = existingBatch };
        result.Rows.AddRange(parsed.Issues.Select(issue => new ImportRowResult(issue.Row, ImportRowStatus.Rejected, null, null, issue.Code, issue.Message)));

        if (parsed.Invoice is { } invoice)
            await AnalyzeInvoiceAsync(result, invoice, organizationId, source, ct);
        if (parsed.Transactions.Count > 0)
            await AnalyzeBankAsync(result, parsed.Transactions, organizationId, source, ct);
        if (parsed.Marketplace.Count > 0)
            await MarketplaceImportAnalysis.AnalyzeAsync(database, result, parsed.Marketplace, organizationId, ct);
        return result;
    }

    private async Task AnalyzeInvoiceAsync(ImportAnalysis result, InvoiceData invoice, Guid organizationId, string source, CancellationToken ct)
    {
        var status = ImportRowStatus.Accepted;
        if (result.ExistingBatchId.HasValue)
        {
            status = ImportRowStatus.DuplicateFile;
        }
        else
        {
            var existing = await database.Invoices.AsNoTracking().Where(value => value.OrganizationId == organizationId
                && (value.SourceUuid == invoice.Uuid
                    || (value.Source == source && value.IssuerKey == invoice.Issuer && value.InvoiceNumber == invoice.Number)))
                .Take(2).ToArrayAsync(ct);
            if (existing.Length > 0)
            {
                status = existing.Length == 1 && await InvoiceMatchesAsync(existing[0], invoice, source, ct)
                    ? ImportRowStatus.DuplicateRecord : ImportRowStatus.Conflict;
                if (status == ImportRowStatus.Conflict)
                    result.IdentityConflicts.AddRange(existing.Select(value => new ImportIdentityConflict(value.Id, null, null, 1, invoice.Minor)));
            }
        }

        result.Rows.Add(Row(1, status, invoice.Number, invoice.Minor));
        if (status == ImportRowStatus.Accepted)
            result.InvoiceToInsert = invoice;
    }

    private async Task<bool> InvoiceMatchesAsync(Invoice saved, InvoiceData incoming, string source, CancellationToken ct)
    {
        if (saved.Source != source || saved.SourceUuid != incoming.Uuid || saved.IssuerKey != incoming.Issuer
            || saved.InvoiceNumber != incoming.Number || saved.BuyerKey != incoming.Buyer || saved.IssueDate != incoming.IssueDate
            || saved.DueDate != incoming.DueDate || saved.PayableMinor != incoming.Minor)
            return false;

        var lines = await database.InvoiceLines.AsNoTracking()
            .Where(value => value.OrganizationId == saved.OrganizationId && value.InvoiceId == saved.Id)
            .ToDictionaryAsync(value => value.ExternalKey, value => value.AmountMinor, ct);

        return lines.Count == incoming.Lines.Count
            && incoming.Lines.All(value => lines.TryGetValue(value.Key, out var amount) && amount == value.Minor);
    }

    private async Task AnalyzeBankAsync(ImportAnalysis result, IReadOnlyList<BankRow> rows, Guid organizationId, string source, CancellationToken ct)
    {
        var accountKeys = rows.Select(value => value.Account).Distinct().ToArray();
        var accounts = await database.BankAccounts.AsNoTracking().Where(value => value.OrganizationId == organizationId
            && value.Source == source && accountKeys.Contains(value.ExternalKey))
            .ToDictionaryAsync(value => value.ExternalKey, value => value.Id, ct);
        var identities = rows.Where(value => accounts.ContainsKey(value.Account))
            .Select(value => (AccountId: accounts[value.Account], value.Key)).Distinct().ToArray();
        var accountIds = identities.Select(value => value.AccountId).ToArray();
        var keys = identities.Select(value => value.Key).ToArray();
        var stored = result.ExistingBatchId.HasValue
            ? new Dictionary<(Guid, string), BankTransaction>()
            : await database.BankTransactions.FromSqlInterpolated($"""
                SELECT existing.* FROM "BankTransactions" AS existing
                JOIN unnest({accountIds}::uuid[], {keys}::text[]) AS wanted(account_id, transaction_key)
                ON existing."BankAccountId" = wanted.account_id AND existing."ExternalKey" = wanted.transaction_key
                WHERE existing."OrganizationId" = {organizationId}
                """).AsNoTracking().ToDictionaryAsync(value => (value.BankAccountId, value.ExternalKey), ct);
        var seen = new Dictionary<(Guid, string), BankRow>();

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (!accounts.TryGetValue(row.Account, out var accountId))
            {
                result.Rows.Add(new(row.Row, ImportRowStatus.Rejected, row.Key, Money(row.Minor),
                    "account", "The bank account is unavailable for this organization and source."));
                continue;
            }

            ImportRowStatus status;
            var identity = (accountId, row.Key);
            if (result.ExistingBatchId.HasValue)
                status = ImportRowStatus.DuplicateFile;
            else if (seen.TryGetValue(identity, out var earlier))
                status = Same(earlier, row) ? ImportRowStatus.DuplicateRecord : ImportRowStatus.Conflict;
            else if (stored.TryGetValue(identity, out var saved))
                status = saved.BookingDate == row.BookingDate && saved.AmountMinor == row.Minor && (saved.Reference ?? "") == row.Reference
                    && saved.CounterpartyKey == row.Counterparty && saved.Description == row.Description
                    ? ImportRowStatus.DuplicateRecord : ImportRowStatus.Conflict;
            else
                status = ImportRowStatus.Accepted;

            if (status == ImportRowStatus.Conflict && stored.TryGetValue(identity, out var conflicting))
                result.IdentityConflicts.Add(new(null, conflicting.Id, accountId, row.Row, row.Minor));

            seen.TryAdd(identity, row);
            result.Rows.Add(Row(row.Row, status, row.Key, row.Minor));
            if (status == ImportRowStatus.Accepted)
                result.TransactionsToInsert.Add((row, accountId));
        }
    }

    private static bool Same(BankRow first, BankRow second) => first.BookingDate == second.BookingDate
        && first.Minor == second.Minor && first.Reference == second.Reference && first.Counterparty == second.Counterparty
        && first.Description == second.Description;

    private static ImportRowResult Row(int number, ImportRowStatus status, string reference, long minor) =>
        status == ImportRowStatus.Conflict
            ? new(number, status, reference, Money(minor), "identity_conflict", "This identity already exists with different data.")
            : new(number, status, reference, Money(minor));

    private static string Money(long value) => value.ToString(CultureInfo.InvariantCulture);
}
