using LedgerLens.Domain;
using LedgerLens.Domain.Marketplace;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure.Marketplace;

public enum MarketplaceRecordKind { Order, Settlement, Refund }

public sealed class MarketplaceRecord
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required Guid ImportBatchId { get; init; }
    public string Source { get; init; } = "marketplace-csv-v1";
    public required string Marketplace { get; init; }
    public required string Merchant { get; init; }
    public required MarketplaceRecordKind Kind { get; init; }
    public required string Key { get; init; }
    public string? OrderKey { get; init; }
    public string? SettlementKey { get; init; }
    public required DateOnly EventDate { get; init; }
    public DateOnly? BookingDate { get; init; }
    public string Currency { get; init; } = TryMoney.Currency;
    public required long AmountMinor { get; init; }
    public long GrossMinor { get; init; }
    public long CommissionMinor { get; init; }
    public long ProcessingMinor { get; init; }
    public long FixedMinor { get; init; }
    public long RefundMinor { get; init; }
    public long OtherMinor { get; init; }
    public RefundMode? RefundMode { get; init; }
    public Guid? BankAccountId { get; init; }
    public string? BankSource { get; init; }
    public required string SourceReference { get; init; }
    public required string OriginalValues { get; init; }
    public required int Row { get; init; }

    public MarketplaceIdentity Identity => new(Marketplace, Merchant, Kind, Key);
}

public readonly record struct MarketplaceIdentity(string Marketplace, string Merchant, MarketplaceRecordKind Kind, string Key);

public sealed class FinancialRuleDraft
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required string Marketplace { get; init; }
    public required RuleKind Kind { get; init; }
    public required DateOnly Start { get; init; }
    public DateOnly? End { get; init; }
    public decimal? Rate { get; init; }
    public long? FixedMinor { get; init; }
    public required RuleRounding Rounding { get; init; }
    public required Guid CreatedBy { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public Guid? SupersedesId { get; init; }
    public required string Reason { get; init; }
    public RuleTerms Terms => new(Kind, Start, End, Rate, FixedMinor, Rounding);
}

public sealed class FinancialRulePublication
{
    public required Guid DraftId { get; init; }
    public required Guid OrganizationId { get; init; }
    public required string Marketplace { get; init; }
    public required RuleKind Kind { get; init; }
    public required Guid PublishedBy { get; init; }
    public required DateTimeOffset PublishedAt { get; init; }
}

public sealed class MarketplaceCalculation
{
    public required Guid RunId { get; init; }
    public required Guid OrganizationId { get; init; }
    public required Guid BankAccountId { get; init; }
    public required string Marketplace { get; init; }
    public required string Merchant { get; init; }
    public required string SettlementKey { get; init; }
    public required string IntentFingerprint { get; init; }
}

public enum MarketplaceBankAction { Deposit, CashRefund }

public sealed class MarketplaceBankDecision
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required Guid OrganizationId { get; init; }
    public required Guid RecordId { get; init; }
    public required Guid BankAccountId { get; init; }
    public required Guid BankTransactionId { get; init; }
    public required Guid ActorId { get; init; }
    public required Guid RequestId { get; init; }
    public required MarketplaceBankAction Action { get; init; }
    public required long AmountMinor { get; init; }
    public required string Reason { get; init; }
    public required DateTimeOffset DecidedAt { get; init; }
    public Guid? RunId { get; init; }
    public string Currency { get; init; } = TryMoney.Currency;
}

internal static class MarketplaceStorage
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<MarketplaceRecord>(entity =>
        {
            entity.ToTable("MarketplaceRecords", table =>
            {
                table.HasTrigger("MarketplaceRefundCapacity");
                table.HasCheckConstraint("CK_MarketplaceRecord_Scope", """
                    "Currency" = 'TRY' AND "Source" = 'marketplace-csv-v1' AND "Row" > 1
                    AND "Marketplace" ~ '^[a-zA-Z0-9_-]{1,48}$' AND "Merchant" ~ '^[a-zA-Z0-9_-]{1,48}$'
                    AND "Key" ~ '^[a-zA-Z0-9_-]{1,48}$'
                    """);
                table.HasCheckConstraint("CK_MarketplaceRecord_Type", """
                    "GrossMinor" >= 0 AND "CommissionMinor" >= 0 AND "ProcessingMinor" >= 0
                    AND "FixedMinor" >= 0 AND "RefundMinor" >= 0 AND "OtherMinor" >= 0
                    AND ("BookingDate" IS NULL OR "BookingDate" >= "EventDate")
                    AND (("Kind" = 'Order' AND "OrderKey" IS NULL AND "SettlementKey" IS NOT NULL AND "AmountMinor" > 0
                          AND "RefundMode" IS NULL AND "BankAccountId" IS NULL AND "BankSource" IS NULL AND "BookingDate" IS NULL)
                      OR ("Kind" = 'Settlement' AND "OrderKey" IS NULL AND "SettlementKey" IS NULL
                          AND "RefundMode" IS NULL AND "BankAccountId" IS NOT NULL AND "BankSource" IS NOT NULL)
                      OR ("Kind" = 'Refund' AND "OrderKey" IS NOT NULL AND "AmountMinor" > 0 AND "BookingDate" IS NULL
                          AND (("RefundMode" = 'Settlement' AND "SettlementKey" IS NOT NULL AND "BankAccountId" IS NULL AND "BankSource" IS NULL)
                            OR ("RefundMode" = 'Cash' AND "SettlementKey" IS NULL AND "BankAccountId" IS NOT NULL AND "BankSource" IS NOT NULL))
                          AND "RefundMode" IS NOT NULL))
                    """);
            });
            entity.Ignore(value => value.Identity);
            entity.Property(value => value.Kind).HasConversion<string>().HasMaxLength(16);
            entity.Property(value => value.RefundMode).HasConversion<string>().HasMaxLength(16);
            entity.Property(value => value.Currency).HasMaxLength(3);
            entity.Property(value => value.Source).HasMaxLength(64);
            entity.Property(value => value.BankSource).HasMaxLength(64);
            entity.Property(value => value.Marketplace).HasMaxLength(48);
            entity.Property(value => value.Merchant).HasMaxLength(48);
            entity.Property(value => value.Key).HasMaxLength(48);
            entity.Property(value => value.OrderKey).HasMaxLength(48);
            entity.Property(value => value.SettlementKey).HasMaxLength(48);
            entity.Property(value => value.SourceReference).HasMaxLength(256);
            entity.HasAlternateKey(value => new { value.OrganizationId, value.Id, value.Currency });
            entity.HasIndex(value => new { value.OrganizationId, value.Marketplace, value.Merchant, value.Kind, value.Key }).IsUnique();
            entity.HasIndex(value => new { value.OrganizationId, value.Marketplace, value.Merchant, value.SettlementKey });
            entity.HasIndex(value => new { value.OrganizationId, value.Marketplace, value.Merchant, value.OrderKey });
            entity.HasOne<ImportBatch>().WithMany().HasForeignKey(value => new { value.OrganizationId, Id = value.ImportBatchId, value.Source })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.Source }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<BankAccount>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.BankAccountId, value.Currency, Source = value.BankSource })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.Currency, value.Source }).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<FinancialRuleDraft>(entity =>
        {
            entity.ToTable("FinancialRuleDrafts", table => table.HasCheckConstraint("CK_FinancialRuleDraft_Terms", """
                "Marketplace" ~ '^[a-zA-Z0-9_-]{1,48}$' AND ("End" IS NULL OR "End" > "Start")
                AND "Rounding" IN ('AwayFromZero', 'ToEven') AND length(btrim("Reason")) > 0
                AND (("Kind" IN ('Commission', 'Processing', 'Refund') AND "Rate" IS NOT NULL AND "Rate" BETWEEN 0 AND 1
                      AND scale("Rate") <= 8 AND "FixedMinor" IS NULL)
                  OR ("Kind" IN ('TransactionFee', 'OtherDeduction') AND "Rate" IS NULL AND "FixedMinor" IS NOT NULL AND "FixedMinor" >= 0))
                """));
            entity.Ignore(value => value.Terms);
            entity.Property(value => value.Kind).HasConversion<string>().HasMaxLength(20);
            entity.Property(value => value.Rounding).HasConversion<string>().HasMaxLength(16);
            entity.Property(value => value.Marketplace).HasMaxLength(48);
            entity.Property(value => value.Reason).HasMaxLength(1000);
            entity.HasAlternateKey(value => new { value.OrganizationId, value.Marketplace, value.Kind, value.Id });
            entity.HasOne<Organization>().WithMany().HasForeignKey(value => value.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(value => value.CreatedBy).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FinancialRuleDraft>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.Marketplace, value.Kind, value.SupersedesId })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Marketplace, value.Kind, value.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<FinancialRulePublication>(entity =>
        {
            entity.ToTable("FinancialRulePublications", table => table.HasTrigger("FinancialRulePublicationIntervals"));
            entity.HasKey(value => value.DraftId);
            entity.Property(value => value.DraftId).ValueGeneratedNever();
            entity.Property(value => value.Kind).HasConversion<string>().HasMaxLength(20);
            entity.Property(value => value.Marketplace).HasMaxLength(48);
            entity.HasIndex(value => new { value.OrganizationId, value.Marketplace, value.PublishedAt });
            entity.HasOne<FinancialRuleDraft>().WithOne().HasForeignKey<FinancialRulePublication>(value =>
                    new { value.OrganizationId, value.Marketplace, value.Kind, value.DraftId })
                .HasPrincipalKey<FinancialRuleDraft>(value => new { value.OrganizationId, value.Marketplace, value.Kind, value.Id })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(value => value.PublishedBy).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<MarketplaceCalculation>(entity =>
        {
            entity.HasKey(value => value.RunId);
            entity.Property(value => value.RunId).ValueGeneratedNever();
            entity.Property(value => value.Marketplace).HasMaxLength(48);
            entity.Property(value => value.Merchant).HasMaxLength(48);
            entity.Property(value => value.SettlementKey).HasMaxLength(48);
            entity.Property(value => value.IntentFingerprint).HasMaxLength(64);
            entity.HasIndex(value => new { value.OrganizationId, value.Marketplace, value.Merchant, value.SettlementKey });
            entity.HasOne<ReconciliationRun>().WithOne().HasForeignKey<MarketplaceCalculation>(value =>
                new { value.OrganizationId, Id = value.RunId, value.BankAccountId })
                .HasPrincipalKey<ReconciliationRun>(value => new { value.OrganizationId, value.Id, value.BankAccountId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<MarketplaceBankDecision>(entity =>
        {
            entity.ToTable("MarketplaceBankDecisions", table =>
            {
                table.HasTrigger("MarketplaceBankDecisionCapacity");
                table.HasCheckConstraint("CK_MarketplaceBankDecision_Action", """
                    "AmountMinor" > 0 AND length(btrim("Reason")) > 0 AND "Currency" = 'TRY'
                    AND (("Action" = 'Deposit' AND "RunId" IS NOT NULL) OR ("Action" = 'CashRefund' AND "RunId" IS NULL))
                    """);
            });
            entity.Property(value => value.Action).HasConversion<string>().HasMaxLength(16);
            entity.Property(value => value.Currency).HasMaxLength(3);
            entity.Property(value => value.Reason).HasMaxLength(1000);
            entity.HasIndex(value => new { value.OrganizationId, value.RecordId }).IsUnique();
            entity.HasIndex(value => new { value.OrganizationId, value.BankTransactionId }).IsUnique();
            entity.HasIndex(value => new { value.OrganizationId, value.RequestId }).IsUnique();
            entity.HasOne<MarketplaceRecord>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.RecordId, value.Currency })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.Currency }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<BankTransaction>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.BankTransactionId, value.BankAccountId, value.Currency })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.BankAccountId, value.Currency }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ReconciliationRun>().WithMany().HasForeignKey(value => new { value.OrganizationId, value.RunId, value.BankAccountId })
                .HasPrincipalKey(value => new { value.OrganizationId, value.Id, value.BankAccountId }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(value => value.ActorId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
