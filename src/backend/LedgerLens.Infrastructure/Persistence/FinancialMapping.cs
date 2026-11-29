using LedgerLens.Domain;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure;

internal static class FinancialMapping
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<BankAccount>(entity =>
        {
            entity.ToTable("BankAccounts", table => table.HasCheckConstraint("CK_Account_TRY", "\"Currency\" = 'TRY'"));
            entity.Property(value => value.Source).HasMaxLength(64);
            entity.Property(value => value.ExternalKey).HasMaxLength(128);
            entity.Property(value => value.DisplayName).HasMaxLength(160);
            entity.Property(value => value.Currency).HasMaxLength(3);
            entity.HasOne<Organization>().WithMany().HasForeignKey(value => value.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasAlternateKey(value => new { value.OrganizationId, value.Id, value.Currency, value.Source });
            entity.HasIndex(value => new { value.OrganizationId, value.Source, value.ExternalKey }).IsUnique();
        });

        model.Entity<ImportBatch>(entity =>
        {
            entity.ToTable("ImportBatches", table => table.HasCheckConstraint("CK_Batch_SHA256", "\"Sha256\" ~ '^[0-9a-f]{64}$'"));
            entity.Property(value => value.Source).HasMaxLength(64);
            entity.Property(value => value.Sha256).HasMaxLength(64);
            entity.Property(value => value.ParserVersion).HasMaxLength(64);
            entity.HasOne<Organization>().WithMany().HasForeignKey(value => value.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasAlternateKey(value => new { value.OrganizationId, value.Id, value.Source });
            entity.HasIndex(value => new { value.OrganizationId, value.Source, value.Sha256 }).IsUnique();
        });

        model.Entity<Invoice>(entity =>
        {
            entity.ToTable("Invoices", table => table.HasCheckConstraint("CK_Invoice_TRY_Payable",
                "\"Currency\" = 'TRY' AND \"PayableMinor\" > 0 AND \"SourceUuid\" <> '00000000-0000-0000-0000-000000000000'"));
            entity.Property(value => value.Source).HasMaxLength(64);
            entity.Property(value => value.IssuerKey).HasMaxLength(128);
            entity.Property(value => value.BuyerKey).HasMaxLength(128);
            entity.Property(value => value.InvoiceNumber).HasMaxLength(128);
            entity.Property(value => value.Currency).HasMaxLength(3);
            entity.Property(value => value.OriginalAmount).HasMaxLength(128);
            entity.Property(value => value.SourceLocation).HasMaxLength(256);
            entity.HasOne<ImportBatch>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.ImportBatchId, value.Source })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.Source }).OnDelete(DeleteBehavior.Restrict);
            entity.HasAlternateKey(value => new { value.OrganizationId, value.Id, value.Currency });
            entity.HasIndex(value => new { value.OrganizationId, value.Source, value.IssuerKey, value.InvoiceNumber }).IsUnique();
            entity.HasIndex(value => new { value.OrganizationId, value.SourceUuid }).IsUnique();
        });

        model.Entity<InvoiceLine>(entity =>
        {
            entity.ToTable("InvoiceLines", table => table.HasCheckConstraint("CK_Line_TRY_Amount", "\"Currency\" = 'TRY' AND \"AmountMinor\" >= 0"));
            entity.Property(value => value.ExternalKey).HasMaxLength(128);
            entity.Property(value => value.Currency).HasMaxLength(3);
            entity.Property(value => value.OriginalAmount).HasMaxLength(128);
            entity.Property(value => value.SourceLocation).HasMaxLength(256);
            entity.HasOne<Invoice>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.InvoiceId, value.Currency })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.Currency }).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(value => new { value.OrganizationId, value.InvoiceId, value.ExternalKey }).IsUnique();
        });

        model.Entity<BankTransaction>(entity =>
        {
            entity.ToTable("BankTransactions", table => table.HasCheckConstraint("CK_Transaction_TRY_Amount", "\"Currency\" = 'TRY' AND \"AmountMinor\" <> 0"));
            entity.Property(value => value.Source).HasMaxLength(64);
            entity.Property(value => value.ExternalKey).HasMaxLength(128);
            entity.Property(value => value.Currency).HasMaxLength(3);
            entity.Property(value => value.OriginalAmount).HasMaxLength(128);
            entity.Property(value => value.SourceLocation).HasMaxLength(256);
            entity.Property(value => value.CounterpartyKey).HasMaxLength(128);
            entity.Property(value => value.Reference).HasMaxLength(256);
            entity.Property(value => value.Description).HasMaxLength(1024);
            entity.HasOne<BankAccount>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.BankAccountId, value.Currency, value.Source })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.Currency, value.Source }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ImportBatch>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.ImportBatchId, value.Source })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.Source }).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(value => new { value.OrganizationId, value.BankAccountId, value.ExternalKey }).IsUnique();
            entity.HasIndex(value => new { value.OrganizationId, value.BookingDate, value.Id });
        });
    }
}
