using LedgerLens.Domain;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Reconciliation;

public sealed class OrganizationFinanceState
{
    public required Guid OrganizationId { get; init; }
    public required long Revision { get; init; }
}

public sealed class ReconciliationRun
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required Guid BankAccountId { get; init; }
    public required Guid ActorId { get; init; }
    public required Guid RequestId { get; init; }
    public required DateOnly Cutoff { get; init; }
    public required string AlgorithmVersion { get; init; }
    public required string ConfigurationFingerprint { get; init; }
    public required long FinancialRevision { get; init; }
    public required string InputFingerprint { get; init; }
    public required string ResultFingerprint { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset CompletedAt { get; init; }
    public required string CorrelationId { get; init; }
    public string Status { get; init; } = "Completed";
    public required int Allocations { get; init; }
    public required int Unresolved { get; init; }
}

public sealed class ReconciliationRunEvidence
{
    public required Guid RunId { get; init; }
    public required string Snapshot { get; init; }
    public required string Outcome { get; init; }
}

public sealed class ReconciliationAllocation
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? ReviewDecisionId { get; init; }
    public required Guid OrganizationId { get; init; }
    public required Guid BankTransactionId { get; init; }
    public required Guid BankAccountId { get; init; }
    public required Guid RunId { get; init; }
    public required Guid InvoiceId { get; init; }
    public string Currency { get; init; } = TryMoney.Currency;
    public required long AmountMinor { get; init; }
    public required long InvoiceBefore { get; init; }
    public required long InvoiceAfter { get; init; }
}

public sealed class InvoiceBalance
{
    public required Guid OrganizationId { get; init; }
    public required Guid InvoiceId { get; init; }
    public string Currency { get; init; } = TryMoney.Currency;
    public required long OriginalMinor { get; init; }
    public required long RemainingMinor { get; init; }
}

public sealed class PaymentBalance
{
    public required Guid OrganizationId { get; init; }
    public required Guid BankTransactionId { get; init; }
    public required Guid BankAccountId { get; init; }
    public string Currency { get; init; } = TryMoney.Currency;
    public required long OriginalMinor { get; init; }
    public required long RemainingMinor { get; init; }
}

public sealed class AllocationReversal
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required Guid BankAccountId { get; init; }
    public required Guid AllocationId { get; init; }
    public required Guid ReviewDecisionId { get; init; }
    public required long AmountMinor { get; init; }
}

internal static class ReconciliationStorage
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<OrganizationFinanceState>(entity =>
        {
            entity.ToTable("OrganizationFinanceStates", table => table.HasCheckConstraint("CK_FinanceState_Revision", "\"Revision\" >= 0"));
            entity.HasKey(value => value.OrganizationId);
            entity.HasOne<Organization>().WithOne().HasForeignKey<OrganizationFinanceState>(value => value.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<BankAccount>().HasAlternateKey(value => new { value.OrganizationId, value.Id });
        model.Entity<BankTransaction>().HasAlternateKey(value => new { value.OrganizationId, value.Id, value.BankAccountId, value.Currency });
        model.Entity<BankTransaction>().HasIndex(value => new { value.OrganizationId, value.BankAccountId, value.BookingDate });
        model.Entity<Invoice>().HasIndex(value => new { value.OrganizationId, value.IssueDate });

        model.Entity<ReconciliationRun>(entity =>
        {
            entity.ToTable("ReconciliationRuns", table =>
            {
                table.HasCheckConstraint("CK_Run_Status", """ "Status" = 'Completed' AND "CompletedAt" >= "StartedAt" """);
                table.HasCheckConstraint("CK_Run_Counts", """ "FinancialRevision" >= 0 AND "Allocations" >= 0 AND "Unresolved" >= 0 """);
            });
            entity.HasAlternateKey(value => new { value.OrganizationId, value.Id, value.BankAccountId });
            entity.HasIndex(value => new { value.OrganizationId, value.RequestId }).IsUnique();
            entity.HasIndex(value => new { value.OrganizationId, value.CompletedAt, value.Id }).IsDescending(false, true, false);
            entity.Property(value => value.AlgorithmVersion).HasMaxLength(64);
            entity.Property(value => value.ConfigurationFingerprint).HasMaxLength(64);
            entity.Property(value => value.InputFingerprint).HasMaxLength(64);
            entity.Property(value => value.ResultFingerprint).HasMaxLength(64);
            entity.Property(value => value.CorrelationId).HasMaxLength(128);
            entity.Property(value => value.Status).HasMaxLength(16);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(value => value.ActorId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<BankAccount>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.BankAccountId })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<ReconciliationRunEvidence>(entity =>
        {
            entity.HasKey(value => value.RunId);
            entity.Property(value => value.RunId).ValueGeneratedNever();
            entity.HasOne<ReconciliationRun>().WithOne().HasForeignKey<ReconciliationRunEvidence>(value => value.RunId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<InvoiceBalance>(entity =>
        {
            entity.ToTable("InvoiceBalances", table => table.HasCheckConstraint("CK_InvoiceBalance_Minor",
                """ "Currency" = 'TRY' AND "OriginalMinor" > 0 AND "RemainingMinor" BETWEEN 0 AND "OriginalMinor" """));
            entity.HasKey(value => new { value.OrganizationId, value.InvoiceId, value.Currency });
            entity.Property(value => value.Currency).HasMaxLength(3);
            entity.HasOne<Invoice>().WithOne().HasForeignKey<InvoiceBalance>(value => new { value.OrganizationId, value.InvoiceId, value.Currency })
                .HasPrincipalKey<Invoice>(value => new { value.OrganizationId, value.Id, value.Currency }).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<ReconciliationAllocation>(entity =>
        {
            entity.ToTable("ReconciliationAllocations", table =>
            {
                table.HasTrigger("00_ReconciliationAllocation_Balance");
                table.HasCheckConstraint("CK_ReconciliationAllocation_Minor",
                    """
                     "Currency" = 'TRY' AND "AmountMinor" > 0 AND "InvoiceBefore" > 0 AND "InvoiceAfter" >= 0
                     AND "InvoiceBefore" - "AmountMinor" = "InvoiceAfter"
                    """);
            });
            entity.HasKey(value => value.Id);
            entity.HasAlternateKey(value => new { value.OrganizationId, value.BankAccountId, value.Id });
            entity.HasIndex(value => new { value.OrganizationId, value.BankTransactionId }).IsUnique()
                .HasFilter(""" "ReviewDecisionId" IS NULL """);
            entity.HasOne<InvestigationDecision>().WithMany()
                .HasForeignKey(value => new { value.OrganizationId, value.BankAccountId, value.RunId, value.ReviewDecisionId })
                .HasPrincipalKey(value => new { value.OrganizationId, value.BankAccountId, value.RunId, value.Id })
                .OnDelete(DeleteBehavior.Restrict);
            entity.Property(value => value.Currency).HasMaxLength(3);
            entity.HasOne<ReconciliationRun>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.RunId, value.BankAccountId })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.BankAccountId }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Invoice>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.InvoiceId, value.Currency })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.Currency }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<BankTransaction>().WithMany()
                .HasForeignKey(value => new { value.OrganizationId, value.BankTransactionId, value.BankAccountId, value.Currency })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.BankAccountId, value.Currency }).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<PaymentBalance>(entity =>
        {
            entity.ToTable("PaymentBalances", table => table.HasCheckConstraint("CK_PaymentBalance_Minor",
                """ "Currency" = 'TRY' AND "OriginalMinor" > 0 AND "RemainingMinor" BETWEEN 0 AND "OriginalMinor" """));
            entity.HasKey(value => new { value.OrganizationId, value.BankTransactionId, value.BankAccountId, value.Currency });
            entity.Property(value => value.Currency).HasMaxLength(3);
            entity.HasOne<BankTransaction>().WithOne().HasForeignKey<PaymentBalance>(value =>
                    new { value.OrganizationId, value.BankTransactionId, value.BankAccountId, value.Currency })
                .HasPrincipalKey<BankTransaction>(value => new { value.OrganizationId, value.Id, value.BankAccountId, value.Currency })
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<AllocationReversal>(entity =>
        {
            entity.ToTable("AllocationReversals", table =>
            {
                table.HasTrigger("00_AllocationReversal_Balance");
                table.HasCheckConstraint("CK_AllocationReversal_Minor", """ "AmountMinor" > 0 """);
            });
            entity.HasOne<ReconciliationAllocation>().WithMany().HasForeignKey(value =>
                    new { value.OrganizationId, value.BankAccountId, value.AllocationId })
                .HasPrincipalKey(value => new { value.OrganizationId, value.BankAccountId, value.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<InvestigationDecision>().WithOne().HasForeignKey<AllocationReversal>(value =>
                    new { value.OrganizationId, value.BankAccountId, value.ReviewDecisionId })
                .HasPrincipalKey<InvestigationDecision>(value => new { value.OrganizationId, value.BankAccountId, value.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });

        InvestigationStorage.Configure(model);
    }
}
