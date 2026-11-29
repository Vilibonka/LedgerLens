using LedgerLens.Domain;
using LedgerLens.Infrastructure.Ingestion;
using LedgerLens.Infrastructure.Marketplace;
using LedgerLens.Infrastructure.Reconciliation;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Infrastructure;

public sealed class LedgerLensDbContext(DbContextOptions<LedgerLensDbContext> options)
    : IdentityUserContext<ApplicationUser, Guid>(options)
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<OrganizationMembership> Memberships => Set<OrganizationMembership>();
    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<BankTransaction> BankTransactions => Set<BankTransaction>();
    public DbSet<ImportPreview> ImportPreviews => Set<ImportPreview>();
    public DbSet<ImportedFile> ImportedFiles => Set<ImportedFile>();
    public DbSet<OrganizationFinanceState> OrganizationFinanceStates => Set<OrganizationFinanceState>();
    public DbSet<ReconciliationRun> ReconciliationRuns => Set<ReconciliationRun>();
    public DbSet<ReconciliationRunEvidence> ReconciliationRunEvidence => Set<ReconciliationRunEvidence>();
    public DbSet<ReconciliationAllocation> ReconciliationAllocations => Set<ReconciliationAllocation>();
    public DbSet<PaymentBalance> PaymentBalances => Set<PaymentBalance>();
    public DbSet<AllocationReversal> AllocationReversals => Set<AllocationReversal>();
    public DbSet<InvestigationCase> InvestigationCases => Set<InvestigationCase>();
    public DbSet<InvestigationObservation> InvestigationObservations => Set<InvestigationObservation>();
    public DbSet<InvestigationDecision> InvestigationDecisions => Set<InvestigationDecision>();
    public DbSet<InvoiceBalance> InvoiceBalances => Set<InvoiceBalance>();
    public DbSet<RejectedImportEvidence> RejectedImportEvidence => Set<RejectedImportEvidence>();
    public DbSet<MarketplaceRecord> MarketplaceRecords => Set<MarketplaceRecord>();
    public DbSet<FinancialRuleDraft> FinancialRuleDrafts => Set<FinancialRuleDraft>();
    public DbSet<FinancialRulePublication> FinancialRulePublications => Set<FinancialRulePublication>();
    public DbSet<MarketplaceCalculation> MarketplaceCalculations => Set<MarketplaceCalculation>();
    public DbSet<MarketplaceBankDecision> MarketplaceBankDecisions => Set<MarketplaceBankDecision>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<ApplicationUser>().HasIndex(user => user.NormalizedEmail).IsUnique();
        model.Entity<Organization>(entity =>
        {
            entity.Property(value => value.Slug).HasMaxLength(64);
            entity.Property(value => value.Name).HasMaxLength(160);
            entity.HasIndex(value => value.Slug).IsUnique();
        });
        model.Entity<OrganizationMembership>(entity =>
        {
            entity.ToTable("Memberships", table => table.HasCheckConstraint("CK_Memberships_Role", "\"Role\" BETWEEN 1 AND 4"));
            entity.HasKey(value => new { value.OrganizationId, value.UserId });
            entity.HasOne<Organization>().WithMany().HasForeignKey(value => value.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(value => value.UserId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<AuditEvent>(entity =>
        {
            entity.Property(value => value.Action).HasMaxLength(80);
            entity.Property(value => value.CorrelationId).HasMaxLength(128);
            entity.HasIndex(value => new { value.OrganizationId, value.OccurredAt, value.Id });
            entity.HasOne<Organization>().WithMany().HasForeignKey(value => value.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(value => value.ActorId).OnDelete(DeleteBehavior.Restrict);
        });

        FinancialMapping.Configure(model);
        ImportStorage.Configure(model);
        MarketplaceStorage.Configure(model);
        ReconciliationStorage.Configure(model);
        Reconciliation.RejectedImportEvidence.Configure(model);
    }
}
