using LedgerLens.Domain;
using LedgerLens.Domain.Reconciliation;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Reconciliation;

public sealed class RejectedImportEvidence
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public Guid? InvoiceId { get; init; }
    public Guid? BankTransactionId { get; init; }
    public Guid? BankAccountId { get; init; }
    public string Currency { get; init; } = TryMoney.Currency;
    public required string UploadSha256 { get; init; }
    public required int Row { get; init; }
    public required long ClaimedMinor { get; init; }
    public required DateTimeOffset RecordedAt { get; init; }

    internal static void Configure(ModelBuilder model)
    {
        model.Entity<RejectedImportEvidence>(entity =>
        {
            entity.ToTable("RejectedImportEvidence", table => table.HasCheckConstraint("CK_RejectedImportEvidence_Scope",
                """
                 "Currency" = 'TRY' AND "Row" > 0 AND (("InvoiceId" IS NOT NULL AND "BankTransactionId" IS NULL AND "BankAccountId" IS NULL)
                    OR ("InvoiceId" IS NULL AND "BankTransactionId" IS NOT NULL AND "BankAccountId" IS NOT NULL))
                """));
            entity.Property(value => value.Currency).HasMaxLength(3);
            entity.Property(value => value.UploadSha256).HasMaxLength(64);
            entity.HasIndex(value => new { value.OrganizationId, value.InvoiceId }).IsUnique();
            entity.HasIndex(value => new { value.OrganizationId, value.BankTransactionId }).IsUnique();
            entity.HasOne<Invoice>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.InvoiceId, value.Currency })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.Currency }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<BankTransaction>().WithMany().HasForeignKey(value =>
                    new { value.OrganizationId, value.BankTransactionId, value.BankAccountId, value.Currency })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.BankAccountId, value.Currency })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    public static async Task<bool> RecordAsync(LedgerLensDbContext db, Guid organizationId, string digest,
        IReadOnlyList<ImportIdentityConflict> conflicts, DateTimeOffset now, CancellationToken ct)
    {
        var invoiceIds = conflicts.Where(value => value.InvoiceId.HasValue).Select(value => value.InvoiceId).ToArray();
        var paymentIds = conflicts.Where(value => value.TransactionId.HasValue).Select(value => value.TransactionId).ToArray();
        var known = await db.RejectedImportEvidence.AsNoTracking().Where(value => value.OrganizationId == organizationId
            && (invoiceIds.Contains(value.InvoiceId) || paymentIds.Contains(value.BankTransactionId)))
            .Select(value => new { value.InvoiceId, value.BankTransactionId }).ToArrayAsync(ct);
        var recorded = known.Select(value => (value.InvoiceId, value.BankTransactionId)).ToHashSet();
        var added = false;
        foreach (var conflict in conflicts.OrderBy(value => value.Row))
        {
            if (!recorded.Add((conflict.InvoiceId, conflict.TransactionId)))
                continue;

            db.RejectedImportEvidence.Add(new()
            {
                OrganizationId = organizationId, UploadSha256 = digest, RecordedAt = now, Row = conflict.Row,
                ClaimedMinor = conflict.ClaimedMinor, InvoiceId = conflict.InvoiceId, BankTransactionId = conflict.TransactionId,
                BankAccountId = conflict.BankAccountId
            });
            added = true;
        }
        return added;
    }
}

public sealed record ImportIdentityConflict(Guid? InvoiceId, Guid? TransactionId, Guid? BankAccountId, int Row, long ClaimedMinor);
